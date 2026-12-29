namespace Ray.BiliBiliTool.Application.Contracts.Tieba;

/// <summary>
/// 贴吧签到任务的实时运行状态（进程内共享），供面板页面与 API 读取。
/// </summary>
public class TiebaRunState
{
    private readonly object _gate = new();

    public bool IsRunning { get; private set; }

    public bool IsQueued { get; private set; }

    public bool IsPending => IsQueued || IsRunning;

    public DateTimeOffset? StartedAt { get; private set; }

    public DateTimeOffset? FinishedAt { get; private set; }

    public string? Message { get; private set; }

    public TiebaRunSummary? Summary { get; private set; }

    /// <summary>
    /// 尝试占用运行标志；若已有任务在运行则返回 false。
    /// 用于避免定时任务与手动触发并发执行（并发会被贴吧风控）。
    /// </summary>
    public bool TryQueue()
    {
        lock (_gate)
        {
            if (IsPending)
                return false;

            IsQueued = true;
            StartedAt = null;
            FinishedAt = null;
            Message = null;
            Summary = null;
            return true;
        }
    }

    public void CancelQueue()
    {
        lock (_gate)
        {
            IsQueued = false;
        }
    }

    public bool TryBegin()
    {
        lock (_gate)
        {
            if (IsRunning)
                return false;

            IsRunning = true;
            IsQueued = false;
            StartedAt = DateTimeOffset.UtcNow;
            FinishedAt = null;
            Message = null;
            Summary = null;
            return true;
        }
    }

    public void Complete(TiebaRunSummary summary)
    {
        lock (_gate)
        {
            FinishedAt = DateTimeOffset.UtcNow;
            Summary = summary;
            Message = summary.Message;
            IsRunning = false;
        }
    }
}
