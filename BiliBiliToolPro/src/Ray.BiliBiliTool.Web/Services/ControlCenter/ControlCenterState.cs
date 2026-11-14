namespace Ray.BiliBiliTool.Web.Services.ControlCenter;

/// <summary>
/// 签到总控的实时运行状态（进程内共享），供 API 读取。
/// 总控由用户手动触发，同一时刻只允许一次运行。
/// </summary>
public sealed class ControlCenterState
{
    private readonly object _gate = new();

    public bool IsRunning { get; private set; }

    public DateTimeOffset? StartedAt { get; private set; }

    public DateTimeOffset? FinishedAt { get; private set; }

    /// <summary>整体执行异常（非单个任务失败）</summary>
    public string? Error { get; private set; }

    public ControlCenterReport? Report { get; private set; }

    /// <summary>尝试占用运行标志；若已有总控在运行则返回 false。</summary>
    public bool TryBegin()
    {
        lock (_gate)
        {
            if (IsRunning)
                return false;

            IsRunning = true;
            StartedAt = DateTimeOffset.UtcNow;
            FinishedAt = null;
            Error = null;
            Report = null;
            return true;
        }
    }

    public void Complete(ControlCenterReport report)
    {
        lock (_gate)
        {
            IsRunning = false;
            FinishedAt = DateTimeOffset.UtcNow;
            Report = report;
        }
    }

    public void Fail(string error)
    {
        lock (_gate)
        {
            IsRunning = false;
            FinishedAt = DateTimeOffset.UtcNow;
            Error = error;
        }
    }
}
