using System.Text.RegularExpressions;
using Ray.BiliBiliTool.Domain.Exceptions;

namespace Ray.BiliBiliTool.Domain.Tasks;

public enum TaskStepStatus
{
    Succeeded,
    Skipped,
    Failed,
}

public sealed record TaskStepResult(
    string Name, TaskStepStatus Status, string? Reason = null, TaskExecutionReceipt? Receipt = null
);

public sealed class TaskStepAccumulator : IDisposable
{
    private static readonly AsyncLocal<TaskStepAccumulator?> Current = new();
    private readonly TaskStepAccumulator? _parent = Current.Value;
    private readonly List<TaskStepResult> _results = [];
    private readonly object _gate = new();
    private bool _disposed;

    public TaskStepAccumulator() => Current.Value = this;

    public IReadOnlyList<TaskStepResult> Results
    {
        get { lock (_gate) return _results.ToArray(); }
    }

    public bool HasFailures => Results.Any(result => result.Status == TaskStepStatus.Failed);

    public static void Record(string name, TaskStepStatus status, string? reason = null,
        TaskExecutionReceipt? receipt = null) => Current.Value?.Add(new(name, status, reason, receipt));

    public void Add(TaskStepResult result)
    {
        var clean = result with { Name = CleanText(result.Name, 32), Reason = CleanText(result.Reason, 120) };
        lock (_gate)
        {
            int position = _results.FindIndex(existing => existing.Name == clean.Name);
            if (position >= 0)
            {
                if (_results[position].Status < clean.Status)
                    _results[position] = clean;
            }
            else if (_results.Count < 64)
            {
                _results.Add(clean);
            }
            else if (clean.Status == TaskStepStatus.Failed)
            {
                int replaceable = _results.FindLastIndex(existing => existing.Status != TaskStepStatus.Failed);
                if (replaceable >= 0) _results[replaceable] = clean;
            }
        }
    }

    public string? Summary => Summarize(Results);

    public static string? Summarize(IReadOnlyList<TaskStepResult> results)
    {
        if (results.Count == 0) return null;
        var header = $"步骤：成功 {results.Count(result => result.Status == TaskStepStatus.Succeeded)} / 跳过 {results.Count(result => result.Status == TaskStepStatus.Skipped)} / 失败 {results.Count(result => result.Status == TaskStepStatus.Failed)}";
        var details = results.OrderByDescending(result => result.Status).Select(result =>
            $"{result.Name}：{StatusText(result.Status)}{(string.IsNullOrEmpty(result.Reason) ? "" : $"（{result.Reason}）")}");
        return CleanText(header + "；" + string.Join("；", details), 512);
    }

    public static string CleanText(string? value, int maximum = 512)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        value = value[..Math.Min(value.Length, 4096)].Replace('\r', ' ').Replace('\n', ' ');
        value = Regex.Replace(value,
            @"(?i)(\b(?:SESSDATA|bili_jct|BDUSS|STOKEN|access_key|access_token|refresh_token|auth_code|token|csrf|cookie|authorization)\b[""']?\s*[:=]\s*)(?:""[^""]*""|'[^']*'|[^;\s,&}\]]+)",
            "$1***", RegexOptions.None, TimeSpan.FromMilliseconds(100));
        value = Regex.Replace(value, @"(?i)\bBearer\s+[A-Za-z0-9._~+/=-]+", "Bearer ***",
            RegexOptions.None, TimeSpan.FromMilliseconds(100));
        value = value.Trim();
        return value.Length <= maximum ? value : value[..Math.Max(0, maximum)];
    }

    public static string DescribeException(Exception exception) => exception switch
    {
        HttpRequestException => "网络请求失败，未确认执行结果",
        System.Text.Json.JsonException => "接口响应格式异常，未确认执行结果",
        BiliBusinessException or InvalidOperationException => CleanText(exception.Message, 120),
        _ => $"执行异常（{exception.GetType().Name}），未确认执行结果",
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Current.Value = _parent;
        if (_parent is not null)
            foreach (var result in Results) _parent.Add(result);
    }

    private static string StatusText(TaskStepStatus status) => status switch
    {
        TaskStepStatus.Succeeded => "成功",
        TaskStepStatus.Skipped => "跳过",
        _ => "失败",
    };
}
