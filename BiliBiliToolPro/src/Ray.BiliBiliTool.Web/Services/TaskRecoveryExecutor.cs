using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Application.Contracts;
using Ray.BiliBiliTool.Application.Contracts.Cookies;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain.Exceptions;
using Ray.BiliBiliTool.Domain.Tasks;
using Ray.BiliBiliTool.DomainService.Enhancements;
using Ray.BiliBiliTool.DomainService.Interfaces;
using Ray.BiliBiliTool.Infrastructure.Cookie;

namespace Ray.BiliBiliTool.Web.Services;

/// <summary>
/// 单项补做：把「某个检查项」映射到具体的执行动作，只做那一项，不重跑整个任务。
/// 各底层动作内部本来就带幂等判断（投币先查今日已投、观看先查是否看过），重复调用是安全的。
/// </summary>
public class TaskRecoveryExecutor(
    CookieStrFactory<BiliCookie> cookieStrFactory,
    IConfiguration configuration,
    IAccountDomainService accountDomainService,
    IVideoDomainService videoDomainService,
    IDonateCoinDomainService donateCoinDomainService,
    IVipPrivilegeDomainService vipPrivilegeDomainService,
    IServiceProvider serviceProvider,
    ILogger<TaskRecoveryExecutor> logger,
    ICookieTaskGuard cookieTaskGuard
)
{
    /// <summary>
    /// 执行某一项补做。找不到账号或该项不支持补做时抛异常。
    /// </summary>
    public async Task ExecuteAsync(
        long userId,
        TaskDefinition task,
        TaskItemDefinition item,
        CancellationToken cancellationToken = default
    )
    {
        if (task.TaskKey == TaskCatalog.VipPointTaskKey)
        {
            var part = item.ItemKey switch
            {
                TaskCatalog.VipEpisodeItemKey => VipPointPart.Episode,
                TaskCatalog.VipRegularItemKey => VipPointPart.Regular,
                _ => throw new InvalidOperationException("请选择要补做的大会员积分子项"),
            };
            await serviceProvider.GetRequiredService<IVipBigPointAppService>()
                .RetryPartAsync(userId, part, cancellationToken);
            return;
        }

        var ck = FindCookie(userId) ?? throw new Exception($"未找到 UID 为 {userId} 的账号");
        await cookieTaskGuard.EnsureValidAsync(ck.UserId, ck.ToString(), cancellationToken);

        if (item.ItemKey is null)
        {
            await ExecuteWholeTaskAsync(userId, task, cancellationToken);
            return;
        }

        switch (item.ItemKey)
        {
            case "Login":
                await accountDomainService.LoginByCookie(ck);
                break;

            case "Watch":
            {
                var video = await videoDomainService.GetRandomVideoForWatchAndShare(ck, cancellationToken);
                await videoDomainService.WatchVideo(video, ck, cancellationToken);
                break;
            }

            case TaskCatalog.ShareItemKey:
            {
                var video = await videoDomainService.GetRandomVideoForWatchAndShare(ck, cancellationToken);
                if (!await videoDomainService.OpenVideo(video, ck, cancellationToken))
                    throw new BiliBusinessException("补做分享前打开视频未获确认，未继续分享");
                await videoDomainService.ShareVideo(video, ck, cancellationToken);
                break;
            }

            case "DonateCoin":
                var donationOptions =
                    configuration.GetSection("DailyTaskConfig").Get<DailyTaskOptions>() ?? new();
                if (donationOptions.NumberOfCoins <= 0)
                {
                    TaskStepAccumulator.Record("投币", TaskStepStatus.Skipped, "投币目标为零");
                    break;
                }
                if (donationOptions.EffectiveCoinDonationStopLevel > 0)
                {
                    var account = await accountDomainService.LoginByCookie(ck);
                    if (account.Level_info is null)
                        throw new BiliBusinessException("未取得账号等级，无法判断停止投币条件，未执行投币");
                    if (donationOptions.ShouldSkipCoinDonation(account.Level_info?.Current_level))
                    {
                        logger.LogInformation("已达到停止投币等级，跳过补做投币");
                        TaskStepAccumulator.Record("投币", TaskStepStatus.Skipped, "账号已达到配置的停止投币等级");
                        break;
                    }
                }
                await CoinDonationBudget.ExecuteAsync(ck,
                    donationOptions.IsDonateCoinForArticle ? serviceProvider.GetRequiredService<IArticleDomainService>() : null,
                    donateCoinDomainService, logger, cancellationToken);
                break;

            case "VipPrivilege":
            {
                var userInfo = await accountDomainService.LoginByCookie(ck);
                await vipPrivilegeDomainService.ReceiveVipPrivilege(userInfo, ck);
                break;
            }

            default:
                throw new Exception($"未知的检查项：{item.ItemKey}");
        }
    }

    private async Task ExecuteWholeTaskAsync(
        long userId,
        TaskDefinition task,
        CancellationToken cancellationToken
    )
    {
        var appService = serviceProvider
            .GetServices<IAccountTaskAppService>()
            .FirstOrDefault(s => s.TaskKey == task.TaskKey);

        if (appService is null)
        {
            throw new Exception($"未注册任务服务：{task.TaskKey}");
        }

        await appService.DoTaskForAccountAsync(userId, cancellationToken);
    }

    private BiliCookie? FindCookie(long userId)
    {
        for (int i = 0; i < cookieStrFactory.Count; i++)
        {
            var ck = cookieStrFactory.GetCookie(i);
            if (ck.UserId == userId.ToString())
            {
                return ck;
            }
        }

        return null;
    }
}
