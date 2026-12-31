using Ray.BiliBiliTool.Domain.Tasks;

namespace Ray.BiliBiliTool.Application.Contracts;

public sealed class TaskExecutionFailureScope : IDisposable
{
    private static readonly AsyncLocal<TaskExecutionFailureScope?> Current = new();
    private readonly TaskExecutionFailureScope? _parent = Current.Value;
    private readonly TaskStepAccumulator _steps = new();
    private int _failureCount;

    public TaskExecutionFailureScope() => Current.Value = this;

    public bool HasFailures => Volatile.Read(ref _failureCount) > 0 || _steps.HasFailures;

    public string? Summary => _steps.Summary;
    public IReadOnlyList<TaskStepResult> Results => _steps.Results;

    public static void MarkFailed()
    {
        if (Current.Value is { } scope)
            Interlocked.Increment(ref scope._failureCount);
    }

    public void Dispose()
    {
        _steps.Dispose();
        Current.Value = _parent;
    }
}
