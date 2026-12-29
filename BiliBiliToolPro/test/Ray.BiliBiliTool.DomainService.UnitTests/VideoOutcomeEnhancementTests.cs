using Microsoft.Extensions.Logging.Abstractions;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Daily;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Relation;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Video;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain.Exceptions;
using Ray.BiliBiliTool.DomainService.Dtos;

namespace Ray.BiliBiliTool.DomainService.UnitTests;

public class VideoOutcomeEnhancementTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task DisabledOrCompletedActions_DoNotFetchAnyVideo(bool enabled, bool completed)
    {
        await Service((_, _) => throw new InvalidOperationException("No requests expected"), enabled)
            .WatchAndShareVideo(new DailyTaskInfo { Watch = completed, Share = completed }, EnhancementTest.Cookie());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WatchFailure_NeverFallsThroughToShare(bool openingFails)
    {
        var heartbeats = 0;
        var shares = 0;
        var service = Service((method, _) =>
        {
            if (method == nameof(IApiApi.UploadVideoHeartbeat))
                return Task.FromResult(new BiliApiResponse { Code = ++heartbeats == 1 && !openingFails ? 0 : -400 });
            if (method == nameof(IApiApi.ShareVideo))
            {
                shares++;
                return Task.FromResult(new BiliApiResponse { Code = 0 });
            }
            return SourceResponse(method);
        });
        await Assert.ThrowsAsync<BiliBusinessException>(() => service.WatchAndShareVideo(new(), EnhancementTest.Cookie()));
        Assert.Equal(openingFails ? 1 : 2, heartbeats);
        Assert.Equal(0, shares);
    }

    [Theory]
    [InlineData("BVsynthetic", "https://www.bilibili.com/video/BVsynthetic/")]
    [InlineData("BVsynthetic/unsafe", "https://www.bilibili.com/video/av123/")]
    public async Task Sharing_UsesTheCurrentVideoPageAsReferer(string bvid, string expected)
    {
        var video = Video();
        video.Bvid = bvid;
        var service = Service((method, arguments) =>
        {
            Assert.Equal(nameof(IApiApi.ShareVideo), method);
            Assert.Equal(expected, arguments[2]);
            return Task.FromResult(new BiliApiResponse { Code = 0 });
        });
        await service.ShareVideo(video, EnhancementTest.Cookie());
    }

    [Theory]
    [InlineData(-412)]
    [InlineData(-400)]
    [InlineData(null)]
    public async Task Sharing_UnconfirmedResponsesAreFailuresAndAreNeverRetried(int? code)
    {
        var calls = 0;
        var service = Service((method, _) =>
        {
            Assert.Equal(nameof(IApiApi.ShareVideo), method);
            calls++;
            return Task.FromResult(code is null ? null! : new BiliApiResponse { Code = code.Value });
        });
        await Assert.ThrowsAsync<BiliBusinessException>(() => service.ShareVideo(Video(), EnhancementTest.Cookie()));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("business-error")]
    [InlineData("missing-data")]
    [InlineData("empty-list")]
    [InlineData("null")]
    public async Task RankingErrors_DoNotUseUntrustedDataOrPickFromAnEmptyList(string scenario)
    {
        var response = scenario == "null" ? null : new BiliApiResponse<Ranking>
        {
            Code = scenario == "business-error" ? -400 : 0,
            Data = scenario == "missing-data" ? null : new Ranking { List = scenario == "empty-list" ? [] : [RankingVideo()] },
        };
        await Assert.ThrowsAsync<BiliBusinessException>(() => Service((_, _) => Task.FromResult(response!)).GetRandomVideoOfRanking());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task ShortVideos_DoNotProduceAnInvalidRandomRange(int duration)
    {
        var video = Video();
        video.Duration = duration;
        var calls = 0;
        await Service((method, arguments) =>
        {
            Assert.Equal(nameof(IApiApi.UploadVideoHeartbeat), method);
            calls++;
            Assert.InRange(Assert.IsType<int>(arguments[1]), 0, 1);
            return Task.FromResult(new BiliApiResponse { Code = 0 });
        }).WatchVideo(video, EnhancementTest.Cookie());
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Cancellation_ReachesTheVideoHeartbeatRequest()
    {
        using var cancellation = new CancellationTokenSource();
        var calls = 0;
        var service = Service((method, arguments) =>
        {
            calls++;
            Assert.Equal(nameof(IApiApi.UploadVideoHeartbeat), method);
            Assert.Equal(cancellation.Token, Assert.IsType<CancellationToken>(arguments[^1]));
            cancellation.Cancel();
            return Task.FromCanceled<BiliApiResponse>(cancellation.Token);
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.WatchVideo(Video(), EnhancementTest.Cookie(), cancellation.Token));
        Assert.Equal(1, calls);
    }

    private static VideoDomainService Service(Func<string, object?[], object?> handler, bool enabled = true) => new(
        NullLogger<VideoDomainService>.Instance,
        EnhancementTest.Options(new DailyTaskOptions { IsWatchVideo = enabled, IsShareVideo = enabled }),
        EnhancementTest.Api<IApiApi>(handler));

    private static object SourceResponse(string method) => method switch
    {
        nameof(IApiApi.GetFollowings) => Task.FromResult(new BiliApiResponse<GetFollowingsResponse> { Code = 0, Data = new() }),
        nameof(IApiApi.GetRegionRankingVideosV2) => Task.FromResult(new BiliApiResponse<Ranking> { Code = 0, Data = new() { List = [RankingVideo()] } }),
        _ => throw new InvalidOperationException("Unexpected request: " + method),
    };

    private static VideoInfoDto Video() => new() { Aid = "123", Bvid = "BVsynthetic", Cid = 1, Title = "synthetic", Duration = 60 };
    private static RankingInfo RankingVideo() => new() { Aid = 123, Bvid = "BVsynthetic", Cid = 1, Title = "synthetic", Duration = 60 };
}
