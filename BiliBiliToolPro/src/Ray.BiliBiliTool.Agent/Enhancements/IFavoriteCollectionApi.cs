using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Refit;

namespace Ray.BiliBiliTool.Agent.Enhancements;

[Headers("Referer: https://www.bilibili.com/", "Origin: https://www.bilibili.com")]
public interface IFavoriteCollectionApi
{
    [Get("/x/v3/fav/folder/created/list-all")]
    Task<BiliApiResponse<FavoriteFolderListResponse>> ListAsync(
        [Query] GetFavoriteFoldersRequest request,
        [Header("Cookie")] string cookie,
        CancellationToken cancellationToken = default
    );

    [Post("/x/v3/fav/folder/add")]
    Task<BiliApiResponse> CreateAsync(
        [Body(BodySerializationMethod.UrlEncoded)] CreateFavoriteFolderRequest request,
        [Header("Cookie")] string cookie,
        CancellationToken cancellationToken = default
    );

    [Post("/x/v3/fav/resource/deal")]
    Task<BiliApiResponse> AddAsync(
        [Body(BodySerializationMethod.UrlEncoded)] AddFavoriteVideoRequest request,
        [Header("Cookie")] string cookie,
        CancellationToken cancellationToken = default
    );
}

public sealed class AddFavoriteVideoRequest(long aid, long folderId, string csrf)
{
    public long rid { get; } = aid;
    public int type { get; } = 2;
    public string add_media_ids { get; } = folderId.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public string del_media_ids { get; } = "";
    public string csrf { get; } = csrf;
}
