using System.Reflection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ray.BiliBiliTool.Agent;

namespace Ray.BiliBiliTool.DomainService.UnitTests;

internal static class EnhancementTest
{
    public static T Api<T>(Func<string, object?[], object?> handler) where T : class
    {
        var service = DispatchProxy.Create<T, EnhancementApiProxy>();
        ((EnhancementApiProxy)(object)service).Handler = handler;
        return service;
    }

    public static IOptionsMonitor<T> Options<T>(T value) => new TestOptions<T>(value);

    public static BiliCookie Cookie(string userId = "123") => new(new Dictionary<string, string>
    {
        ["DedeUserID"] = userId, ["SESSDATA"] = "synthetic-session", ["bili_jct"] = "synthetic-csrf", ["buvid3"] = "synthetic-device",
    });

    private sealed class TestOptions<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}

public class EnhancementApiProxy : DispatchProxy
{
    public Func<string, object?[], object?> Handler { get; set; } = null!;
    protected override object? Invoke(MethodInfo? method, object?[]? arguments) => Handler(method!.Name, arguments ?? []);
}

internal sealed class EnhancementClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 29, 8, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
}

internal sealed class EnhancementTestDelay : Ray.BiliBiliTool.DomainService.Enhancements.IEnhancementDelay
{
    public List<TimeSpan> Durations { get; } = [];
    public Action? OnWait { get; set; }
    public Task WaitAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        Durations.Add(duration);
        OnWait?.Invoke();
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }
}

internal sealed class EnhancementLogger<T> : ILogger<T>
{
    public List<string> Messages { get; } = [];
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel level) => true;
    public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        Messages.Add(formatter(state, exception) + (exception is null ? "" : exception.ToString()));
    }
}
