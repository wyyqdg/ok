using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Coin;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.UpInfo;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Video;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.DomainService.Interfaces;

namespace Ray.BiliBiliTool.DomainService.Enhancements;

public interface IPersistentCoinCandidateService : IDomainService
{
    Task<UpVideoInfo?> FindAsync(BiliCookie cookie, CancellationToken cancellationToken);
}

public sealed class PersistentCoinCandidateService(
    IApiApi api,
    IOptionsMonitor<DailyTaskOptions> options,
    CoinSelectionStateStore state,
    ILogger<PersistentCoinCandidateService> logger
) : IPersistentCoinCandidateService
{
    public async Task<UpVideoInfo?> FindAsync(BiliCookie cookie, CancellationToken cancellationToken)
    {
        var settings = options.CurrentValue;
        if (!settings.EnablePersistentCoinSelection) return null;
        var budget = 4;
        foreach (var upId in settings.SupportUpIdList.Where(identifier => identifier > 0 && identifier.ToString() != cookie.UserId).Distinct())
        {
            var cursor = await state.GetAsync(cookie.UserId, upId, cancellationToken);
            if (cursor.Exhausted) continue;
            while (budget-- > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var response = await api.SearchVideosByUpId(new SearchVideosByUpIdDto
                {
                    mid = upId, ps = 30, pn = cursor.Page,
                }, cookie.ToString()).WaitAsync(cancellationToken);
                var items = response.Data?.List?.Vlist;
                if (response.Code != 0 || response.Data?.Page is null || items is null)
                {
                    logger.LogWarning("配置 UP 扫描请求失败，保留当前断点以便下次重试");
                    return null;
                }
                if (items.Count == 0)
                {
                    if (response.Data.Page.Count == 0)
                        await state.SetAsync(cookie.UserId, upId, cursor with { Exhausted = true }, cancellationToken);
                    else
                        logger.LogInformation("配置 UP 当前页没有视频但总数尚未归零，保留断点等待下次查询");
                    break;
                }
                for (int offset = cursor.Offset; offset < items.Count; offset++)
                {
                    var video = items[offset];
                    if (video.Aid <= 0 || string.IsNullOrWhiteSpace(video.Bvid)) return null;
                    if (cursor.VisitedAids.Contains(video.Aid))
                    {
                        cursor = cursor with { Offset = offset + 1 };
                        await state.SetAsync(cookie.UserId, upId, cursor, cancellationToken);
                        continue;
                    }
                    var donated = await api.GetDonatedCoinsForVideo(new GetAlreadyDonatedCoinsRequest(video.Aid), cookie.ToString()).WaitAsync(cancellationToken);
                    if (donated.Code != 0 || donated.Data is null || donated.Data.Multiply < 0)
                    {
                        logger.LogWarning("候选视频投币状态查询失败，未推进扫描断点");
                        return null;
                    }
                    bool eligible = false;
                    if (donated.Data.Multiply < 2)
                    {
                        var detail = await api.GetVideoDetail(new GetVideoDetailRequest { aid = video.Aid.ToString() }, cookie.ToString()).WaitAsync(cancellationToken);
                        if (detail.Code != 0 || detail.Data is null || detail.Data.Aid != video.Aid)
                        {
                            logger.LogWarning("候选视频详情查询失败，未推进扫描断点");
                            return null;
                        }
                        eligible = donated.Data.Multiply < (detail.Data.Copyright == 1 ? 2 : 1);
                    }
                    cursor = cursor with
                    {
                        Offset = offset + 1,
                        VisitedAids = cursor.VisitedAids.Append(video.Aid).TakeLast(500).ToArray(),
                    };
                    await state.SetAsync(cookie.UserId, upId, cursor, cancellationToken);
                    if (eligible) return video;
                }
                if (cursor.Page * 30L >= response.Data.Page.Count)
                {
                    await state.SetAsync(cookie.UserId, upId, cursor with { Exhausted = true }, cancellationToken);
                    break;
                }
                cursor = cursor with { Page = cursor.Page + 1, Offset = 0 };
                await state.SetAsync(cookie.UserId, upId, cursor, cancellationToken);
            }
            if (budget <= 0) break;
        }
        return null;
    }
}
