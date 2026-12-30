using Microsoft.Extensions.Logging.Abstractions;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Relation;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Video;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain.Exceptions;
using Ray.BiliBiliTool.DomainService.Enhancements;

namespace Ray.BiliBiliTool.DomainService.UnitTests;

public class RankingCacheEnhancementTests
{
    [Fact]
    public async Task SuccessfulRankingsExpireAfterFiveMinutes()
    {
        var clock = new EnhancementClock();
        using var cache = new RankingVideoCache(clock);
        int calls = 0;
        Task<IReadOnlyList<RankingInfo>> LoadAsync(CancellationToken token)
        {
            calls++;
            return Task.FromResult<IReadOnlyList<RankingInfo>>([Video(calls)]);
        }
        Assert.Equal(1, Assert.Single(await cache.GetOrLoadAsync(LoadAsync)).Aid);
        clock.Now = clock.Now.AddMinutes(4).AddSeconds(59);
        Assert.Equal(1, Assert.Single(await cache.GetOrLoadAsync(LoadAsync)).Aid);
        clock.Now = clock.Now.AddSeconds(1);
        Assert.Equal(2, Assert.Single(await cache.GetOrLoadAsync(LoadAsync)).Aid);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task FailuresCoolDownBrieflyAndRecoverWithoutRestartingTheWebHost()
    {
        var clock = new EnhancementClock();
        using var cache = new RankingVideoCache(clock);
        int calls = 0;
        Task<IReadOnlyList<RankingInfo>> LoadAsync(CancellationToken token)
        {
            calls++;
            if (calls == 1) throw new HttpRequestException("synthetic-private-request");
            return Task.FromResult<IReadOnlyList<RankingInfo>>([Video(7)]);
        }
        var error = await Assert.ThrowsAsync<BiliBusinessException>(() => cache.GetOrLoadAsync(LoadAsync));
        Assert.DoesNotContain("synthetic-private-request", error.Message);
        clock.Now = clock.Now.AddSeconds(29);
        await Assert.ThrowsAsync<BiliBusinessException>(() => cache.GetOrLoadAsync(LoadAsync));
        Assert.Equal(1, calls);
        clock.Now = clock.Now.AddSeconds(1);
        Assert.Equal(7, Assert.Single(await cache.GetOrLoadAsync(LoadAsync)).Aid);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task ConcurrentRequestsShareOneLoad()
    {
        using var cache = new RankingVideoCache();
        int calls = 0;
        async Task<IReadOnlyList<RankingInfo>> LoadAsync(CancellationToken token)
        {
            Interlocked.Increment(ref calls);
            await Task.Yield();
            return [Video(8)];
        }
        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(position => cache.GetOrLoadAsync(LoadAsync)));
        Assert.Equal(1, calls);
        Assert.All(results, result => Assert.Equal(8, Assert.Single(result).Aid));
    }

    [Fact]
    public async Task CancellationIsNotCachedAsAnApiFailure()
    {
        using var cache = new RankingVideoCache();
        using var cancellation = new CancellationTokenSource();
        int calls = 0;
        Task<IReadOnlyList<RankingInfo>> LoadAsync(CancellationToken token)
        {
            calls++;
            if (calls == 1)
            {
                cancellation.Cancel();
                token.ThrowIfCancellationRequested();
            }
            return Task.FromResult<IReadOnlyList<RankingInfo>>([Video(9)]);
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.GetOrLoadAsync(LoadAsync, cancellation.Token));
        Assert.Equal(9, Assert.Single(await cache.GetOrLoadAsync(LoadAsync)).Aid);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task CancellingOneWaiterDoesNotCancelAnotherCallersLoad()
    {
        using var cache = new RankingVideoCache();
        using var cancellation = new CancellationTokenSource();
        var loaded = new TaskCompletionSource<IReadOnlyList<RankingInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = cache.GetOrLoadAsync(token => loaded.Task.WaitAsync(token));
        var waiter = cache.GetOrLoadAsync(token => throw new InvalidOperationException(), cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiter);
        loaded.SetResult([Video(10)]);
        Assert.Equal(10, Assert.Single(await active).Aid);
    }

    [Fact]
    public async Task CachedDtosCannotBeMutatedByTheLoaderOrOtherAccounts()
    {
        using var cache = new RankingVideoCache();
        var source = Video(11);
        var first = Assert.Single(await cache.GetOrLoadAsync(token => Task.FromResult<IReadOnlyList<RankingInfo>>([source])));
        first.Title = "changed by account";
        source.Title = "changed by loader";
        var second = Assert.Single(await cache.GetOrLoadAsync(token => throw new InvalidOperationException()));
        Assert.Equal("synthetic", second.Title);
        Assert.NotSame(first, second);
    }

    [Fact]
    public async Task EmptyOrInvalidListsCannotBeCachedAsSuccessfulRankings()
    {
        using var cache = new RankingVideoCache();
        await Assert.ThrowsAsync<BiliBusinessException>(() => cache.GetOrLoadAsync(token =>
            Task.FromResult<IReadOnlyList<RankingInfo>>([Video(0)])));
    }

    [Fact]
    public async Task MultipleDomainServiceInstancesReuseTheSameRankingButNotAccountCookies()
    {
        using var cache = new RankingVideoCache();
        int calls = 0;
        var api = EnhancementTest.Api<IApiApi>((method, arguments) =>
        {
            Assert.Equal(nameof(IApiApi.GetRegionRankingVideosV2), method);
            Assert.Single(arguments);
            Assert.IsType<CancellationToken>(arguments[0]);
            calls++;
            return Task.FromResult(new BiliApiResponse<Ranking> { Code = 0, Data = new() { List = [Video(12)] } });
        });
        VideoDomainService Service() => new(NullLogger<VideoDomainService>.Instance,
            EnhancementTest.Options(new DailyTaskOptions()), api, rankingCache: cache);
        Assert.Equal(12, (await Service().GetRandomVideoOfRanking()).Aid);
        Assert.Equal(12, (await Service().GetRandomVideoOfRanking()).Aid);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RegionalChoiceIsOptionalAndDoesNotPolluteGlobalRanking(bool regional)
    {
        using var cache = new RankingVideoCache();
        int regionalReads = 0, globalReads = 0;
        var api = EnhancementTest.Api<IApiApi>((method, arguments) =>
        {
            if (method == nameof(IApiApi.GetFollowings))
                return Task.FromResult(new BiliApiResponse<GetFollowingsResponse> { Code = 0, Data = new() });
            if (method == nameof(IApiApi.GetRegionalRankingAsync))
            {
                Assert.Contains(Assert.IsType<int>(arguments[0]), new[] { 1, 3, 4, 5, 36, 119, 155, 160, 181 });
                Assert.IsType<CancellationToken>(arguments[1]);
                regionalReads++;
                return Task.FromResult(new BiliApiResponse<Ranking> { Code = 0, Data = new() { List = [Video(22)] } });
            }
            Assert.Equal(nameof(IApiApi.GetRegionRankingVideosV2), method);
            globalReads++;
            return Task.FromResult(new BiliApiResponse<Ranking> { Code = 0, Data = new() { List = [Video(11)] } });
        });
        var service = new VideoDomainService(NullLogger<VideoDomainService>.Instance,
            EnhancementTest.Options(new DailyTaskOptions { UseRegionalRanking = regional }), api, rankingCache: cache);
        Assert.Equal(11, (await service.GetRandomVideoOfRanking()).Aid);
        var choice = await service.GetRandomVideoForWatchAndShare(EnhancementTest.Cookie());
        Assert.Equal(regional ? "22" : "11", choice.Aid);
        Assert.Equal(11, (await service.GetRandomVideoOfRanking()).Aid);
        Assert.Equal(regional ? 1 : 0, regionalReads);
        Assert.Equal(1, globalReads);
    }

    [Theory]
    [InlineData("no-response")]
    [InlineData("missing-count")]
    [InlineData("business-error")]
    public async Task InvalidUploadMetadataIsNotAnEmptyChannel(string failure)
    {
        var api = EnhancementTest.Api<IApiApi>((method, _) =>
        {
            Assert.Equal(nameof(IApiApi.SearchVideosByUpId), method);
            return Task.FromResult<BiliApiResponse<SearchUpVideosResponse>>(failure == "no-response" ? null! : new()
            {
                Code = failure == "business-error" ? -400 : 0,
                Data = new() { Page = new(), List = new() },
            });
        });
        var service = new VideoDomainService(NullLogger<VideoDomainService>.Instance,
            EnhancementTest.Options(new DailyTaskOptions()), api);
        var cookie = EnhancementTest.Cookie();
        await Assert.ThrowsAsync<BiliBusinessException>(() => service.GetVideoCountOfUp(10, cookie));
        await Assert.ThrowsAsync<BiliBusinessException>(() => service.GetRandomVideoOfUp(10, 1, cookie));
    }

    private static RankingInfo Video(long aid) => new() { Aid = aid, Bvid = "BVsynthetic" + aid, Title = "synthetic" };
}
