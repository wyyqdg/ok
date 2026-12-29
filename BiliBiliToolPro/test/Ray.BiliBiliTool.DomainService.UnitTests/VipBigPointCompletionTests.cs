using System.Reflection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.VipBigPoint;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain.Exceptions;

namespace Ray.BiliBiliTool.DomainService.UnitTests;

public class VipBigPointCompletionTests
{
    [Fact]
    public async Task Completion_RequiresConfirmedServerStateAndDoesNotInventEarnedPoints()
    {
        var fixture = new ApiFixture();
        var service = fixture.CreateService();
        var cookie = Cookie();

        await service.ReceiveAndCompleteAsync(Combine(1, 0), "日常任务", "ogvwatchnew", cookie,
            (taskCode, account) => service.CompleteV2Async(taskCode, account));

        Assert.Equal(1, fixture.CompleteCalls);
        Assert.Equal(1, fixture.ConfirmCalls);
        Assert.Contains(fixture.Logger.Messages, message => message.Contains("服务端任务状态已完成", StringComparison.Ordinal));
        Assert.DoesNotContain(fixture.Logger.Messages, message => message.Contains("+10", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CompletionFailure_CannotBeHiddenByAHighBalanceOrAnOlderCompletedState()
    {
        var fixture = new ApiFixture { CompletionCode = -400 };
        var service = fixture.CreateService();

        var error = await Assert.ThrowsAsync<BiliBusinessException>(() => service.ReceiveAndCompleteAsync(
            Combine(1, 0), "日常任务", "ogvwatchnew", Cookie(),
            (taskCode, account) => service.CompleteV2Async(taskCode, account)));

        Assert.Contains("完成接口未返回成功", error.Message);
        Assert.Equal(1, fixture.CompleteCalls);
        Assert.Equal(0, fixture.ConfirmCalls);
        Assert.DoesNotContain(fixture.Logger.Messages, message => message.Contains("确认：成功", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(1, 1)]
    [InlineData(3, 0)]
    public async Task Confirmation_NotCompletedOrNotCounted_IsARealFailure(int state, int completedTimes)
    {
        var fixture = new ApiFixture { Confirmation = new() { Code = 0, Data = Combine(state, completedTimes) } };
        var service = fixture.CreateService();

        var error = await Assert.ThrowsAsync<BiliBusinessException>(() => service.ReceiveAndCompleteAsync(
            Combine(1, 0), "日常任务", "ogvwatchnew", Cookie(), (_, _) => Task.FromResult(true)));

        Assert.Contains("ogvwatchnew", error.Message);
        Assert.Contains("未获得服务端完成确认", error.Message);
        Assert.Equal(1, fixture.ConfirmCalls);
        Assert.DoesNotContain(fixture.Logger.Messages, message => message.Contains("确认：成功", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Confirmation_MissingTaskOrModule_DoesNotTurnAnUnverifiedTaskGreen(bool missingModule)
    {
        var response = Combine(3, 1);
        if (missingModule)
            response.Task_info.Modules.Clear();
        else
            response.Task_info.Modules[0].common_task_item.Clear();
        var fixture = new ApiFixture { Confirmation = new() { Code = 0, Data = response } };

        await Assert.ThrowsAsync<BiliBusinessException>(() => fixture.CreateService().ReceiveAndCompleteAsync(
            Combine(1, 0), "日常任务", "ogvwatchnew", Cookie(), (_, _) => Task.FromResult(true)));

        Assert.Equal(1, fixture.ConfirmCalls);
    }

    [Theory]
    [InlineData("task_info")]
    [InlineData("modules")]
    [InlineData("point_info")]
    public async Task Combine_RejectsExplicitlyNullRequiredData(string nullField)
    {
        var response = Combine(3, 1);
        if (nullField == "task_info") response.Task_info = null!;
        if (nullField == "modules") response.Task_info.Modules = null!;
        if (nullField == "point_info") response.point_info = null!;
        var fixture = new ApiFixture { Confirmation = new() { Code = 0, Data = response } };

        var error = await Assert.ThrowsAsync<BiliBusinessException>(() => fixture.CreateService().GetCombineAsync(Cookie()));

        Assert.Contains("任务总览缺少有效数据", error.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-101)]
    public async Task Combine_DoesNotSuppressEmptyOrBusinessErrorResponses(int code)
    {
        var fixture = new ApiFixture { Confirmation = new() { Code = code } };

        await Assert.ThrowsAsync<BiliBusinessException>(() => fixture.CreateService().GetCombineAsync(Cookie()));
    }

    [Fact]
    public async Task Confirmation_NetworkOrParsingFailure_IsNotSwallowed()
    {
        var expected = new InvalidOperationException("fixture response parsing failure");
        var fixture = new ApiFixture { ConfirmationError = expected };

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.CreateService().ReceiveAndCompleteAsync(
            Combine(1, 0), "日常任务", "ogvwatchnew", Cookie(), (_, _) => Task.FromResult(true)));

        Assert.Same(expected, error);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AlreadyCompletedOrUnavailableTask_KeepsUpstreamSkipBehavior(bool alreadyCompleted)
    {
        var initial = Combine(3, 1);
        if (!alreadyCompleted)
            initial.Task_info.Modules.Clear();
        var fixture = new ApiFixture();
        var completionCalls = 0;

        await fixture.CreateService().ReceiveAndCompleteAsync(initial, "日常任务", "ogvwatchnew", Cookie(),
            (_, _) => { completionCalls++; return Task.FromResult(true); });

        Assert.Equal(0, completionCalls);
        Assert.Equal(0, fixture.ConfirmCalls);
    }

    private static VipBigPointCombine Combine(int state, int completedTimes) => new()
    {
        point_info = new(4835, 0, 0, 0),
        Task_info = new()
        {
            Modules = [new()
            {
                module_title = "日常任务",
                common_task_item = [new()
                {
                    title = "观看剧集", task_code = "ogvwatchnew", state = state, complete_times = completedTimes,
                }],
            }],
        },
    };

    private static BiliCookie Cookie() => new(new Dictionary<string, string>
    {
        ["DedeUserID"] = "123", ["SESSDATA"] = "synthetic", ["bili_jct"] = "synthetic", ["buvid3"] = "synthetic",
    });

    private sealed class ApiFixture
    {
        public int CompletionCode { get; init; }
        public int CompleteCalls { get; private set; }
        public int ConfirmCalls { get; private set; }
        public Exception? ConfirmationError { get; init; }
        public BiliApiResponse<VipBigPointCombine> Confirmation { get; init; } = new() { Code = 0, Data = Combine(3, 1) };
        public RecordingLogger Logger { get; } = new();

        public VipBigPointDomainService CreateService()
        {
            var api = Proxy.Create(method =>
            {
                if (method == nameof(IApiApi.GetCombineAsync))
                {
                    ConfirmCalls++;
                    return ConfirmationError is null ? Task.FromResult(Confirmation)
                        : Task.FromException<BiliApiResponse<VipBigPointCombine>>(ConfirmationError);
                }
                if (method == nameof(IApiApi.VipBigPointCompleteV2))
                {
                    CompleteCalls++;
                    return Task.FromResult(new BiliApiResponse { Code = CompletionCode });
                }
                throw new InvalidOperationException($"Unexpected API: {method}");
            });
            return new(Logger, new StaticOptionsMonitor(), null!, api, null!, null!);
        }
    }

    private sealed class StaticOptionsMonitor : IOptionsMonitor<VipBigPointOptions>
    {
        public VipBigPointOptions CurrentValue { get; } = new();
        public VipBigPointOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<VipBigPointOptions, string?> listener) => null;
    }

    private sealed class RecordingLogger : ILogger<VipBigPointDomainService>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }

    public class Proxy : DispatchProxy
    {
        private Func<string, object> _handler = null!;
        public static IApiApi Create(Func<string, object> handler)
        {
            var api = Create<IApiApi, Proxy>();
            ((Proxy)(object)api)._handler = handler;
            return api;
        }
        protected override object Invoke(MethodInfo? method, object?[]? args) => _handler(method!.Name);
    }
}
