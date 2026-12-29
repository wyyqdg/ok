namespace Ray.BiliBiliTool.Application.Contracts.Tieba;

/// <summary>
/// 贴吧签到任务的实时运行状态（进程内共享），供面板页面与 API 读取。
/// </summary>
public class TiebaRunState
{
    private readonly object _gate = new();
    private readonly ITiebaRunReportStore? _reportStore;
    private readonly TimeProvider _clock;
    private TiebaRunReport? _lastReport;

    public TiebaRunState(ITiebaRunReportStore? reportStore = null, TimeProvider? timeProvider = null)
    {
        _reportStore = reportStore;
        _clock = timeProvider ?? TimeProvider.System;
        _lastReport = reportStore?.Load();
        if (_lastReport is not null)
        {
            StartedAt = _lastReport.StartedAt;
            FinishedAt = _lastReport.FinishedAt;
            Summary = _lastReport.Summary;
            Message = Summary.Message;
            IsReportPersisted = true;
        }
    }

    public TiebaRunReport? LastReport
    {
        get { lock (_gate) return _lastReport; }
    }

    public bool IsReportPersisted { get; private set; }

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
            StartedAt = _clock.GetUtcNow();
            FinishedAt = null;
            Message = null;
            Summary = null;
            return true;
        }
    }

    public void Complete(TiebaRunSummary summary, bool interrupted = false)
    {
        lock (_gate)
        {
            FinishedAt = _clock.GetUtcNow();
            Summary = summary;
            Message = summary.Message;
            _lastReport = new TiebaRunReport(StartedAt ?? FinishedAt.Value, FinishedAt.Value, summary, interrupted);
            try
            {
                IsReportPersisted = _reportStore?.Save(_lastReport) == true;
            }
            catch
            {
                IsReportPersisted = false;
            }
            IsQueued = false;
            IsRunning = false;
        }
    }
}
