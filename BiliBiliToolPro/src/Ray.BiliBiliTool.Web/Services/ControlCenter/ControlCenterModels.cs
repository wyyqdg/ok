namespace Ray.BiliBiliTool.Web.Services.ControlCenter;

/// <summary>任务分组：不同平台可并行执行</summary>
public static class ControlCenterGroups
{
    public const string Bilibili = "bilibili";
    public const string Tieba = "tieba";
}

/// <summary>单个任务在总控里的执行状态</summary>
public static class ControlCenterTaskStatus
{
    /// <summary>执行成功</summary>
    public const string Completed = "completed";

    /// <summary>执行失败</summary>
    public const string Failed = "failed";

    /// <summary>已关闭，本次跳过</summary>
    public const string Skipped = "skipped";

    /// <summary>今天不是该任务的执行日（按其 Cron 判断），本次跳过</summary>
    public const string NotDue = "not-due";

    /// <summary>按天判定：今日已经成功执行过，本次跳过</summary>
    public const string AlreadyDone = "already-done";

    /// <summary>已执行但没有产生任何账号记录</summary>
    public const string Empty = "empty";
}

/// <summary>总控里单个任务的执行结果</summary>
public sealed record ControlCenterTaskResult(
    string TaskKey,
    string DisplayName,
    string Group,
    bool Enabled,
    string Status,
    string? Message,
    long DurationMs,
    int TotalAccounts,
    int SuccessAccounts,
    int FailedAccounts
);

/// <summary>一次签到总控的汇总报告</summary>
public sealed record ControlCenterReport(
    string DateKey,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    bool Success,
    string Message,
    IReadOnlyList<ControlCenterTaskResult> Tasks
);
