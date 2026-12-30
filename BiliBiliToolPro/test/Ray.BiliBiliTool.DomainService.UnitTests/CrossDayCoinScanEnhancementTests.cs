using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Coin;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.UpInfo;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Video;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.DomainService.Enhancements;

namespace Ray.BiliBiliTool.DomainService.UnitTests;

public class CrossDayCoinScanEnhancementTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bili-crossday-tests", Guid.NewGuid().ToString("N"));
    private readonly EnhancementClock _clock = new();
    private readonly List<int> _pages = [];
    private readonly List<long> _checks = [];
    private readonly EnhancementLogger<PersistentCoinCandidateService> _logger = new();
    private string StateFile => Path.Combine(_directory, "coin-selection.json");
    private CoinSelectionStateStore Store => new(StateFile, _clock);

    [Fact]
    public async Task UnchangedConfirmedHistoryOnlyProbesTheNewestPageOnTheNextDay()
    {
        await SeedAsync(126);
        _clock.Now = _clock.Now.AddDays(1);
        Assert.Null(await Service(Videos(126)).FindAsync(EnhancementTest.Cookie(), CancellationToken.None));
        Assert.Equal(new[] { 1 }, _pages);
        Assert.Empty(_checks);
        var saved = await Store.GetAsync("123", 10, CancellationToken.None);
        Assert.True(saved.Exhausted);
        Assert.Equal(Store.Today, saved.Day);
        Assert.Equal(1, saved.ScanThroughPage);
        Assert.Contains(_logger.Messages, message => message.Contains("跨天增量扫描"));
        Assert.Contains(_logger.Messages, message => message.Contains("历史跳过 30"));
    }

    [Fact]
    public async Task AddedVideosLimitTheNewScanToTheChangedPageRange()
    {
        await SeedAsync(126);
        _clock.Now = _clock.Now.AddDays(1);
        Assert.Null(await Service(Videos(187)).FindAsync(EnhancementTest.Cookie(), CancellationToken.None));
        Assert.Equal(new[] { 1, 2, 3 }, _pages);
        Assert.Equal(61, _checks.Count);
        Assert.All(_checks, aid => Assert.True(aid > 126));
        Assert.True((await Store.GetAsync("123", 10, CancellationToken.None)).Exhausted);
    }

    [Fact]
    public async Task AReplacementVideoIsFoundEvenWhenTheTotalCountIsUnchanged()
    {
        await SeedAsync(126);
        _clock.Now = _clock.Now.AddDays(1);
        var videos = new[] { Video(999) }.Concat(Videos(125)).ToList();
        var selected = await Service(videos, eligibleAid: 999).FindAsync(EnhancementTest.Cookie(), CancellationToken.None);
        Assert.Equal(999, selected!.Aid);
        Assert.Equal(new[] { 1 }, _pages);
        Assert.Equal(new long[] { 999 }, _checks);
        Assert.True((await Store.GetAsync("123", 10, CancellationToken.None)).HasUnconfirmedCandidates);
    }

    [Fact]
    public async Task DecreasedCountsForceAFullCurrentRangeCheckRatherThanTrustingOldPagePositions()
    {
        await SeedAsync(126);
        _clock.Now = _clock.Now.AddDays(1);
        Assert.Null(await Service(Videos(60)).FindAsync(EnhancementTest.Cookie(), CancellationToken.None));
        Assert.Equal(new[] { 1, 2 }, _pages);
        Assert.Equal(60, _checks.Count);
        Assert.Contains(_logger.Messages, message => message.Contains("完整范围扫描"));
    }

    [Fact]
    public async Task PreviouslyOfferedButUnconfirmedVideosAreNotPermanentlyBlacklisted()
    {
        await SeedAsync(90, hasUnconfirmed: true, terminal: Enumerable.Range(2, 89).Select(number => (long)number).ToArray());
        _clock.Now = _clock.Now.AddDays(1);
        var selected = await Service(Videos(90), eligibleAid: 1).FindAsync(EnhancementTest.Cookie(), CancellationToken.None);
        Assert.Equal(1, selected!.Aid);
        Assert.Equal(new[] { 1, 2, 3 }, _pages);
        Assert.Equal(new long[] { 1 }, _checks);
    }

    [Fact]
    public async Task LegacySnapshotsWithoutCountsUseTheFullRangeAndKeepTheFourPageBudget()
    {
        await Store.SetAsync("123", 10, new(Store.Today) { Page = 5, Exhausted = true }, CancellationToken.None);
        _clock.Now = _clock.Now.AddDays(1);
        var service = Service(Videos(126));
        Assert.Null(await service.FindAsync(EnhancementTest.Cookie(), CancellationToken.None));
        Assert.Equal(new[] { 1, 2, 3, 4 }, _pages);
        Assert.False((await Store.GetAsync("123", 10, CancellationToken.None)).Exhausted);
        Assert.Null(await service.FindAsync(EnhancementTest.Cookie(), CancellationToken.None));
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, _pages);
        Assert.True((await Store.GetAsync("123", 10, CancellationToken.None)).Exhausted);
    }

    [Theory]
    [InlineData("business")]
    [InlineData("network")]
    [InlineData("empty")]
    [InlineData("count-missing")]
    [InlineData("duplicate")]
    public async Task FailedDailyProbePreservesThePreviouslyConfirmedSnapshot(string failure)
    {
        await SeedAsync(126);
        var before = await File.ReadAllTextAsync(StateFile);
        _clock.Now = _clock.Now.AddDays(1);
        Assert.Null(await Service(Videos(126), pageFailure: failure).FindAsync(EnhancementTest.Cookie(), CancellationToken.None));
        Assert.Equal(before, await File.ReadAllTextAsync(StateFile));
        Assert.Equal(new[] { 1 }, _pages);
    }

    [Theory]
    [InlineData("donated")]
    [InlineData("detail")]
    public async Task UnknownCandidateStatusDoesNotAdvanceItsOffsetOrMarkItTerminal(string failure)
    {
        var selected = await Service([Video(1)], eligibleAid: 1, candidateFailure: failure)
            .FindAsync(EnhancementTest.Cookie(), CancellationToken.None);
        Assert.Null(selected);
        var cursor = await Store.GetAsync("123", 10, CancellationToken.None);
        Assert.Equal(0, cursor.Offset);
        Assert.Empty(cursor.TerminalAids);
        Assert.Empty(cursor.VisitedAids);
        Assert.False(cursor.Exhausted);
    }

    [Fact]
    public async Task UpdatingAnotherAccountDoesNotErasePreviousDayHistory()
    {
        await SeedAsync(126);
        _clock.Now = _clock.Now.AddDays(1);
        await Store.SetAsync("456", 20, new(Store.Today) { VideoCount = 0, Exhausted = true }, CancellationToken.None);
        var retained = await Store.GetAsync("123", 10, CancellationToken.None);
        Assert.Equal(126, retained.VideoCount);
        Assert.Equal(126, retained.TerminalAids.Length);
        Assert.NotEqual(Store.Today, retained.Day);
    }

    [Fact]
    public async Task CancellationLeavesTheConfirmedSnapshotUntouched()
    {
        await SeedAsync(126);
        var before = await File.ReadAllTextAsync(StateFile);
        _clock.Now = _clock.Now.AddDays(1);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Service(Videos(126)).FindAsync(EnhancementTest.Cookie(), cancellation.Token));
        Assert.Empty(_pages);
        Assert.Equal(before, await File.ReadAllTextAsync(StateFile));
    }

    [Fact]
    public async Task MidScanCountChangesRestartAtPageOneInsteadOfSkippingShiftedVideos()
    {
        await Store.SetAsync("123", 10, new(Store.Today, Page: 2)
        {
            VideoCount = 90, ScanThroughPage = 3, TerminalAids = Enumerable.Range(1, 90).Select(number => (long)number).ToArray(),
        }, CancellationToken.None);
        var selected = await Service(Videos(91), eligibleAid: 91).FindAsync(EnhancementTest.Cookie(), CancellationToken.None);
        Assert.Equal(91, selected!.Aid);
        Assert.Equal(new[] { 2, 1 }, _pages);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("duplicate")]
    [InlineData("count-missing")]
    public async Task MalformedPageCannotResetCursorWhenTotalChanges(string failure)
    {
        await Store.SetAsync("123", 10, new(Store.Today, Page: 2, Offset: 3)
        {
            VideoCount = 90, ScanThroughPage = 3,
        }, CancellationToken.None);
        var before = await File.ReadAllTextAsync(StateFile);
        Assert.Null(await Service(Videos(91), pageFailure: failure).FindAsync(EnhancementTest.Cookie(), CancellationToken.None));
        Assert.Equal(new[] { 2 }, _pages);
        Assert.Equal(before, await File.ReadAllTextAsync(StateFile));
    }

    [Fact]
    public async Task OldestFirstResumesInsidePartialTailAndContinuesToPreviousPage()
    {
        var first = await Service(Videos(62), 1, oldest: true).FindAsync(EnhancementTest.Cookie(), CancellationToken.None);
        Assert.Equal(1, first!.Aid);
        Assert.Equal(new[] { 1, 3 }, _pages);
        var next = await Service(Videos(62), 3, oldest: true).FindAsync(EnhancementTest.Cookie(), CancellationToken.None);
        Assert.Equal(3, next!.Aid);
        Assert.Equal(new[] { 1, 3, 3, 2 }, _pages);
        Assert.Equal(new long[] { 1, 2, 3 }, _checks);
    }

    [Fact]
    public async Task ChangingOrderDoesNotReuseOffsetsOrTheSameDayExhaustedFlag()
    {
        await Store.SetAsync("123", 10, new(Store.Today, Page: 2, Offset: 2)
        {
            Exhausted = true, ScanThroughPage = 2, VideoCount = 32, HasUnconfirmedCandidates = true,
            VisitedAids = [1], TerminalAids = [2],
        }, CancellationToken.None);
        var selected = await Service(Videos(32), 1, oldest: true).FindAsync(EnhancementTest.Cookie(), CancellationToken.None);
        Assert.Equal(1, selected!.Aid);
        var newest = await Service(Videos(32), 32).FindAsync(EnhancementTest.Cookie(), CancellationToken.None);
        Assert.Equal(32, newest!.Aid);
    }

    [Fact]
    public async Task OldestFirstRestrictsConfirmedCrossDayHistoryToNewPages()
    {
        await Store.SetAsync("123", 10, new(Store.Today.AddDays(-1))
        {
            OldestFirst = true, Exhausted = true, ScanThroughPage = 4, VideoCount = 120,
            TerminalAids = Enumerable.Range(1, 120).Select(number => (long)number).ToArray(),
        }, CancellationToken.None);
        var selected = await Service(Videos(155), 121, oldest: true).FindAsync(EnhancementTest.Cookie(), CancellationToken.None);
        Assert.Equal(121, selected!.Aid);
        Assert.Equal(new[] { 1, 2 }, _pages);
        Assert.Equal(121, Assert.Single(_checks));
    }

    private async Task SeedAsync(int total, bool hasUnconfirmed = false, long[]? terminal = null) =>
        await Store.SetAsync("123", 10, new(Store.Today, Page: (total + 29) / 30)
        {
            VideoCount = total, ScanThroughPage = (total + 29) / 30, Exhausted = true,
            HasUnconfirmedCandidates = hasUnconfirmed,
            TerminalAids = terminal ?? Enumerable.Range(1, total).Select(number => (long)number).ToArray(),
        }, CancellationToken.None);

    [Fact]
    public async Task ConcurrentScannersCannotReturnTheSameUnconfirmedCandidate()
    {
        async Task<BiliApiResponse<SearchUpVideosResponse>> PageAsync()
        {
            await Task.Yield();
            return new() { Code = 0, Data = new() { Page = new() { Count = 2, Pn = 1, Ps = 30 },
                List = new() { Vlist = [Video(2), Video(1)] } } };
        }
        var api = EnhancementTest.Api<IApiApi>((method, arguments) => method switch
        {
            nameof(IApiApi.SearchVideosByUpId) => PageAsync(),
            nameof(IApiApi.GetDonatedCoinsForVideo) => Task.FromResult(new BiliApiResponse<DonatedCoinsForVideo>
                { Code = 0, Data = new() { Multiply = 0 } }),
            nameof(IApiApi.GetVideoDetail) => Task.FromResult(new BiliApiResponse<VideoDetail>
                { Code = 0, Data = new() { Aid = long.Parse(((GetVideoDetailRequest)arguments[0]!).aid!),
                    Copyright = 1, Bvid = "BVsynthetic", Title = "synthetic" } }),
            _ => throw new InvalidOperationException(method),
        });
        PersistentCoinCandidateService Scanner() => new(api,
            EnhancementTest.Options(new DailyTaskOptions { EnablePersistentCoinSelection = true, SupportUpIds = "10" }), Store, _logger);
        var results = await Task.WhenAll(Scanner().FindAsync(EnhancementTest.Cookie(), CancellationToken.None),
            Scanner().FindAsync(EnhancementTest.Cookie(), CancellationToken.None));
        Assert.Equal(2, results.Select(result => result!.Aid).Distinct().Count());
    }

    private PersistentCoinCandidateService Service(List<UpVideoInfo> videos, long? eligibleAid = null,
        string? pageFailure = null, string? candidateFailure = null, bool oldest = false)
    {
        var api = EnhancementTest.Api<IApiApi>((method, arguments) =>
        {
            if (method == nameof(IApiApi.SearchVideosByUpId))
            {
                int page = ((SearchVideosByUpIdDto)arguments[0]!).pn;
                _pages.Add(page);
                if (pageFailure == "network") return Task.FromException<BiliApiResponse<SearchUpVideosResponse>>(new HttpRequestException());
                if (pageFailure == "count-missing")
                    return Task.FromResult(new BiliApiResponse<SearchUpVideosResponse>
                    {
                        Code = 0, Data = new() { Page = new() { Pn = page, Ps = 30 }, List = new() },
                    });
                var items = videos.Skip((page - 1) * 30).Take(30).ToList();
                if (pageFailure == "duplicate") items[^1] = items[0];
                return Task.FromResult(new BiliApiResponse<SearchUpVideosResponse>
                {
                    Code = pageFailure == "business" ? -412 : 0,
                    Data = new() { Page = new() { Pn = page, Ps = 30, Count = videos.Count },
                        List = new() { Vlist = pageFailure == "empty" ? [] : items } },
                });
            }
            if (method == nameof(IApiApi.GetDonatedCoinsForVideo))
            {
                long aid = ((GetAlreadyDonatedCoinsRequest)arguments[0]!).Aid;
                _checks.Add(aid);
                return Task.FromResult(new BiliApiResponse<DonatedCoinsForVideo>
                    { Code = candidateFailure == "donated" ? -101 : 0, Data = new() { Multiply = aid == eligibleAid ? 0 : 2 } });
            }
            if (method == nameof(IApiApi.GetVideoDetail))
            {
                long aid = long.Parse(((GetVideoDetailRequest)arguments[0]!).aid!);
                return Task.FromResult(new BiliApiResponse<VideoDetail>
                    { Code = candidateFailure == "detail" ? -101 : 0,
                        Data = new() { Aid = aid, Copyright = 1, Bvid = "BVsynthetic" + aid, Title = "synthetic" } });
            }
            throw new InvalidOperationException(method);
        });
        return new(api, EnhancementTest.Options(new DailyTaskOptions { EnablePersistentCoinSelection = true, ScanOldestFirst = oldest, SupportUpIds = "10" }), Store, _logger);
    }

    private static List<UpVideoInfo> Videos(int count) => Enumerable.Range(1, count).Reverse().Select(number => Video(number)).ToList();
    private static UpVideoInfo Video(long aid) => new() { Aid = aid, Bvid = "BVsynthetic" + aid, Title = "synthetic", Length = "01:00" };

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
