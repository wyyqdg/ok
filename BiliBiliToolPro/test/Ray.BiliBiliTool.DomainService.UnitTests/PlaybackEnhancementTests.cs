using Microsoft.Extensions.Logging.Abstractions;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Video;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Daily;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Relation;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain.Exceptions;
using Ray.BiliBiliTool.DomainService.Dtos;
using Ray.BiliBiliTool.DomainService.Enhancements;
using Xunit;

namespace Ray.BiliBiliTool.DomainService.UnitTests;

public class PlaybackEnhancementTests
{
    [Theory]
    [InlineData(40, 60, new[] { 0, 15, 30, 40, 40 })]
    [InlineData(8, 60, new[] { 0, 8, 8 })]
    [InlineData(120, 20, new[] { 0, 15, 20, 20 })]
    public async Task Playback_ReportsOnlyTimeActuallyWaitedAndEndsAtTheRequestedLimit(int duration, int limit, int[] expectedProgress)
    {
        var fixture = new Fixture { Duration = duration };
        fixture.Options.UpFriendlyWatchSeconds = limit;
        await fixture.Service().WatchAsync(Video(), EnhancementTest.Cookie(), CancellationToken.None);
        Assert.Equal(expectedProgress, fixture.Heartbeats.Select(request => request.Played_time));
        Assert.Equal(Math.Min(duration, limit), fixture.Delay.Durations.Sum(wait => wait.TotalSeconds));
        Assert.Equal(1, fixture.Heartbeats[0].Play_type);
        Assert.Equal(2, fixture.Heartbeats[^1].Play_type);
        Assert.All(fixture.Heartbeats, request =>
        {
            Assert.Equal(456, request.Cid);
            Assert.Equal(request.Played_time, request.Real_played_time);
            Assert.Equal(request.Played_time, request.Realtime);
            Assert.Equal(fixture.Heartbeats[0].Start_ts, request.Start_ts);
        });
    }

    [Fact]
    public async Task Disabled_IsStrictlyReadOnlyAndDoesNotFetchMetadata()
    {
        var fixture = new Fixture();
        fixture.Options.IsUpFriendlyMode = false;
        await fixture.Service().WatchAsync(Video(), EnhancementTest.Cookie(), CancellationToken.None);
        Assert.Equal(0, fixture.MetadataRequests);
        Assert.Empty(fixture.Heartbeats);
        Assert.Empty(fixture.Delay.Durations);
    }

    [Theory]
    [InlineData("cid")]
    [InlineData("duration")]
    [InlineData("aid")]
    [InlineData("error")]
    public async Task InvalidMetadata_CannotStartASession(string defect)
    {
        var fixture = new Fixture();
        if (defect == "cid") fixture.Cid = 0;
        if (defect == "duration") fixture.Duration = 0;
        if (defect == "aid") fixture.Aid = 999;
        if (defect == "error") fixture.MetadataCode = -412;
        await Assert.ThrowsAsync<BiliBusinessException>(() => fixture.Service().WatchAsync(Video(), EnhancementTest.Cookie(), CancellationToken.None));
        Assert.Empty(fixture.Heartbeats);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task HeartbeatFailure_StopsSubsequentRequests(int failingRequest)
    {
        var fixture = new Fixture { FailureAt = failingRequest };
        await Assert.ThrowsAsync<BiliBusinessException>(() => fixture.Service().WatchAsync(Video(), EnhancementTest.Cookie(), CancellationToken.None));
        Assert.Equal(failingRequest, fixture.Heartbeats.Count);
        Assert.DoesNotContain(fixture.Heartbeats, request => request.Play_type == 2);
    }

    [Fact]
    public async Task CancelledDelay_CannotFabricateRemainingProgress()
    {
        var fixture = new Fixture();
        using var cancellation = new CancellationTokenSource();
        fixture.Delay.OnWait = cancellation.Cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Service().WatchAsync(Video(), EnhancementTest.Cookie(), cancellation.Token));
        Assert.Equal(0, Assert.Single(fixture.Heartbeats).Played_time);
    }

    [Fact]
    public async Task EnhancedWatchFailure_PreventsShareAndFavoriteActions()
    {
        var fixture = new Fixture { MetadataCode = -412 };
        int writes = 0;
        var api = EnhancementTest.Api<IApiApi>((method, _) =>
        {
            if (method == nameof(IApiApi.GetRegionRankingVideosV2))
                return Task.FromResult(new BiliApiResponse<Ranking> { Code = 0, Data = new() { List = [new() { Aid = 123, Bvid = "BVsynthetic", Title = "synthetic", Cid = 456, Duration = 60 }] } });
            if (method == nameof(IApiApi.GetFollowings))
                return Task.FromResult(new BiliApiResponse<GetFollowingsResponse> { Code = 0, Data = new() });
            writes++;
            throw new InvalidOperationException(method);
        });
        var service = new VideoDomainService(NullLogger<VideoDomainService>.Instance,
            EnhancementTest.Options(fixture.Options), api, fixture.Service(), EnhancementTest.Api<IFavoriteCollectionService>((_, _) =>
            {
                writes++;
                return Task.FromResult(true);
            }));
        fixture.Options.IsWatchVideo = true;
        fixture.Options.IsShareVideo = true;
        fixture.Options.SelectFavorite = true;
        await Assert.ThrowsAsync<BiliBusinessException>(() => service.WatchAndShareVideo(new DailyTaskInfo { Watch = false, Share = false }, EnhancementTest.Cookie(), CancellationToken.None));
        Assert.Equal(0, writes);
    }

    private static VideoInfoDto Video() => new() { Aid = "123", Bvid = "BVsynthetic", Title = "synthetic" };

    private sealed class Fixture
    {
        public DailyTaskOptions Options { get; } = new() { IsUpFriendlyMode = true };
        public EnhancementTestDelay Delay { get; } = new();
        public List<UploadVideoHeartbeatRequest> Heartbeats { get; } = [];
        public int MetadataRequests { get; private set; }
        public long Aid { get; set; } = 123;
        public long Cid { get; set; } = 456;
        public int Duration { get; set; } = 60;
        public int MetadataCode { get; set; }
        public int FailureAt { get; set; }

        public PlaybackSessionService Service() => new(EnhancementTest.Api<IApiApi>((method, arguments) =>
        {
            if (method == nameof(IApiApi.GetVideoDetail))
            {
                MetadataRequests++;
                return Task.FromResult(new BiliApiResponse<VideoDetail> { Code = MetadataCode,
                    Data = new() { Aid = Aid, Cid = Cid, Bvid = "BVsynthetic", Title = "synthetic", Duration = Duration } });
            }
            if (method == nameof(IApiApi.UploadVideoHeartbeat))
            {
                Heartbeats.Add((UploadVideoHeartbeatRequest)arguments[2]!);
                return Task.FromResult(new BiliApiResponse { Code = Heartbeats.Count == FailureAt ? -403 : 0 });
            }
            throw new NotSupportedException(method);
        }), EnhancementTest.Options(Options), Delay, NullLogger<PlaybackSessionService>.Instance);
    }
}
