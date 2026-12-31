using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Application.Contracts;
using Ray.BiliBiliTool.Application.Contracts.Cookies;
using Ray.BiliBiliTool.Domain;
using Ray.BiliBiliTool.Domain.Tasks;
using Ray.BiliBiliTool.DomainService.Interfaces;
using Ray.BiliBiliTool.Infrastructure;
using Ray.BiliBiliTool.Infrastructure.Cookie;
using Ray.BiliBiliTool.Infrastructure.Enums;

namespace Ray.BiliBiliTool.Application;

public abstract class BaseMultiAccountsAppService(
    ILogger logger,
    CookieStrFactory<BiliCookie> cookieStrFactory,
    ILoginDomainService loginDomainService,
    IConfiguration configuration,
    ICookieTaskGuard cookieTaskGuard
) : AppService, IAccountTaskAppService, IAccountBatchAppService
{
    /// <summary>
    /// 任务键：取具体 AppService 的类型名（如 DailyTaskAppService）。
    /// 用于「今日任务」页面把执行记录按任务归类，刻意不改动各个子类。
    /// </summary>
    public string TaskKey => GetType().Name;

    public override Task DoTaskAsync(CancellationToken cancellationToken = default) => RunBatchAsync(cancellationToken);

    public async Task<AccountBatchResult> RunBatchAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int failed = 0;
        int total = 0;
        logger.LogInformation(
            "【账号个数】{count}个" + Environment.NewLine,
            cookieStrFactory.Count
        );
        for (int i = 0; i < cookieStrFactory.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (i > 0)
            {
                int maximum = Math.Clamp(configuration.GetValue<int>("DailyTaskConfig:AccountIntervalMaxSeconds"), 0, 300);
                if (maximum > 0)
                {
                    int seconds = Random.Shared.Next(Math.Min(15, maximum), maximum + 1);
                    logger.LogInformation("等待 {seconds} 秒后处理下一个 B 站账号", seconds);
                    await WaitBetweenAccountsAsync(TimeSpan.FromSeconds(seconds), cancellationToken);
                }
            }
            logger.LogInformation("######### 账号 {num} #########" + Environment.NewLine, i);
            var ck = cookieStrFactory.GetCookie(i);
            total++;
            using var failureScope = new TaskExecutionFailureScope();
            bool activityStarted = false;
            string? error = null;
            try
            {
                await cookieTaskGuard.EnsureValidAsync(ck.UserId, ck.ToString(), cancellationToken);
                activityStarted = true;
                await DoTaskAccountAsync(ck, cancellationToken);
                logger.LogInformation("【执行摘要】{summary}", failureScope.Summary);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                error = TaskStepAccumulator.DescribeException(e);
                logger.LogWarning("异常：{msg}", error);
                if (activityStarted && (!failureScope.HasFailures || failureScope.Summary is null))
                    TaskStepAccumulator.Record("任务执行", TaskStepStatus.Failed, error);
            }

            bool accountFailed = error is not null || failureScope.HasFailures;
            try
            {
                var writer = Global.ServiceProviderRoot?.GetService<ITaskRecordWriter>();
                if (writer is not null && long.TryParse(ck.UserId, out var userId))
                    await WriteScheduledResultAsync(writer, userId, failureScope, error, cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                accountFailed = true;
                logger.LogError("账号执行记录写入失败：{reason}", TaskStepAccumulator.DescribeException(exception));
            }
            if (accountFailed) failed++;
        }
        var result = new AccountBatchResult(total, failed);
        logger.LogInformation("【账号汇总】{summary}", result.Summary);
        return result;
    }

    /// <summary>
    /// 只对指定账号执行本任务（「今日任务」页面的补做用）。账号不在 Cookie 列表中时抛异常。
    /// </summary>
    public Task DoTaskForAccountAsync(
        long userId,
        CancellationToken cancellationToken = default
    ) => ExecuteForAccountAsync(userId, DoTaskAccountAsync, cancellationToken);

    protected async Task ExecuteForAccountAsync(
        long userId,
        Func<BiliCookie, CancellationToken, Task> execute,
        CancellationToken cancellationToken
    )
    {
        for (int i = 0; i < cookieStrFactory.Count; i++)
        {
            var ck = cookieStrFactory.GetCookie(i);
            if (ck.UserId == userId.ToString())
            {
                logger.LogInformation("######### 账号 {num}（补做） #########", i);
                await cookieTaskGuard.EnsureValidAsync(ck.UserId, ck.ToString(), cancellationToken);
                using var failureScope = new TaskExecutionFailureScope();
                await execute(ck, cancellationToken);
                if (failureScope.HasFailures)
                    throw new InvalidOperationException(failureScope.Summary ?? "任务检查项执行失败，请查看面板执行记录");
                return;
            }
        }

        throw new Exception($"未找到 UID 为 {userId} 的账号");
    }

    protected virtual Task WaitBetweenAccountsAsync(TimeSpan duration, CancellationToken cancellationToken) =>
        Task.Delay(duration, cancellationToken);

    protected abstract Task DoTaskAccountAsync(
        BiliCookie ck,
        CancellationToken cancellationToken = default
    );

    protected virtual async Task SetCookiesAsync(
        BiliCookie biliCookie,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        var requiredKeys = new[] { "buvid3", "buvid4", "b_nut", "_uuid" };
        var complete = requiredKeys.All(key => biliCookie.CookieItemDictionary.TryGetValue(key, out var value)
            && !string.IsNullOrWhiteSpace(value));
        var pinned = new[] { "Buvid3", "Buvid4", "BNut" }
            .Any(key => !string.IsNullOrWhiteSpace(configuration["DeviceCookie:" + key]));
        if (complete && !pinned)
        {
            logger.LogInformation("设备 Cookie 齐全，保持现有设备身份");
            return;
        }

        var previous = biliCookie.CookieStr;
        var expectedUserId = biliCookie.UserId;
        var pending = new BiliCookie(new Dictionary<string, string>(biliCookie.CookieItemDictionary));
        var refreshed = await loginDomainService.SetCookieAsync(pending, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (refreshed.UserId != expectedUserId)
            throw new InvalidOperationException("设备 Cookie 刷新返回了不同的 B 站账号，未保存");
        biliCookie.MergeCurrentCookie(refreshed.CookieStr);
        if (biliCookie.CookieStr != previous)
            await SaveCookieAsync(biliCookie, cancellationToken);
    }

    protected virtual async Task SaveCookieAsync(
        BiliCookie ckInfo,
        CancellationToken cancellationToken
    )
    {
        var platformType = configuration.GetSection("PlatformType").Get<PlatformType>();
        logger.LogInformation("当前运行平台：{platform}", platformType);

        if (platformType == PlatformType.QingLong)
        {
            await loginDomainService.SaveCookieToQinLongAsync(ckInfo, cancellationToken);
            return;
        }

        //更新cookie到白虎env
        if (platformType == PlatformType.Baihu)
        {
            await loginDomainService.SaveCookieToBaihuAsync(ckInfo, cancellationToken);
            return;
        }

        //更新cookie到呆呆面板env
        if (platformType == PlatformType.DaiDai)
        {
            await loginDomainService.SaveCookieToDaiDaiAsync(ckInfo, cancellationToken);
            return;
        }

        await loginDomainService.SaveCookieToJsonFileAsync(ckInfo, cancellationToken);
    }

    protected virtual Task WriteScheduledResultAsync(
        ITaskRecordWriter writer,
        long userId,
        TaskExecutionFailureScope scope,
        string? error,
        CancellationToken cancellationToken
    ) => writer.WriteAsync(
        userId, TaskKey, null,
        error is not null || scope.HasFailures ? TaskRecordStatus.Failed : TaskRecordStatus.Success,
        scope.Summary ?? error, TaskRecordTrigger.Scheduled, cancellationToken
    );
}
