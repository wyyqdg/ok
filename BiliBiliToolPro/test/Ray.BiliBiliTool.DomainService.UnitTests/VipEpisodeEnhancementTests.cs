using Microsoft.Extensions.Logging.Abstractions;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Video;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.VipBigPoint;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Ray.BiliBiliTool.Agent.Enhancements;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain.Exceptions;
using Ray.BiliBiliTool.DomainService.Enhancements;
using Ray.BiliBiliTool.DomainService.Interfaces;
using Xunit;
using StartOgvWatchRequest = Ray.BiliBiliTool.Agent.Enhancements.StartOgvWatchRequest;
using CompleteOgvWatchRequest = Ray.BiliBiliTool.Agent.Enhancements.CompleteOgvWatchRequest;
using StartOgvWatchResponse = Ray.BiliBiliTool.Agent.Enhancements.StartOgvWatchResponse;

namespace Ray.BiliBiliTool.DomainService.UnitTests;

public class VipEpisodeEnhancementTests
{
    [Fact]
    public async Task AuthorizedFlow_WaitsForServerThenRequiresAuthoritativeCompletion()
    {
        var fixture = new Fixture { InitialState = 0 };
        Assert.Equal(VipEpisodeWatchResult.Confirmed,
            await fixture.Service().CompleteAsync(EnhancementTest.Cookie(), CancellationToken.None));
        Assert.Equal(new[] { "receive", "start", "complete" }, fixture.Calls);
        Assert.Equal(TimeSpan.FromSeconds(65), Assert.Single(fixture.Delay.Durations));
        Assert.Equal(2, fixture.Snapshots);
        Assert.Equal("synthetic-tv-token", fixture.Start!.access_key);
        Assert.Null(fixture.Start.csrf);
        Assert.False(string.IsNullOrWhiteSpace(fixture.Start.sign));
        Assert.Equal(900, fixture.Completion!.task_id);
        Assert.Equal("synthetic-task-token", fixture.Completion.token);
        Assert.False(string.IsNullOrWhiteSpace(fixture.Completion.task_sign));
    }

    [Fact]
    public async Task AlreadyComplete_IsReadOnlyAndDoesNotWaitOrSubmit()
    {
        var fixture = new Fixture { InitialState = 3, InitialCount = 1 };
        Assert.Equal(VipEpisodeWatchResult.AlreadyCompleted,
            await fixture.Service().CompleteAsync(EnhancementTest.Cookie(), CancellationToken.None));
        Assert.Empty(fixture.Calls);
        Assert.Empty(fixture.Delay.Durations);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("expired")]
    [InlineData("other-account")]
    [InlineData("no-season")]
    public async Task MissingPrerequisites_NeverReachTheNetwork(string condition)
    {
        var fixture = new Fixture();
        if (condition == "missing") fixture.Options.AccessKeys.Clear();
        if (condition == "expired") fixture.Options.AccessKeyExpiresAt["123"] = fixture.Clock.Now.AddSeconds(-1).ToUnixTimeSeconds();
        if (condition == "other-account") fixture.Options.AccessKeys = new() { ["456"] = "other-synthetic-token" };
        if (condition == "no-season") fixture.Options.ViewBangumis = "-1";
        await Assert.ThrowsAsync<BiliBusinessException>(() => fixture.Service().CompleteAsync(EnhancementTest.Cookie(), CancellationToken.None));
        Assert.Equal(0, fixture.Snapshots);
        Assert.Empty(fixture.Calls);
    }

    [Theory]
    [InlineData(0, "synthetic-task-token", 60000)]
    [InlineData(900, "", 60000)]
    [InlineData(900, "synthetic-task-token", 0)]
    [InlineData(900, "synthetic-task-token", -1)]
    [InlineData(900, "synthetic-task-token", 3600001)]
    public async Task InvalidServerTaskContext_CannotSubmitCompletion(long taskId, string token, int milliseconds)
    {
        var fixture = new Fixture { TaskId = taskId, TaskToken = token, Milliseconds = milliseconds };
        await Assert.ThrowsAsync<BiliBusinessException>(() => fixture.Service().CompleteAsync(EnhancementTest.Cookie(), CancellationToken.None));
        Assert.DoesNotContain("complete", fixture.Calls);
        Assert.Empty(fixture.Delay.Durations);
    }

    [Theory]
    [InlineData("receive")]
    [InlineData("start")]
    [InlineData("complete")]
    [InlineData("metadata")]
    public async Task BusinessFailure_StopsTheFlowAndCannotBeReportedAsSuccess(string failingStep)
    {
        var fixture = new Fixture { InitialState = 0, FailingStep = failingStep };
        await Assert.ThrowsAsync<BiliBusinessException>(() => fixture.Service().CompleteAsync(EnhancementTest.Cookie(), CancellationToken.None));
        if (failingStep != "complete") Assert.DoesNotContain("complete", fixture.Calls);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(1, 1)]
    [InlineData(3, 0)]
    public async Task SuccessfulHttpResponse_WithoutCompletedServerState_IsAFailure(int state, int count)
    {
        var fixture = new Fixture { FinalState = state, FinalCount = count };
        var error = await Assert.ThrowsAsync<BiliBusinessException>(() => fixture.Service().CompleteAsync(EnhancementTest.Cookie(), CancellationToken.None));
        Assert.Contains("尚未确认", error.Message);
        Assert.Equal(2, fixture.Snapshots);
    }

    [Fact]
    public async Task CancellationDuringCountdown_NeverSendsComplete()
    {
        var fixture = new Fixture();
        using var cancellation = new CancellationTokenSource();
        fixture.Delay.OnWait = cancellation.Cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Service().CompleteAsync(EnhancementTest.Cookie(), cancellation.Token));
        Assert.Equal(new[] { "start" }, fixture.Calls);
    }

    private sealed class Fixture
    {
        public EnhancementClock Clock { get; } = new();
        public EnhancementTestDelay Delay { get; } = new();
        public VipBigPointOptions Options { get; } = new()
        {
            EnableEnhancedOgvWatch = true, ViewBangumis = "33378",
            AccessKeys = new() { ["123"] = "synthetic-tv-token" },
        };
        public List<string> Calls { get; } = [];
        public int Snapshots { get; private set; }
        public int InitialState { get; set; } = 1;
        public int InitialCount { get; set; }
        public int FinalState { get; set; } = 3;
        public int FinalCount { get; set; } = 1;
        public long TaskId { get; set; } = 900;
        public string TaskToken { get; set; } = "synthetic-task-token";
        public int Milliseconds { get; set; } = 60000;
        public string? FailingStep { get; set; }
        public StartOgvWatchRequest? Start { get; private set; }
        public CompleteOgvWatchRequest? Completion { get; private set; }

        public VipEpisodeWatchService Service()
        {
            var episodeApi = EnhancementTest.Api<IEnhancedVipApi>((method, arguments) =>
            {
                if (method == nameof(IEnhancedVipApi.ReceiveAsync))
                {
                    Calls.Add("receive");
                    return Task.FromResult(new BiliApiResponse { Code = FailingStep == "receive" ? -101 : 0 });
                }
                if (method == nameof(IEnhancedVipApi.StartAsync))
                {
                    Calls.Add("start");
                    Start = (StartOgvWatchRequest)arguments[0]!;
                    return Task.FromResult(new BiliApiResponse<StartOgvWatchResponse>
                    {
                        Code = FailingStep == "start" ? -101 : 0,
                        Data = new() { watch_count_down_cfg = new() { task_id = TaskId.ToString(), token = TaskToken, milliseconds = Milliseconds } },
                    });
                }
                Calls.Add("complete");
                Completion = (CompleteOgvWatchRequest)arguments[0]!;
                return Task.FromResult(new BiliApiResponse { Code = FailingStep == "complete" ? -101 : 0 });
            });
            var metadata = EnhancementTest.Api<IApiApi>((method, _) => method == nameof(IApiApi.GetBangumiBySsid)
                ? Task.FromResult(new GetBangumiBySsidResponse
                {
                    Code = FailingStep == "metadata" ? -400 : 0,
                    Result = new() { episodes = [new() { ep_id = 400, cid = 500, status = 2, bvid = "BVsynthetic", long_title = "synthetic", share_copy = "synthetic" }] },
                }) : throw new NotSupportedException(method));
            var vipService = EnhancementTest.Api<IVipBigPointDomainService>((method, _) =>
            {
                if (method != nameof(IVipBigPointDomainService.GetCombineAsync)) throw new NotSupportedException(method);
                Snapshots++;
                return Task.FromResult(Combine(Snapshots == 1 ? InitialState : FinalState, Snapshots == 1 ? InitialCount : FinalCount));
            });
            return new(episodeApi, metadata, vipService, EnhancementTest.Options(Options), Delay,
                NullLogger<VipEpisodeWatchService>.Instance, Clock);
        }
    }

    private static VipBigPointCombine Combine(int state, int count) => new()
    {
        point_info = new(9999, 0, 0, 0),
        Task_info = new() { Modules = [new() { module_title = "日常任务", common_task_item = [new()
        {
            title = "观看剧集", task_code = "ogvwatchnew", state = state, complete_times = count,
        }] }] },
    };
}
