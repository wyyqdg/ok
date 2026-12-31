using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.VipBigPoint;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.NavApi;
using Ray.BiliBiliTool.Application.Attributes;
using Ray.BiliBiliTool.Application.Contracts;
using Ray.BiliBiliTool.Application.Contracts.Cookies;
using Ray.BiliBiliTool.Application.Diagnostics;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain;
using Ray.BiliBiliTool.Domain.Exceptions;
using Ray.BiliBiliTool.Domain.Tasks;
using Ray.BiliBiliTool.DomainService.Enhancements;
using Ray.BiliBiliTool.DomainService.Interfaces;
using Ray.BiliBiliTool.Infrastructure.Cookie;

namespace Ray.BiliBiliTool.Application;

public class VipBigPointAppService(
    ILogger<VipBigPointAppService> logger,
    IOptionsMonitor<VipBigPointOptions> vipBigPointOptions,
    IAccountDomainService accountDomainService,
    IVipBigPointDomainService vipBigPointDomainService,
    ILoginDomainService loginDomainService,
    IConfiguration configuration,
    CookieStrFactory<BiliCookie> cookieFactory,
    ICookieTaskGuard cookieTaskGuard,
    IVipEpisodeWatchService? episodeWatchService = null
)
    : BaseMultiAccountsAppService(
        logger,
        cookieFactory,
        loginDomainService,
        configuration,
        cookieTaskGuard
    ),
        IVipBigPointAppService
{
    private const string EpisodeStep = VipEpisodeMission.StepName;
    private static readonly ConcurrentDictionary<string, byte> ActiveEpisodes = new();

    public Task RetryPartAsync(long userId, VipPointPart part, CancellationToken cancellationToken) =>
        ExecuteForAccountAsync(userId, (cookie, token) => RunAsync(cookie, part, token), cancellationToken);

    [TaskInterceptor("大会员大积分", TaskLevel.One)]
    protected override Task DoTaskAccountAsync(
        BiliCookie ck,
        CancellationToken cancellationToken = default
    ) => RunAsync(ck, null, cancellationToken);

    private async Task RunAsync(
        BiliCookie ck,
        VipPointPart? part,
        CancellationToken cancellationToken
    )
    {
        await TaskFlowDiagnosticScope.ExecuteAsync(
            logger,
            "大会员大积分",
            async () =>
            {
                if (!vipBigPointOptions.CurrentValue.IsEnable)
                {
                    if (part.HasValue) throw new BiliBusinessException("大会员积分任务已关闭，未执行补做");
                    logger.LogInformation("已配置为关闭，跳过");
                    return;
                }

                await SetCookiesAsync(ck, cancellationToken);
                bool isVip = await LoginAndCheckVipStatusAsync(ck, cancellationToken);
                if (!isVip)
                {
                    if (part.HasValue) throw new BiliBusinessException("当前账号不是大会员，未执行补做");
                    return;
                }

                if (part == VipPointPart.Episode)
                {
                    await DailyOgvWatchMissionAsync(ck, cancellationToken);
                    return;
                }

                await ExpressAsync(ck, cancellationToken);
                await SignAsync(ck, cancellationToken);
                var combine = await CheckCombineAsync(ck, cancellationToken);

                // 2 个一次性任务
                await BonusMissionAsync(combine, ck, cancellationToken);
                await PrivilegeMissionAsync(combine, ck, cancellationToken);

                // 日常任务
                if (part is null)
                    await ReceiveMissionsAsync(combine, ck, cancellationToken);
                await DailyMissionsAsync(combine, ck, part is null, cancellationToken);

                await CheckCombineAsync(ck, cancellationToken);
            }
        );
    }

    [TaskInterceptor("登录并检测会员状态")]
    private async Task<bool> LoginAndCheckVipStatusAsync(
        BiliCookie ck,
        CancellationToken cancellationToken = default
    )
    {
        UserInfo userInfo = await accountDomainService.LoginByCookie(ck);
        if (userInfo.GetVipType() == VipType.None)
        {
            logger.LogInformation("当前不是大会员，跳过任务");
            return false;
        }

        return true;
    }

    [TaskInterceptor("查看大会员大积分状态")]
    private async Task<VipBigPointCombine> CheckCombineAsync(
        BiliCookie ck,
        CancellationToken cancellationToken = default
    )
    {
        VipBigPointCombine combine = await vipBigPointDomainService.GetCombineAsync(ck);
        combine.LogFullInfo(logger);
        return combine;
    }

    /// <summary>
    /// 领经验（专属等级加速包），观看视频 1 分钟领取 10 经验
    /// </summary>
    /// <param name="ck"></param>
    /// <param name="cancellationToken"></param>
    [TaskInterceptor("大会员经验观看任务", rethrowWhenException: false)]
    private async Task ExpressAsync(BiliCookie ck, CancellationToken cancellationToken = default)
    {
        await vipBigPointDomainService.VipExpressAsync(ck);
    }

    [TaskInterceptor("签到任务", rethrowWhenException: false)]
    private async Task SignAsync(BiliCookie ck, CancellationToken cancellationToken = default)
    {
        await vipBigPointDomainService.SignAsync(ck);
    }

    [TaskInterceptor("领取日常任务", rethrowWhenException: false)]
    private async Task ReceiveMissionsAsync(
        VipBigPointCombine combine,
        BiliCookie ck,
        CancellationToken cancellationToken = default
    )
    {
        await vipBigPointDomainService.ReceiveDailyMissionsAsync(combine, ck);
    }

    [TaskInterceptor("福利任务", rethrowWhenException: false)]
    private async Task BonusMissionAsync(
        VipBigPointCombine combine,
        BiliCookie ck,
        CancellationToken cancellationToken = default
    )
    {
        await vipBigPointDomainService.ReceiveAndCompleteAsync(
            combine,
            "福利任务",
            "bonus",
            ck,
            async (_, _) => await vipBigPointDomainService.CompleteAsync("bonus", ck)
        );
    }

    [TaskInterceptor("体验任务", rethrowWhenException: false)]
    private async Task PrivilegeMissionAsync(
        VipBigPointCombine combine,
        BiliCookie ck,
        CancellationToken cancellationToken = default
    )
    {
        await vipBigPointDomainService.ReceiveAndCompleteAsync(
            combine,
            "体验任务",
            "privilege",
            ck,
            async (_, _) => await vipBigPointDomainService.CompleteAsync("privilege", ck)
        );
    }

    [TaskInterceptor("日常任务", rethrowWhenException: false)]
    private async Task DailyMissionsAsync(
        VipBigPointCombine combine,
        BiliCookie ck,
        bool includeEpisode,
        CancellationToken cancellationToken = default
    )
    {
        await DailyDressViewMissionAsync(combine, ck, cancellationToken);
        await DailyVipMallViewMissionAsync(combine, ck, cancellationToken);
        await DailyVipMallBuyMissionAsync(cancellationToken);
        await DailyAnimateTabMissionAsync(combine, ck, cancellationToken);
        await DailyFilmTabMissionAsync(combine, ck, cancellationToken);
        if (includeEpisode)
            await DailyOgvWatchMissionAsync(ck, cancellationToken);
        await DailyTvOdBuyMissionAsync(cancellationToken);
        await DailyDressBuyAmountMissionAsync(cancellationToken);
    }

    [TaskInterceptor("日常1：浏览装扮商城", TaskLevel.Three, rethrowWhenException: false)]
    private async Task DailyDressViewMissionAsync(
        VipBigPointCombine combine,
        BiliCookie ck,
        CancellationToken cancellationToken = default
    )
    {
        await vipBigPointDomainService.ReceiveAndCompleteAsync(
            combine,
            "日常任务",
            "dress-view",
            ck,
            async (_, _) => await vipBigPointDomainService.CompleteV2Async("dress-view", ck)
        );
    }

    [TaskInterceptor("日常2：浏览会员购", TaskLevel.Three, rethrowWhenException: false)]
    private async Task DailyVipMallViewMissionAsync(
        VipBigPointCombine combine,
        BiliCookie ck,
        CancellationToken cancellationToken = default
    )
    {
        await vipBigPointDomainService.ReceiveAndCompleteAsync(
            combine,
            "日常任务",
            "vipmallview",
            ck,
            async (_, _) =>
                await vipBigPointDomainService.CompleteViewVipMallAsync("vipmallview", ck)
        );
    }

    [TaskInterceptor("日常3：购买会员购", TaskLevel.Three, rethrowWhenException: false)]
    private Task DailyVipMallBuyMissionAsync(CancellationToken cancellationToken = default)
    {
        logger.LogInformation("需购买，跳过");
        return Task.CompletedTask;
    }

    [TaskInterceptor("日常4：浏览追番频道", TaskLevel.Three, rethrowWhenException: false)]
    private async Task DailyAnimateTabMissionAsync(
        VipBigPointCombine combine,
        BiliCookie ck,
        CancellationToken cancellationToken = default
    )
    {
        await vipBigPointDomainService.ReceiveAndCompleteAsync(
            combine,
            "日常任务",
            "animatetab",
            ck,
            async (_, _) => await vipBigPointDomainService.CompleteViewAsync("animatetab", ck)
        );
    }

    [TaskInterceptor("日常5：浏览影视频道", TaskLevel.Three, rethrowWhenException: false)]
    private async Task DailyFilmTabMissionAsync(
        VipBigPointCombine combine,
        BiliCookie ck,
        CancellationToken cancellationToken = default
    )
    {
        await vipBigPointDomainService.ReceiveAndCompleteAsync(
            combine,
            "日常任务",
            "filmtab",
            ck,
            async (_, _) => await vipBigPointDomainService.CompleteViewAsync("filmtab", ck)
        );
    }

    [TaskInterceptor(EpisodeStep, TaskLevel.Three, rethrowWhenException: false)]
    private async Task DailyOgvWatchMissionAsync(
        BiliCookie ck,
        CancellationToken cancellationToken = default
    )
    {
        if (!ActiveEpisodes.TryAdd(ck.UserId, 0))
            throw new BiliBusinessException("该账号正在执行观看剧集，请稍后刷新");
        try
        {
            var snapshot = await vipBigPointDomainService.GetCombineAsync(ck).WaitAsync(cancellationToken);
            var progress = VipEpisodeMission.Inspect(snapshot);
            if (progress == VipEpisodeProgress.Completed)
            {
                RecordEpisodeSkip();
                return;
            }
            if (progress != VipEpisodeProgress.Incomplete)
                throw new BiliBusinessException("积分中心未提供可确认的观看任务，请稍后刷新");

            cancellationToken.ThrowIfCancellationRequested();
            if (vipBigPointOptions.CurrentValue.EnableEnhancedOgvWatch)
            {
                if (episodeWatchService is null)
                    throw new InvalidOperationException("剧集增强服务未注册，请检查部署版本");
                var result = await episodeWatchService.CompleteAsync(ck, cancellationToken);
                if (result == VipEpisodeWatchResult.AlreadyCompleted)
                {
                    RecordEpisodeSkip();
                    return;
                }
                if (result != VipEpisodeWatchResult.Confirmed)
                    throw new BiliBusinessException("积分中心尚未确认观看剧集完成");
                RecordEpisodeCompletion(TaskExecutionMethod.Tv);
                return;
            }

            var submitted = false;
            await vipBigPointDomainService.ReceiveAndCompleteAsync(
                snapshot, VipEpisodeMission.Module, VipEpisodeMission.Code, ck,
                async (code, cookie) =>
                {
                    submitted = await vipBigPointDomainService.CompleteV2Async(code, cookie);
                    return submitted;
                }
            );
            if (!submitted)
                throw new BiliBusinessException("普通流程未提交观看剧集，无法确认完成");
            RecordEpisodeCompletion(TaskExecutionMethod.Standard);
        }
        finally
        {
            ActiveEpisodes.TryRemove(ck.UserId, out _);
        }
    }

    private void RecordEpisodeSkip()
    {
        const string reason = "积分中心已确认观看剧集完成，跳过重复提交";
        TaskStepAccumulator.Record(EpisodeStep, TaskStepStatus.Skipped, reason);
        logger.LogInformation("{reason}", reason);
    }

    private void RecordEpisodeCompletion(TaskExecutionMethod method)
    {
        var receipt = new TaskExecutionReceipt(method, DateTimeOffset.UtcNow);
        TaskStepAccumulator.Record(EpisodeStep, TaskStepStatus.Succeeded,
            $"实际执行：{receipt.MethodLabel}，积分中心已确认", receipt);
        logger.LogInformation("观看剧集已确认完成，实际执行：{method}", receipt.MethodLabel);
    }

    protected override async Task WriteScheduledResultAsync(
        ITaskRecordWriter writer,
        long userId,
        TaskExecutionFailureScope scope,
        string? error,
        CancellationToken cancellationToken
    )
    {
        var results = scope.Results;
        var episode = results.FirstOrDefault(step => step.Name == EpisodeStep);
        var regular = results.Where(step => step.Name != EpisodeStep).ToList();
        var failed = error is not null || regular.Any(step => step.Status == TaskStepStatus.Failed)
            || (scope.HasFailures && episode?.Status != TaskStepStatus.Failed);
        await writer.WriteAsync(userId, TaskKey, nameof(VipPointPart.Regular),
            failed ? TaskRecordStatus.Failed : TaskRecordStatus.Success,
            TaskStepAccumulator.Summarize(regular) ?? error, TaskRecordTrigger.Scheduled, cancellationToken);
        if (episode is null || episode.Status == TaskStepStatus.Skipped) return;
        await writer.WriteAsync(userId, TaskKey, VipEpisodeMission.Code,
            episode.Status == TaskStepStatus.Succeeded ? TaskRecordStatus.Success : TaskRecordStatus.Failed,
            TaskStepAccumulator.Summarize([episode]), TaskRecordTrigger.Scheduled, cancellationToken, episode.Receipt);
    }

    [TaskInterceptor("日常7：购买影片", TaskLevel.Three, rethrowWhenException: false)]
    private Task DailyTvOdBuyMissionAsync(CancellationToken cancellationToken = default)
    {
        logger.LogInformation("需购买，跳过");
        return Task.CompletedTask;
    }

    [TaskInterceptor("日常8：购买装扮", TaskLevel.Three, rethrowWhenException: false)]
    private Task DailyDressBuyAmountMissionAsync(CancellationToken cancellationToken = default)
    {
        logger.LogInformation("需购买，跳过");
        return Task.CompletedTask;
    }
}
