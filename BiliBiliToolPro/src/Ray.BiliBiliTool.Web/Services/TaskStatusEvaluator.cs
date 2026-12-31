using Ray.BiliBiliTool.Domain;
using Ray.BiliBiliTool.DomainService.Enhancements;

namespace Ray.BiliBiliTool.Web.Services;

/// <summary>
/// 单个检查项的状态判定。纯逻辑、无 IO。
/// 判定优先级（自上而下，先命中先返回）：
/// 已关闭 → 本日无需执行 → 等待执行 → 状态未知 → 已完成 → 分享特例 → 已达重试上限 → 失败 → 未执行
/// </summary>
public static class TaskStatusEvaluator
{
    public static TodayTaskItemResult Evaluate(TodayTaskItemContext ctx)
    {
        if (!ctx.IsTaskEnabled || !ctx.IsItemEnabled)
        {
            return new(TodayTaskItemState.Disabled, null, null, ctx.AutoAttempts);
        }

        if (ctx.Task.TaskKey == TaskCatalog.VipPointTaskKey && ctx.IsNonVip)
            return new(TodayTaskItemState.NotToday, "该账号当前不是大会员", null, ctx.AutoAttempts);

        if (ctx.Item.Source == TaskItemSource.VipEpisode)
            return EvaluateEpisode(ctx);

        if (!ctx.HasFireTimeToday)
        {
            return new(TodayTaskItemState.NotToday, null, null, ctx.AutoAttempts);
        }

        if (!ctx.IsPastDueTime)
        {
            return new(TodayTaskItemState.Waiting, null, null, ctx.AutoAttempts);
        }

        var completedAt = FindCompletedAt(ctx);

        if (ctx.BiliQueryFailed)
        {
            return new(
                TodayTaskItemState.Unknown,
                "B站接口查询失败，无法判断完成情况",
                completedAt,
                ctx.AutoAttempts
            );
        }

        if (IsCompleted(ctx))
        {
            return new(TodayTaskItemState.Completed, null, completedAt, ctx.AutoAttempts);
        }

        if (
            ctx.Item.ItemKey == TaskCatalog.ShareItemKey
            && ctx.Records.LastOrDefault()?.Status == TaskRecordStatus.Success
        )
        {
            return new(
                TodayTaskItemState.Failed,
                "已有执行记录，但 B站尚未确认分享完成",
                completedAt,
                ctx.AutoAttempts
            );
        }

        if (ctx.AutoAttempts >= ctx.MaxAutoAttempts)
        {
            // 不再附 Message：页面上的 StateText 已经写了「已自动重试 N 次仍未完成」，
            // 再给一条同义 Message 会渲染成重复文案。
            return new(TodayTaskItemState.RetryExhausted, null, completedAt, ctx.AutoAttempts);
        }

        var latest = ctx.Records.LastOrDefault();
        if (latest is { Status: TaskRecordStatus.Failed })
        {
            return new(
                TodayTaskItemState.Failed,
                latest.Message ?? "执行失败",
                completedAt,
                ctx.AutoAttempts
            );
        }

        // 今天尝试过（有记录）但 B 站仍未确认 → 视为失败，但允许继续自动重试
        if (ctx.Item.Source == TaskItemSource.BiliDailyReward && ctx.Records.Count > 0)
        {
            return new(
                TodayTaskItemState.Failed,
                "执行过但 B 站未确认完成",
                completedAt,
                ctx.AutoAttempts
            );
        }

        return new(TodayTaskItemState.NotDone, null, completedAt, ctx.AutoAttempts);
    }

    /// <summary>
    /// 是否允许「自动补做」。
    /// 除了状态本身要是未执行/失败之外，分享必须排除：B 站对该接口恒返回 -403（已实测连续 13 天
    /// 100% 失败），自动重试纯属浪费，因此只允许手动补做。
    /// </summary>
    public static bool CanAutoRedo(TodayTaskItemContext ctx, TodayTaskItemResult result) =>
        result.State is TodayTaskItemState.NotDone or TodayTaskItemState.Failed
        && ctx.HasFireTimeToday && ctx.IsPastDueTime
        && ctx.Item.ItemKey != TaskCatalog.ShareItemKey
        && (ctx.Records.Count == 0 || !RequiresIndividualRetry(ctx.Task.TaskKey));

    internal static bool RequiresIndividualRetry(string taskKey) =>
        taskKey is "ChargeTaskAppService" or "UnfollowBatchedTaskAppService";

    private static TodayTaskItemResult EvaluateEpisode(TodayTaskItemContext ctx)
    {
        if (ctx.EpisodeProgress == VipEpisodeProgress.Completed)
        {
            var confirmed = ctx.Records.LastOrDefault(record => record.TaskKey == TaskCatalog.VipPointTaskKey
                && record.TaskItemKey == TaskCatalog.VipEpisodeItemKey
                && record.Status == TaskRecordStatus.Success
                && record.ExecutionMethod is TaskExecutionMethod.Standard or TaskExecutionMethod.Tv);
            var receipt = confirmed?.ExecutionMethod is { } method
                ? new TaskExecutionReceipt(method, confirmed.CreatedAtUtc) : null;
            return new(TodayTaskItemState.Completed, "积分中心已确认完成", receipt?.ConfirmedAtUtc, ctx.AutoAttempts)
            {
                Receipt = receipt,
            };
        }
        if (ctx.EpisodeProgress != VipEpisodeProgress.Incomplete)
        {
            var reason = ctx.EpisodeProgress == VipEpisodeProgress.NotIssued
                ? "积分中心未下发观看剧集任务，请稍后刷新"
                : "未取得明确的观看进度，请稍后刷新";
            return new(TodayTaskItemState.Unknown, reason, null, ctx.AutoAttempts);
        }
        if (ctx.AutoAttempts >= ctx.MaxAutoAttempts)
            return new(TodayTaskItemState.RetryExhausted, null, null, ctx.AutoAttempts);

        var latest = ctx.Records.LastOrDefault(record => record.TaskItemKey == TaskCatalog.VipEpisodeItemKey);
        return latest?.Status == TaskRecordStatus.Failed
            ? new(TodayTaskItemState.Failed, latest.Message, null, ctx.AutoAttempts)
            : new(TodayTaskItemState.NotDone, "积分中心显示未完成", null, ctx.AutoAttempts);
    }

    private static bool IsCompleted(TodayTaskItemContext ctx) =>
        ctx.Item.Source switch
        {
            TaskItemSource.BiliDailyReward => IsBiliCompleted(ctx),
            _ => ctx.Records.Any(r => r.Status == TaskRecordStatus.Success),
        };

    private static bool IsBiliCompleted(TodayTaskItemContext ctx)
    {
        if (ctx.BiliReward is null)
        {
            return false;
        }

        return ctx.Item.ItemKey switch
        {
            "Login" => ctx.BiliReward.Login,
            "Watch" => ctx.BiliReward.Watch,
            TaskCatalog.ShareItemKey => ctx.BiliReward.Share,
            "DonateCoin" => ctx.BiliReward.CoinExp >= ctx.CoinTarget * 10,
            _ => false,
        };
    }

    private static DateTimeOffset? FindCompletedAt(TodayTaskItemContext ctx)
    {
        if (ctx.Item.Source == TaskItemSource.BiliDailyReward)
        {
            return IsBiliCompleted(ctx) ? ctx.Records.LastOrDefault()?.CreatedAtUtc : null;
        }

        return ctx
            .Records.Where(r => r.Status == TaskRecordStatus.Success)
            .Select(r => (DateTimeOffset?)r.CreatedAtUtc)
            .LastOrDefault();
    }
}
