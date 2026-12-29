using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Agent.Enhancements;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.DomainService.Interfaces;

namespace Ray.BiliBiliTool.DomainService.Enhancements;

public interface IFavoriteCollectionService : IDomainService
{
    Task<bool> AddAsync(long aid, BiliCookie cookie, CancellationToken cancellationToken);
}

public sealed class FavoriteCollectionService(
    IFavoriteCollectionApi api,
    IOptionsMonitor<DailyTaskOptions> options,
    ILogger<FavoriteCollectionService> logger
) : IFavoriteCollectionService
{
    private static readonly SemaphoreSlim FolderGate = new(1, 1);

    public async Task<bool> AddAsync(long aid, BiliCookie cookie, CancellationToken cancellationToken)
    {
        var settings = options.CurrentValue;
        if (!settings.IsUpFriendlyMode || !settings.SelectFavorite) return false;
        var title = settings.FavoriteFolderName?.Trim();
        if (aid <= 0 || string.IsNullOrWhiteSpace(title) || title.Length > 80 || title.Any(char.IsControl))
        {
            logger.LogWarning("专用收藏夹名称或视频编号无效，未执行收藏");
            return false;
        }
        try
        {
            await FolderGate.WaitAsync(cancellationToken);
            long folderId;
            try
            {
                var folders = await FindAsync(aid, title, cookie, cancellationToken);
                if (folders is null || folders.Count > 1) return false;
                if (folders.Count == 0)
                {
                    var created = await api.CreateAsync(new(title, cookie.BiliJct), cookie.ToString(), cancellationToken);
                    if (created.Code != 0) return false;
                    folders = await FindAsync(aid, title, cookie, cancellationToken);
                }
                if (folders is not { Count: 1 } || folders[0].Id <= 0) return false;
                folderId = folders[0].Id;
            }
            finally { FolderGate.Release(); }
            var result = await api.AddAsync(new(aid, folderId, cookie.BiliJct), cookie.ToString(), cancellationToken);
            if (result.Code != 0)
            {
                logger.LogWarning("加入专用收藏夹未成功（业务码 {code}）", result.Code);
                return false;
            }
            logger.LogInformation("视频已加入专用收藏夹，不改动原有收藏");
            return true;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            logger.LogWarning("专用收藏夹请求失败，未确认收藏完成");
            return false;
        }
    }

    private async Task<List<FavoriteFolderDto>?> FindAsync(long aid, string title, BiliCookie cookie, CancellationToken cancellationToken)
    {
        var response = await api.ListAsync(new(aid, cookie.UserId), cookie.ToString(), cancellationToken);
        if (response.Code != 0 || response.Data is null
            || (response.Data.List is null && response.Data.Count != 0)
            || response.Data.Count < 0 || response.Data.Count > (response.Data.List?.Count ?? 0))
        {
            logger.LogWarning("未能读取收藏夹，未创建或修改收藏夹");
            return null;
        }
        var matches = (response.Data.List ?? []).Where(folder => folder.Title == title).ToList();
        if (matches.Count > 1) logger.LogWarning("存在同名专用收藏夹，已跳过以避免误操作");
        return matches;
    }
}
