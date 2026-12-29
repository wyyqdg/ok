using Microsoft.Extensions.Logging.Abstractions;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.Enhancements;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.DomainService.Enhancements;
using Xunit;

namespace Ray.BiliBiliTool.DomainService.UnitTests;

public class FavoriteEnhancementTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task BothExplicitSwitches_AreRequiredBeforeAnyRequest(bool playback, bool favorite)
    {
        int requests = 0;
        var api = EnhancementTest.Api<IFavoriteCollectionApi>((_, _) => { requests++; throw new InvalidOperationException(); });
        var service = Create(api, new() { IsUpFriendlyMode = playback, SelectFavorite = favorite });
        Assert.False(await service.AddAsync(123, EnhancementTest.Cookie(), CancellationToken.None));
        Assert.Equal(0, requests);
    }

    [Fact]
    public async Task ExistingFolder_AddsWithoutCreatingOrRemovingAnything()
    {
        AddFavoriteVideoRequest? request = null;
        var api = EnhancementTest.Api<IFavoriteCollectionApi>((method, arguments) => method switch
        {
            nameof(IFavoriteCollectionApi.ListAsync) => Task.FromResult(List(new FavoriteFolderDto { Id = 999, Title = "BiliBiliToolPro-UP支持" })),
            nameof(IFavoriteCollectionApi.AddAsync) => Save((AddFavoriteVideoRequest)arguments[0]!),
            _ => throw new InvalidOperationException("Should not create another folder"),
        });
        Assert.True(await Create(api).AddAsync(123, EnhancementTest.Cookie(), CancellationToken.None));
        Assert.Equal("999", request!.add_media_ids);
        Assert.Equal("", request.del_media_ids);
        Assert.Equal(123, request.rid);
        Task<BiliApiResponse> Save(AddFavoriteVideoRequest value)
        {
            request = value;
            return Task.FromResult(new BiliApiResponse { Code = 0 });
        }
    }

    [Theory]
    [InlineData("duplicates")]
    [InlineData("missing-data")]
    [InlineData("business-error")]
    [InlineData("missing-list")]
    [InlineData("incomplete-list")]
    public async Task AmbiguousOrFailedListing_NeverCreatesOrChangesAFolder(string scenario)
    {
        int mutations = 0;
        var response = List(new FavoriteFolderDto { Id = 1, Title = "BiliBiliToolPro-UP支持" }, new FavoriteFolderDto { Id = 2, Title = "BiliBiliToolPro-UP支持" });
        if (scenario == "missing-data") response.Data = null;
        if (scenario == "business-error") response.Code = -101;
        if (scenario == "missing-list") response.Data = new();
        if (scenario == "incomplete-list") response.Data = new() { Count = 1, List = [] };
        var api = EnhancementTest.Api<IFavoriteCollectionApi>((method, _) =>
        {
            if (method == nameof(IFavoriteCollectionApi.ListAsync)) return Task.FromResult(response);
            mutations++;
            return Task.FromResult(new BiliApiResponse { Code = 0 });
        });
        Assert.False(await Create(api).AddAsync(123, EnhancementTest.Cookie(), CancellationToken.None));
        Assert.Equal(0, mutations);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AbsentFolder_IsCreatedOnceAndRequeriedBeforeAdding(bool nullListForConfirmedEmpty)
    {
        int listings = 0;
        int creations = 0;
        var api = EnhancementTest.Api<IFavoriteCollectionApi>((method, _) =>
        {
            if (method == nameof(IFavoriteCollectionApi.ListAsync))
                return Task.FromResult(++listings == 1
                    ? (nullListForConfirmedEmpty ? new BiliApiResponse<FavoriteFolderListResponse> { Code = 0, Data = new() { Count = 0, List = null } } : List())
                    : List(new FavoriteFolderDto { Id = 999, Title = "BiliBiliToolPro-UP支持" }));
            if (method == nameof(IFavoriteCollectionApi.CreateAsync)) creations++;
            return Task.FromResult(new BiliApiResponse { Code = 0 });
        });
        Assert.True(await Create(api).AddAsync(123, EnhancementTest.Cookie(), CancellationToken.None));
        Assert.Equal(1, creations);
        Assert.Equal(2, listings);
    }

    private static FavoriteCollectionService Create(IFavoriteCollectionApi api, DailyTaskOptions? options = null) => new(api,
        EnhancementTest.Options(options ?? new() { IsUpFriendlyMode = true, SelectFavorite = true }),
        NullLogger<FavoriteCollectionService>.Instance);

    private static BiliApiResponse<FavoriteFolderListResponse> List(params FavoriteFolderDto[] folders) =>
        new() { Code = 0, Data = new() { List = [.. folders] } };
}
