using Microsoft.Extensions.Logging.Abstractions;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.AccountApi;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Article;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Coin;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Relation;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.UpInfo;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Video;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain.Exceptions;
using Ray.BiliBiliTool.Domain.Tasks;
using Ray.BiliBiliTool.DomainService.Enhancements;
using Ray.BiliBiliTool.DomainService.Interfaces;
using Xunit;

namespace Ray.BiliBiliTool.DomainService.UnitTests;

public sealed class DonationBudgetEnhancementTests
{
    [Theory]
    [InlineData(5, 0, 5.9, 4, 1, 0)]
    [InlineData(5, 3, 10.0, 2, 1, 1)]
    [InlineData(3, 3, 5.0, 1, 0, 0)]
    [InlineData(3, 0, 3.9, 3, 0, 0)]
    [InlineData(0, 0, 10.0, 2, 0, 0)]
    public async Task ArticleAndVideoRespectOneBudgetEvenWithStaleBalances(int target, int donated,
        double balance, int reserve, int articles, int videos)
    {
        var fixture = new Fixture { Balance = (decimal)balance, Donated = donated };
        fixture.Options.NumberOfCoins = target;
        fixture.Options.NumberOfProtectedCoins = reserve;
        await fixture.ExecuteAsync();
        Assert.Equal(articles, fixture.ArticleWrites);
        Assert.Equal(videos, fixture.VideoWrites);
    }

    [Theory]
    [InlineData("missing", 0)]
    [InlineData("timeout", 0)]
    [InlineData("rejected", 1)]
    [InlineData("like-error", 0)]
    public async Task OnlyConfirmedRejectionCanReuseTheCoinForAVideo(string failure, int expected)
    {
        var fixture = new Fixture { Error = failure };
        using var steps = new TaskStepAccumulator();
        await fixture.ExecuteAsync();
        Assert.Equal(1, fixture.ArticleWrites);
        Assert.Equal(expected, fixture.VideoWrites);
        Assert.True(steps.HasFailures);
    }

    [Fact]
    public async Task UnconfirmedVideoDoesNotTriggerAnotherWrite()
    {
        var fixture = new Fixture { Error = "video" };
        fixture.Options.NumberOfCoins = 3;
        await Assert.ThrowsAsync<BiliBusinessException>(() => fixture.ExecuteAsync());
        Assert.Equal(1, fixture.VideoWrites);
    }

    [Fact]
    public async Task ConcurrentExecutionsOfTheSameAccountCannotSpendTwice()
    {
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var articles = EnhancementTest.Api<IArticleDomainService>((_, _) => pending.Task);
        var cookie = EnhancementTest.Cookie("91010");
        var running = CoinDonationBudget.ExecuteAsync(cookie, articles, null!, NullLogger.Instance, CancellationToken.None);
        try
        {
            await Assert.ThrowsAsync<BiliBusinessException>(() =>
                CoinDonationBudget.ExecuteAsync(cookie, articles, null!, NullLogger.Instance, CancellationToken.None));
        }
        finally
        {
            pending.TrySetResult(true);
            await running;
        }
        await CoinDonationBudget.ExecuteAsync(cookie, articles, null!, NullLogger.Instance, CancellationToken.None);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public async Task ExpandedSelectionIsOptInAndReusesTheAuthorCount(bool expanded, int expected)
    {
        int counts = 0, attempts = 0;
        var api = EnhancementTest.Api<IApiApi>((method, _) => method switch
        {
            nameof(IApiApi.GetFollowingsByTag) => Task.FromResult(new BiliApiResponse<List<UpInfo>>
                { Code = 0, Data = [new() { Mid = 99, Uname = "synthetic" }] }),
            nameof(IApiApi.GetFollowings) => Task.FromResult(new BiliApiResponse<GetFollowingsResponse> { Code = 0, Data = new() }),
            nameof(IApiApi.GetDonatedCoinsForVideo) => Task.FromResult(new BiliApiResponse<DonatedCoinsForVideo>
                { Code = 0, Data = new() { Multiply = 0 } }),
            _ => throw new InvalidOperationException(method),
        });
        var videos = EnhancementTest.Api<IVideoDomainService>((method, _) => method switch
        {
            nameof(IVideoDomainService.GetVideoCountOfUp) => Task.FromResult(++counts),
            nameof(IVideoDomainService.GetRandomVideoOfUp) => Task.FromResult<UpVideoInfo?>(++attempts == 1 ? null : Video(10)),
            nameof(IVideoDomainService.GetRandomVideoOfRanking) => Task.FromResult(new RankingInfo { Aid = 20, Bvid = "BV20", Title = "test" }),
            nameof(IVideoDomainService.GetVideoDetail) => Detail(expanded ? 10 : 20),
            _ => throw new InvalidOperationException(method),
        });
        var settings = EnhancementTest.Options(new DailyTaskOptions { ExpandCoinCandidateSearch = expanded });
        var service = new DonateCoinDomainService(NullLogger<DonateCoinDomainService>.Instance, settings, null!, null!, videos, api);
        var result = await service.TryGetCanDonatedVideo(EnhancementTest.Cookie());
        Assert.Equal(expanded ? 10L : 20L, result!.Aid);
        Assert.Equal(expected, attempts);
        Assert.Equal(1, counts);
    }

    private static Task<VideoDetail> Detail(long aid) => Task.FromResult(new VideoDetail
        { Aid = aid, Copyright = 1, Title = "synthetic", Bvid = "BV" + aid });

    private static UpVideoInfo Video(long aid) => new() { Aid = aid, Bvid = "BV" + aid, Title = "synthetic", Length = "01:00" };

    private sealed class Fixture
    {
        public DailyTaskOptions Options { get; } = new() { NumberOfCoins = 1, SupportUpIds = "777", SelectLike = true };
        public string? Error { get; init; }
        public int Donated { get; init; }
        public decimal Balance { get; init; } = 7;
        public int ArticleWrites { get; private set; }
        public int VideoWrites { get; private set; }

        public Task ExecuteAsync()
        {
            var cookie = EnhancementTest.Cookie("91011");
            var settings = EnhancementTest.Options(Options);
            var account = EnhancementTest.Api<IAccountApi>((_, _) => Task.FromResult(new BiliApiResponse<CoinBalance>
                { Code = 0, Data = new() { Money = Balance } }));
            var api = EnhancementTest.Api<IApiApi>((method, arguments) =>
            {
                switch (method)
                {
                    case nameof(IApiApi.GetDonateCoinExpAsync):
                        return Task.FromResult(new BiliApiResponse<int?> { Code = 0, Data = Donated * 10 });
                    case nameof(IApiApi.SearchUpArticlesByUpIdAsync):
                        return Task.FromResult(new BiliApiResponse<SearchUpArticlesResponse>
                            { Code = 0, Data = new() { Count = 1, Articles = [new() { Id = 7, Title = "fixture" }] } });
                    case nameof(IApiApi.SearchArticleInfoAsync):
                        Assert.Equal(cookie.ToString(), arguments[1]);
                        return Task.FromResult(new BiliApiResponse<SearchArticleInfoResponse>
                            { Code = 0, Data = new() { Coin = 0, Mid = 777 } });
                    case nameof(IApiApi.AddCoinForArticleAsync):
                        ArticleWrites++;
                        if (Error == "timeout") throw new HttpRequestException();
                        return Task.FromResult(new BiliApiResponse { Code = Error switch
                            { "missing" => int.MinValue, "rejected" => 34005, _ => 0 } });
                    case nameof(IApiApi.LikeAsync):
                        return Task.FromResult(new BiliApiResponse { Code = Error == "like-error" ? -400 : 0 });
                    case nameof(IApiApi.GetDonatedCoinsForVideo):
                        return Task.FromResult(new BiliApiResponse<DonatedCoinsForVideo> { Code = 0, Data = new() { Multiply = 0 } });
                    case nameof(IApiApi.AddCoinForVideo):
                        VideoWrites++;
                        return Task.FromResult(new BiliApiResponse { Code = Error == "video" ? int.MinValue : 0 });
                    default: throw new InvalidOperationException(method);
                }
            });
            var coins = new CoinDomainService(account, api);
            var video = EnhancementTest.Api<IVideoDomainService>((method, _) => method switch
            {
                nameof(IVideoDomainService.GetVideoCountOfUp) => Task.FromResult(10),
                nameof(IVideoDomainService.GetRandomVideoOfUp) => Task.FromResult(Video(VideoWrites + 1)),
                nameof(IVideoDomainService.GetVideoDetail) => Detail(VideoWrites + 1),
                _ => throw new InvalidOperationException(method),
            });
            var articles = new ArticleDomainService(api, NullLogger<ArticleDomainService>.Instance, settings, coins, account);
            var videos = new DonateCoinDomainService(NullLogger<DonateCoinDomainService>.Instance, settings, account, coins, video, api);
            return CoinDonationBudget.ExecuteAsync(cookie, articles, videos, NullLogger.Instance, CancellationToken.None);
        }
    }
}
