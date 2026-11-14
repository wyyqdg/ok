using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Ray.BiliBiliTool.Application;
using Ray.BiliBiliTool.Application.Contracts;
using Ray.BiliBiliTool.Domain;
using Ray.BiliBiliTool.Infrastructure.EF;

namespace Ray.BiliBiliTool.Web.Services.ControlCenter;

/// <summary>
/// 签到总控执行器：用户手动触发时，一次性执行所有「已开启」的签到任务，
/// 忽略各任务自己的定时（Cron）配置。
///
/// 判定口径：一切以「自然日（本地时区 yyyy-MM-dd）」为准，不看具体执行时刻。
/// 某任务今天已经成功过，就认为今天不用再做，直接跳过。
///
/// 执行策略：
/// - 贴吧与 B 站属于不同平台，两组合并行执行；
/// - 组内串行，逐个任务执行，避免同一平台并发触发风控；
/// - 相邻任务之间加入随机间隔，作为现有脚本节奏之上的一层额外风控。
/// </summary>
public sealed class SignInControlCenter(
    IDailyTaskAppService daily,
    IVipPrivilegeTaskAppService vipPrivilege,
    IMangaTaskAppService manga,
    IMangaPrivilegeTaskAppService mangaPrivilege,
    ISilver2CoinTaskAppService silver2Coin,
    ILiveLotteryTaskAppService liveLottery,
    IChargeTaskAppService charge,
    IVipBigPointAppService vipBigPoint,
    ILiveFansMedalAppService liveFansMedal,
    IUnfollowBatchedTaskAppService unfollowBatched,
    ITiebaTaskAppService tieba,
    IConfiguration configuration,
    IDbContextFactory<BiliDbContext> dbContextFactory,
    ILogger<SignInControlCenter> logger
)
{
    /// <summary>相邻任务之间的随机间隔下限（毫秒）</summary>
    private const int IntervalMinMs = 3000;

    /// <summary>相邻任务之间的随机间隔上限（毫秒）</summary>
    private const int IntervalMaxMs = 8000;

    public async Task<ControlCenterReport> RunAsync(
        bool force = false,
        CancellationToken cancellationToken = default
    )
    {
        var startedAt = DateTimeOffset.Now;
        var dateKey = startedAt.ToString("yyyy-MM-dd");
        var now = startedAt;
        logger.LogInformation(
            "========== 签到总控开始（{date}{mode}） ==========",
            dateKey,
            force ? "，强制模式" : ""
        );

        var descriptors = BuildBiliDescriptors();
        var enabledBiliKeys = descriptors
            .Where(d => d.IsEnabled(configuration))
            .Select(d => d.TaskKey)
            .ToList();

        // 执行前先看今天各 bili 任务是否已经成功过（按天判定）
        var preAggregate = await LoadAggregateAsync(dateKey, enabledBiliKeys, cancellationToken);

        var biliResults = new List<ControlCenterTaskResult>();
        var tiebaHolder = new ControlCenterTaskResult[1];

        // 两个平台并行（不同平台互不干扰），各自组内串行
        await Task.WhenAll(
            RunBiliGroupAsync(
                descriptors,
                preAggregate,
                biliResults,
                now,
                force,
                cancellationToken
            ),
            RunTiebaAsync(dateKey, now, tiebaHolder, force, cancellationToken)
        );

        var tasks = new List<ControlCenterTaskResult>(biliResults);
        if (tiebaHolder[0] is not null)
        {
            tasks.Add(tiebaHolder[0]);
        }

        // 执行后再取一次今天的记录，回填真实结果（DoTaskAsync 内部会吞掉账号级异常）
        var postAggregate = await LoadAggregateAsync(dateKey, enabledBiliKeys, cancellationToken);
        ApplyAggregates(tasks, preAggregate, postAggregate);

        var finishedAt = DateTimeOffset.Now;
        var executed = tasks.Count(t =>
            t.Status is ControlCenterTaskStatus.Completed or ControlCenterTaskStatus.Failed
        );
        var skipped = tasks.Count(t =>
            t.Status
                is ControlCenterTaskStatus.Skipped
                    or ControlCenterTaskStatus.NotDue
                    or ControlCenterTaskStatus.AlreadyDone
        );
        var failed = tasks.Count(t => t.Status == ControlCenterTaskStatus.Failed);
        var message =
            $"签到总控完成（{dateKey}）：执行 {executed} 个任务，"
            + $"跳过 {skipped} 个，失败 {failed} 个，"
            + $"用时 {(finishedAt - startedAt).TotalSeconds:F0}s";
        logger.LogInformation("========== 签到总控结束：{message} ==========", message);

        return new ControlCenterReport(dateKey, startedAt, finishedAt, failed == 0, message, tasks);
    }

    private async Task RunBiliGroupAsync(
        IReadOnlyList<BiliTaskDescriptor> descriptors,
        IReadOnlyDictionary<string, TaskAggregate> preAggregate,
        List<ControlCenterTaskResult> results,
        DateTimeOffset now,
        bool force,
        CancellationToken cancellationToken
    )
    {
        var isFirstRun = true;

        foreach (var descriptor in descriptors)
        {
            if (!descriptor.IsEnabled(configuration))
            {
                results.Add(Result(descriptor, ControlCenterTaskStatus.Skipped, "已关闭，跳过"));
                continue;
            }

            // 按任务自己的 Cron 判断今天是不是它的执行日（只看日期，不看时刻）
            var cron = configuration[descriptor.CronKey];
            if (
                !string.IsNullOrWhiteSpace(cron)
                && TaskDueTimeCalculator.GetFireTimesOfDay(cron, now).Count == 0
            )
            {
                logger.LogInformation(
                    "总控跳过：{name}（今天不是执行日，cron={cron}）",
                    descriptor.DisplayName,
                    cron
                );
                results.Add(
                    Result(
                        descriptor,
                        ControlCenterTaskStatus.NotDue,
                        $"按计划今天无需执行（cron：{cron}）"
                    )
                );
                continue;
            }

            // 按天判定：今天已经成功过就不重复执行（同日更早的失败不改变「今天已完成」的结论）；
            // force 模式下跳过该判定，强制重跑当天到期的任务。
            if (
                !force
                && preAggregate.TryGetValue(descriptor.TaskKey, out var pre)
                && pre.Success > 0
            )
            {
                logger.LogInformation("总控跳过：{name}（今日已完成）", descriptor.DisplayName);
                results.Add(
                    Result(descriptor, ControlCenterTaskStatus.AlreadyDone, "今日已完成，跳过", pre)
                );
                continue;
            }

            if (!isFirstRun)
            {
                await RiskDelayAsync(cancellationToken);
            }

            isFirstRun = false;

            logger.LogInformation("----- 总控执行：{name} -----", descriptor.DisplayName);
            var stopwatch = Stopwatch.StartNew();
            string? error = null;
            try
            {
                await descriptor.Run(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                logger.LogWarning(ex, "总控执行 {name} 异常", descriptor.DisplayName);
            }

            stopwatch.Stop();

            results.Add(
                new ControlCenterTaskResult(
                    descriptor.TaskKey,
                    descriptor.DisplayName,
                    ControlCenterGroups.Bilibili,
                    true,
                    error is null
                        ? ControlCenterTaskStatus.Completed
                        : ControlCenterTaskStatus.Failed,
                    error,
                    stopwatch.ElapsedMilliseconds,
                    0,
                    0,
                    0
                )
            );
        }
    }

    private async Task RunTiebaAsync(
        string dateKey,
        DateTimeOffset now,
        ControlCenterTaskResult[] holder,
        bool force,
        CancellationToken cancellationToken
    )
    {
        const string taskKey = "TiebaTaskAppService";
        const string displayName = "贴吧签到";

        if (!configuration.GetValue("TiebaTaskConfig:IsEnable", true))
        {
            holder[0] = new ControlCenterTaskResult(
                taskKey,
                displayName,
                ControlCenterGroups.Tieba,
                false,
                ControlCenterTaskStatus.Skipped,
                "已关闭，跳过",
                0,
                0,
                0,
                0
            );
            return;
        }

        // 按任务自己的 Cron 判断今天是不是执行日（贴吧默认每天）
        var cron = configuration["TiebaTaskConfig:Cron"];
        if (
            !string.IsNullOrWhiteSpace(cron)
            && TaskDueTimeCalculator.GetFireTimesOfDay(cron, now).Count == 0
        )
        {
            logger.LogInformation(
                "总控跳过：{name}（今天不是执行日，cron={cron}）",
                displayName,
                cron
            );
            holder[0] = new ControlCenterTaskResult(
                taskKey,
                displayName,
                ControlCenterGroups.Tieba,
                true,
                ControlCenterTaskStatus.NotDue,
                $"按计划今天无需执行（cron：{cron}）",
                0,
                0,
                0,
                0
            );
            return;
        }

        // 按天判定：今天已经成功签到过就不再重复（贴吧签到耗时且接口敏感）；force 模式下强制重跑。
        var lastSuccess = configuration.GetValue<string>(TiebaTaskAppService.LastSuccessDateKey);
        if (!force && lastSuccess == dateKey)
        {
            logger.LogInformation("总控跳过：{name}（{date} 已完成）", displayName, dateKey);
            holder[0] = new ControlCenterTaskResult(
                taskKey,
                displayName,
                ControlCenterGroups.Tieba,
                true,
                ControlCenterTaskStatus.AlreadyDone,
                "今日已完成，跳过",
                0,
                0,
                0,
                0
            );
            return;
        }

        logger.LogInformation("----- 总控执行：{name} -----", displayName);
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var summary = await tieba.RunAsync(cancellationToken);
            stopwatch.Stop();

            var total = summary.Accounts.Count;
            var success = summary.Accounts.Count(a => a.LoggedIn && a.Failed == 0);
            var failed = summary.Accounts.Count(a => !a.LoggedIn || a.Failed > 0);

            holder[0] = new ControlCenterTaskResult(
                taskKey,
                displayName,
                ControlCenterGroups.Tieba,
                true,
                summary.Success
                    ? ControlCenterTaskStatus.Completed
                    : ControlCenterTaskStatus.Failed,
                summary.Message,
                stopwatch.ElapsedMilliseconds,
                total,
                success,
                failed
            );
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            logger.LogWarning(ex, "总控执行贴吧签到异常");
            holder[0] = new ControlCenterTaskResult(
                taskKey,
                displayName,
                ControlCenterGroups.Tieba,
                true,
                ControlCenterTaskStatus.Failed,
                ex.Message,
                stopwatch.ElapsedMilliseconds,
                0,
                0,
                0
            );
        }
    }

    /// <summary>把执行后的记录回填到各 bili 任务结果上（已跳过项沿用执行前的统计）。</summary>
    private static void ApplyAggregates(
        List<ControlCenterTaskResult> tasks,
        IReadOnlyDictionary<string, TaskAggregate> preAggregate,
        IReadOnlyDictionary<string, TaskAggregate> postAggregate
    )
    {
        for (var i = 0; i < tasks.Count; i++)
        {
            var task = tasks[i];
            if (task.Group != ControlCenterGroups.Bilibili || !task.Enabled)
            {
                continue;
            }

            // 今天不是执行日的，保持「无需执行」结论，不被当天更早的记录覆盖
            if (task.Status == ControlCenterTaskStatus.NotDue)
            {
                continue;
            }

            // 已跳过（今日已完成）的沿用执行前统计
            if (task.Status == ControlCenterTaskStatus.AlreadyDone)
            {
                if (preAggregate.TryGetValue(task.TaskKey, out var pre))
                {
                    tasks[i] = task with
                    {
                        TotalAccounts = pre.Total,
                        SuccessAccounts = pre.Success,
                        FailedAccounts = pre.Failed,
                    };
                }

                continue;
            }

            if (!postAggregate.TryGetValue(task.TaskKey, out var post) || post.Total == 0)
            {
                // 任务被触发但没有产生任何账号记录（例如没有账号）
                if (task.Status == ControlCenterTaskStatus.Completed)
                {
                    tasks[i] = task with { Status = ControlCenterTaskStatus.Empty };
                }

                continue;
            }

            // 按天判定：今天只要成功过一次就算这天已完成，之前同日的失败不再影响结论
            var status =
                post.Success > 0 ? ControlCenterTaskStatus.Completed
                : post.Failed > 0 ? ControlCenterTaskStatus.Failed
                : task.Status;

            tasks[i] = task with
            {
                Status = status,
                Message = post.Success > 0 ? task.Message : post.LastError,
                TotalAccounts = post.Total,
                SuccessAccounts = post.Success,
                FailedAccounts = post.Failed,
            };
        }
    }

    /// <summary>
    /// 按「自然日」统计某天各任务的执行记录。
    /// 返回 taskKey -> (总数 / 成功数 / 失败数 / 最近一条失败原因)。
    /// </summary>
    private async Task<Dictionary<string, TaskAggregate>> LoadAggregateAsync(
        string dateKey,
        IReadOnlyCollection<string> taskKeys,
        CancellationToken cancellationToken
    )
    {
        if (taskKeys.Count == 0)
        {
            return [];
        }

        try
        {
            await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            var records = await db
                .TaskRecords.Where(r =>
                    r.RecordDate == dateKey && taskKeys.Contains(r.TaskKey) && r.TaskItemKey == null
                )
                .ToListAsync(cancellationToken);

            // Count each account once; a whole-task success completes its day.
            return records
                .GroupBy(r => new { r.TaskKey, r.UserId })
                .Select(g =>
                    g.OrderByDescending(r => r.Status == TaskRecordStatus.Success)
                        .ThenByDescending(r => r.Id)
                        .First()
                )
                .GroupBy(r => r.TaskKey)
                .ToDictionary(
                    g => g.Key,
                    g => new TaskAggregate(
                        g.Count(),
                        g.Count(r => r.Status == TaskRecordStatus.Success),
                        g.Count(r => r.Status == TaskRecordStatus.Failed),
                        g.Where(r => r.Status == TaskRecordStatus.Failed && r.Message != null)
                            .OrderBy(r => r.Id)
                            .Select(r => r.Message)
                            .LastOrDefault()
                    )
                );
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "读取任务执行记录失败，跳过统计");
            return [];
        }
    }

    private async Task RiskDelayAsync(CancellationToken cancellationToken)
    {
        var delayMs = Random.Shared.Next(IntervalMinMs, IntervalMaxMs + 1);
        logger.LogInformation("风控间隔：等待 {ms}ms", delayMs);
        await Task.Delay(delayMs, cancellationToken);
    }

    private static ControlCenterTaskResult Result(
        BiliTaskDescriptor descriptor,
        string status,
        string? message,
        TaskAggregate? aggregate = null
    ) =>
        new(
            descriptor.TaskKey,
            descriptor.DisplayName,
            ControlCenterGroups.Bilibili,
            status != ControlCenterTaskStatus.Skipped,
            status,
            message,
            0,
            aggregate?.Total ?? 0,
            aggregate?.Success ?? 0,
            aggregate?.Failed ?? 0
        );

    private IReadOnlyList<BiliTaskDescriptor> BuildBiliDescriptors() =>
        [
            new(
                "DailyTaskAppService",
                "每日任务",
                "DailyTaskConfig:Cron",
                c => c.GetValue("DailyTaskConfig:IsEnable", true),
                daily.DoTaskAsync
            ),
            new(
                "VipPrivilegeTaskAppService",
                "大会员福利",
                "VipPrivilegeConfig:Cron",
                c => c.GetValue("VipPrivilegeConfig:IsEnable", true),
                vipPrivilege.DoTaskAsync
            ),
            new(
                "MangaTaskAppService",
                "漫画签到/阅读",
                "MangaTaskConfig:Cron",
                c => c.GetValue("MangaTaskConfig:IsEnable", true),
                manga.DoTaskAsync
            ),
            new(
                "MangaPrivilegeTaskAppService",
                "漫画特权",
                "MangaPrivilegeTaskConfig:Cron",
                c => c.GetValue("MangaPrivilegeTaskConfig:IsEnable", true),
                mangaPrivilege.DoTaskAsync
            ),
            new(
                "Silver2CoinTaskAppService",
                "银瓜子换硬币",
                "Silver2CoinTaskConfig:Cron",
                c => c.GetValue("Silver2CoinTaskConfig:IsEnable", true),
                silver2Coin.DoTaskAsync
            ),
            new(
                "LiveLotteryTaskAppService",
                "直播抽奖",
                "LiveLotteryTaskConfig:Cron",
                c => c.GetValue("LiveLotteryTaskConfig:IsEnable", true),
                liveLottery.DoTaskAsync
            ),
            new(
                "ChargeTaskAppService",
                "充电",
                "ChargeTaskConfig:Cron",
                c => c.GetValue("ChargeTaskConfig:IsEnable", true),
                charge.DoTaskAsync
            ),
            new(
                "VipBigPointAppService",
                "大会员积分",
                "VipBigPointConfig:Cron",
                c => c.GetValue("VipBigPointConfig:IsEnable", true),
                vipBigPoint.DoTaskAsync
            ),
            new(
                "LiveFansMedalAppService",
                "直播粉丝勋章",
                "LiveFansMedalTaskConfig:Cron",
                c => c.GetValue("LiveFansMedalTaskConfig:IsEnable", true),
                liveFansMedal.DoTaskAsync
            ),
            new(
                "UnfollowBatchedTaskAppService",
                "批量取关",
                "UnfollowBatchedTaskConfig:Cron",
                c => c.GetValue("UnfollowBatchedTaskConfig:IsEnable", true),
                unfollowBatched.DoTaskAsync
            ),
        ];

    private sealed record TaskAggregate(int Total, int Success, int Failed, string? LastError);

    private sealed record BiliTaskDescriptor(
        string TaskKey,
        string DisplayName,
        string CronKey,
        Func<IConfiguration, bool> IsEnabled,
        Func<CancellationToken, Task> Run
    );
}
