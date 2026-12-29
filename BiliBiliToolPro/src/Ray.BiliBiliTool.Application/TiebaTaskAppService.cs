using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ray.BiliBiliTool.Application.Contracts;
using Ray.BiliBiliTool.Application.Contracts.Tieba;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Config.SQLite;
using Ray.BiliBiliTool.DomainService.Dtos.Tieba;
using Ray.BiliBiliTool.DomainService.Interfaces;

namespace Ray.BiliBiliTool.Application;

/// <summary>
/// 贴吧签到任务：读取本地保存的贴吧 Cookie 列表，逐个账号执行签到。
/// </summary>
public class TiebaTaskAppService(
    ITiebaDomainService tiebaDomainService,
    IOptionsMonitor<TiebaTaskOptions> tiebaTaskOptions,
    IConfiguration configuration,
    TiebaRunState runState,
    ILogger<TiebaTaskAppService> logger
) : AppService, ITiebaTaskAppService
{
    public const string CookieSectionName = "TiebaCookies";

    /// <summary>最近一次签到成功的自然日（yyyy-MM-dd），用于按天防重复。</summary>
    public const string LastSuccessDateKey = "TiebaLastSuccessDate";

    public override async Task DoTaskAsync(CancellationToken cancellationToken = default)
    {
        var summary = await RunAsync(cancellationToken);
        logger.LogInformation("贴吧签到任务结束：{message}", summary.Message);
    }

    public async Task<TiebaRunSummary> RunAsync(CancellationToken cancellationToken = default)
    {
        if (!runState.TryBegin())
        {
            logger.LogWarning("已有贴吧签到任务正在运行，跳过本次触发");
            return new TiebaRunSummary([], false, "已有贴吧签到任务正在运行");
        }

        try
        {
            var options = tiebaTaskOptions.CurrentValue;
            var cookies =
                configuration
                    .GetSection(CookieSectionName)
                    .Get<List<string>>()
                    ?.Where(x => !string.IsNullOrWhiteSpace(x))
                    .ToList()
                ?? [];

            if (cookies.Count == 0)
            {
                logger.LogWarning("未配置贴吧 Cookie，跳过贴吧签到");
                var empty = new TiebaRunSummary([], false, "未配置贴吧 Cookie");
                runState.Complete(empty);
                return empty;
            }

            if (!options.IsEnable)
            {
                logger.LogInformation("贴吧签到已配置为关闭，跳过");
                var disabled = new TiebaRunSummary([], false, "贴吧签到已关闭");
                runState.Complete(disabled);
                return disabled;
            }

            logger.LogInformation("【账号个数】{count}个", cookies.Count);
            var results = new List<TiebaAccountRunResult>();

            for (var index = 0; index < cookies.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var accountName = $"贴吧账号{index + 1}";
                logger.LogInformation("######### {account} #########", accountName);

                try
                {
                    var result = await tiebaDomainService.CheckInAsync(
                        index,
                        accountName,
                        cookies[index],
                        new TiebaCheckInOptions(
                            options.SignIntervalMinMs,
                            options.SignIntervalMaxMs,
                            options.RestEveryCount,
                            options.RestMinMs,
                            options.RestMaxMs
                        ),
                        cancellationToken
                    );
                    results.Add(ToRunResult(result));
                    logger.LogInformation("{account} {message}", accountName, result.Message);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception e)
                {
                    logger.LogWarning(e, "{account} 签到异常", accountName);
                    results.Add(
                        new TiebaAccountRunResult(
                            index,
                            accountName,
                            false,
                            $"签到异常：{e.Message}",
                            0,
                            0,
                            0,
                            0,
                            0,
                            []
                        )
                    );
                }
            }

            var successCount = results.Count(IsComplete);
            var total = results.Sum(x => x.Total);
            var success = results.Sum(x => x.Success);
            var alreadySigned = results.Sum(x => x.AlreadySigned);
            var failed = results.Sum(x => x.Failed);
            var message =
                $"贴吧账号 {successCount}/{results.Count} 个完成签到；"
                + $"贴吧总数 {total}，签到成功 {success}，已经签到 {alreadySigned}，签到失败 {failed}";

            logger.LogInformation("贴吧签到汇总：{message}", message);
            var summary = new TiebaRunSummary(results, results.Count > 0 && successCount == results.Count, message);
            if (summary.Success)
            {
                PersistLastSuccessDate();
            }

            runState.Complete(summary);
            return summary;
        }
        catch (Exception)
        {
            runState.Complete(new TiebaRunSummary([], false, "贴吧签到任务异常中断"));
            throw;
        }
    }

    private static bool IsComplete(TiebaAccountRunResult result) =>
        result.LoggedIn
        && result.Total > 0
        && result.Success + result.AlreadySigned == result.Total
        && result.Blocked == 0
        && result.Failed == 0;

    private void PersistLastSuccessDate()
    {
        try
        {
            if (configuration is not IConfigurationRoot root)
            {
                return;
            }

            var provider = root.Providers.OfType<SqliteConfigurationProvider>().FirstOrDefault();
            if (provider is null)
            {
                return;
            }

            provider.Set(LastSuccessDateKey, DateTimeOffset.Now.ToString("yyyy-MM-dd"));
            root.Reload();
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "写入贴吧签到日期失败");
        }
    }

    private static TiebaAccountRunResult ToRunResult(TiebaAccountCheckInResult result) =>
        new(
            result.AccountIndex,
            result.AccountName,
            result.LoggedIn,
            result.Message,
            result.Total,
            result.Success,
            result.AlreadySigned,
            result.Blocked,
            result.Failed,
            result
                .Outcomes.Select(x => new TiebaForumRunResult(x.ForumName, x.Status, x.Message))
                .ToList()
        );
}
