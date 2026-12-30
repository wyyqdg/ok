using Microsoft.Extensions.Logging.Abstractions;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Coin;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Video;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain.Exceptions;
using Ray.BiliBiliTool.DomainService.Enhancements;
using Xunit;

namespace Ray.BiliBiliTool.DomainService.UnitTests;

public class CoinSelectionEnhancementTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bili-enhancement-tests", Guid.NewGuid().ToString("N"));
    private readonly EnhancementClock _clock = new();
    private string StateFile => Path.Combine(_directory, "coin-selection.json");
    private CoinSelectionStateStore Store() => new(StateFile, _clock);

    [Fact]
    public async Task Cursor_PersistsAcrossInstancesWithoutCrossingAccountOrUpBoundaries()
    {
        var original = await Store().GetAsync("123", 10, CancellationToken.None);
        await Store().SetAsync("123", 10, original with { Page = 2, Offset = 3, VisitedAids = [900] }, CancellationToken.None);
        var loaded = await Store().GetAsync("123", 10, CancellationToken.None);
        Assert.Equal(2, loaded.Page);
        Assert.Equal(3, loaded.Offset);
        Assert.Equal(new long[] { 900 }, loaded.VisitedAids);
        Assert.Equal(1, (await Store().GetAsync("456", 10, CancellationToken.None)).Page);
        Assert.Equal(1, (await Store().GetAsync("123", 20, CancellationToken.None)).Page);
        Assert.DoesNotContain("SESSDATA", await File.ReadAllTextAsync(StateFile));
    }

    [Fact]
    public async Task NewBiliDay_RetainsThePreviousSnapshotUntilNewMetadataIsConfirmed()
    {
        var original = await Store().GetAsync("123", 10, CancellationToken.None);
        await Store().SetAsync("123", 10, original with { Page = 5 }, CancellationToken.None);
        _clock.Now = _clock.Now.AddDays(1);
        Assert.Equal(5, (await Store().GetAsync("123", 10, CancellationToken.None)).Page);
        Assert.NotEqual(Store().Today, (await Store().GetAsync("123", 10, CancellationToken.None)).Day);
    }

    [Fact]
    public async Task CorruptState_IsNotSilentlyOverwritten()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(StateFile, "{invalid");
        await Assert.ThrowsAsync<BiliBusinessException>(() => Store().GetAsync("123", 10, CancellationToken.None));
        await Assert.ThrowsAsync<BiliBusinessException>(() => Store().SetAsync("123", 10, new(DateOnly.FromDateTime(_clock.Now.Date)), CancellationToken.None));
        Assert.Equal("{invalid", await File.ReadAllTextAsync(StateFile));
    }

    [Fact]
    public async Task CancelledWrite_LeavesThePreviousCursorIntact()
    {
        var cursor = await Store().GetAsync("123", 10, CancellationToken.None);
        await Store().SetAsync("123", 10, cursor with { Page = 2 }, CancellationToken.None);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Store().SetAsync("123", 10, cursor with { Page = 9 }, cancellation.Token));
        Assert.Equal(2, (await Store().GetAsync("123", 10, CancellationToken.None)).Page);
    }

    [Fact]
    public async Task CandidateScan_ResumesAtNextVideoAfterRestartAndAvoidsDuplicateCandidates()
    {
        var api = Api([Video(100), Video(100), Video(200)]);
        Assert.Equal(100, (await Service(api).FindAsync(EnhancementTest.Cookie(), CancellationToken.None))!.Aid);
        Assert.Equal(200, (await Service(api).FindAsync(EnhancementTest.Cookie(), CancellationToken.None))!.Aid);
        Assert.Equal(3, (await Store().GetAsync("123", 10, CancellationToken.None)).Offset);
    }

    [Theory]
    [InlineData("page")]
    [InlineData("donated")]
    [InlineData("detail")]
    public async Task TransientQueryFailure_DoesNotAdvanceOrCreateAnExhaustedCursor(string failure)
    {
        Assert.Null(await Service(Api([Video(100)], failure)).FindAsync(EnhancementTest.Cookie(), CancellationToken.None));
        var cursor = await Store().GetAsync("123", 10, CancellationToken.None);
        Assert.Equal(1, cursor.Page);
        Assert.Equal(0, cursor.Offset);
        Assert.Empty(cursor.VisitedAids);
    }

    [Fact]
    public async Task MoreThanFourConfiguredUps_ResumesPastConfirmedEmptySources()
    {
        var queries = new List<long>();
        var api = EnhancementTest.Api<IApiApi>((method, arguments) =>
        {
            if (method == nameof(IApiApi.SearchVideosByUpId))
            {
                var upId = ((SearchVideosByUpIdDto)arguments[0]!).mid;
                queries.Add(upId);
                return Task.FromResult(new BiliApiResponse<SearchUpVideosResponse>
                {
                    Code = 0, Data = new() { Page = new() { Count = upId == 50 ? 1 : 0, Pn = 1, Ps = 30 },
                        List = new() { Vlist = upId == 50 ? [Video(100)] : [] } },
                });
            }
            if (method == nameof(IApiApi.GetDonatedCoinsForVideo))
                return Task.FromResult(new BiliApiResponse<DonatedCoinsForVideo> { Code = 0, Data = new() { Multiply = 0 } });
            if (method == nameof(IApiApi.GetVideoDetail))
                return Task.FromResult(new BiliApiResponse<VideoDetail> { Code = 0, Data = new() { Aid = 100, Bvid = "BVsynthetic", Title = "synthetic", Copyright = 1 } });
            throw new NotSupportedException(method);
        });
        var service = new PersistentCoinCandidateService(api, EnhancementTest.Options(new DailyTaskOptions
            { EnablePersistentCoinSelection = true, SupportUpIds = "10,20,30,40,50" }), Store(), NullLogger<PersistentCoinCandidateService>.Instance);
        Assert.Null(await service.FindAsync(EnhancementTest.Cookie(), CancellationToken.None));
        Assert.Equal(new long[] { 10, 20, 30, 40 }, queries);
        Assert.Equal(100, (await service.FindAsync(EnhancementTest.Cookie(), CancellationToken.None))!.Aid);
        Assert.Equal(new long[] { 10, 20, 30, 40, 50 }, queries);
        _clock.Now = _clock.Now.AddDays(1);
        Assert.NotEqual(Store().Today, (await Store().GetAsync("123", 10, CancellationToken.None)).Day);
    }

    [Fact]
    public async Task EmptyPageWithPositiveTotal_CannotPermanentlyExhaustTheSource()
    {
        Assert.Null(await Service(Api([], count: 5)).FindAsync(EnhancementTest.Cookie(), CancellationToken.None));
        Assert.False((await Store().GetAsync("123", 10, CancellationToken.None)).Exhausted);
    }

    [Fact]
    public async Task DisabledScan_DoesNotReadOrWriteTheStateOrMakeRequests()
    {
        int calls = 0;
        var api = EnhancementTest.Api<IApiApi>((_, _) => { calls++; throw new InvalidOperationException(); });
        var service = new PersistentCoinCandidateService(api, EnhancementTest.Options(new DailyTaskOptions()), Store(), NullLogger<PersistentCoinCandidateService>.Instance);
        Assert.Null(await service.FindAsync(EnhancementTest.Cookie(), CancellationToken.None));
        Assert.False(File.Exists(StateFile));
        Assert.Equal(0, calls);
    }

    private PersistentCoinCandidateService Service(IApiApi api) => new(api,
        EnhancementTest.Options(new DailyTaskOptions { EnablePersistentCoinSelection = true, SupportUpIds = "10" }), Store(),
        NullLogger<PersistentCoinCandidateService>.Instance);

    private static IApiApi Api(List<UpVideoInfo> videos, string? failure = null, int? count = null) => EnhancementTest.Api<IApiApi>((method, arguments) =>
    {
        if (method == nameof(IApiApi.SearchVideosByUpId))
            return Task.FromResult(new BiliApiResponse<SearchUpVideosResponse>
            {
                Code = failure == "page" ? -412 : 0,
                Data = new() { Page = new() { Count = count ?? videos.Count, Pn = 1, Ps = 30 }, List = new() { Vlist = videos } },
            });
        if (method == nameof(IApiApi.GetDonatedCoinsForVideo))
            return Task.FromResult(new BiliApiResponse<DonatedCoinsForVideo> { Code = failure == "donated" ? -101 : 0, Data = new() { Multiply = 0 } });
        if (method == nameof(IApiApi.GetVideoDetail))
        {
            var request = (GetVideoDetailRequest)arguments[0]!;
            return Task.FromResult(new BiliApiResponse<VideoDetail> { Code = failure == "detail" ? -412 : 0,
                Data = new() { Aid = long.Parse(request.aid!), Copyright = 1, Bvid = "BVsynthetic", Title = "synthetic" } });
        }
        throw new NotSupportedException(method);
    });

    private static UpVideoInfo Video(long aid) => new() { Aid = aid, Bvid = "BVsynthetic" + aid, Title = "synthetic", Length = "01:00" };

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
