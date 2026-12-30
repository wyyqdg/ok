using Microsoft.Extensions.Logging;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Coin;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Relation;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Video;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain.Exceptions;
using Ray.BiliBiliTool.DomainService.Interfaces;

namespace Ray.BiliBiliTool.DomainService.Enhancements;

internal sealed class CoinVideoSelector(BiliCookie cookie, DailyTaskOptions options, IApiApi api,
    IVideoDomainService videos, IPersistentCoinCandidateService? persistent, ILogger logger)
{
    private readonly Dictionary<long, int> _counts = [];
    private readonly HashSet<long> _seen = [];
    private long[]? _special;
    private long[]? _following;
    private bool _persistentUnavailable;

    public async Task<UpVideoInfo?> FindAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        UpVideoInfo? chosen = null;
        if (options.EnablePersistentCoinSelection)
        {
            if (persistent is null) throw new InvalidOperationException("投币扫描增强服务未注册");
            if (!_persistentUnavailable)
            {
                chosen = await persistent.FindAsync(cookie, token);
                _persistentUnavailable = chosen is null;
                if (chosen is not null && !_seen.Add(chosen.Aid)) chosen = null;
            }
        }
        else
            chosen = await FromAuthorsAsync(options.SupportUpIdList, 1, token);
        if (chosen is not null) return Selected("配置UP", chosen);
        logger.LogInformation("【选源】配置 UP 无可用候选，继续尝试特别关注");

        _special ??= await LoadAuthorsAsync(true, token);
        chosen = await FromAuthorsAsync(_special, options.ExpandCoinCandidateSearch ? 8 : 1, token);
        if (chosen is not null) return Selected("特别关注", chosen);
        logger.LogInformation("【选源】特别关注无可用候选，继续尝试普通关注");

        _following ??= await LoadAuthorsAsync(false, token);
        chosen = await FromAuthorsAsync(_following, options.ExpandCoinCandidateSearch ? 12 : 1, token);
        if (chosen is not null) return Selected("普通关注", chosen);
        logger.LogInformation("【选源】普通关注无可用候选，继续尝试排行榜");
        var rankingAttempts = options.ExpandCoinCandidateSearch ? 20 : 5;
        for (int attempt = 0; attempt < rankingAttempts; attempt++)
        {
            token.ThrowIfCancellationRequested();
            RankingInfo entry;
            try { entry = await videos.GetRandomVideoOfRanking(token); }
            catch (BiliBusinessException exception)
            {
                logger.LogWarning("【选源】排行榜不可用，停止本轮选源：{reason}", exception.Message);
                return null;
            }
            if (string.IsNullOrWhiteSpace(entry.Bvid) || !await EligibleAsync(entry.Aid, token)) continue;
            return Selected("排行榜", new UpVideoInfo
            {
                Aid = entry.Aid, Bvid = entry.Bvid, Title = entry.Title,
                Length = $"{entry.Duration / 60}:{entry.Duration % 60:00}",
            });
        }
        logger.LogInformation("【选源】排行榜未找到可投视频");
        return null;
    }

    private UpVideoInfo Selected(string source, UpVideoInfo video)
    {
        logger.LogInformation("【视频来源】{source}", source);
        return video;
    }

    private async Task<long[]> LoadAuthorsAsync(bool special, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var account = long.Parse(cookie.UserId);
        try
        {
            if (special)
            {
                var response = await api.GetFollowingsByTag(new GetSpecialFollowingsRequest(account),
                    cookie.ToString()).WaitAsync(token);
                if (response?.Code == 0 && response.Data is not null)
                    return response.Data.Select(author => author.Mid).ToArray();
                logger.LogWarning("【选源】特别关注列表查询失败（业务码 {code}）", response?.Code);
            }
            else
            {
                var response = await api.GetFollowings(new GetFollowingsRequest(account), cookie.ToString()).WaitAsync(token);
                if (response?.Code == 0 && response.Data?.List is { } list)
                    return list.Select(author => author.Mid).ToArray();
                logger.LogWarning("【选源】普通关注列表查询失败（业务码 {code}）", response?.Code);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception)
        {
            logger.LogWarning("【选源】{source}查询异常（{error}）", special ? "特别关注" : "普通关注", exception.GetType().Name);
        }
        return [];
    }

    private async Task<UpVideoInfo?> FromAuthorsAsync(IEnumerable<long> candidates, int attempts, CancellationToken token)
    {
        var authors = candidates.Where(author => author > 0 && author.ToString() != cookie.UserId).Distinct().ToArray();
        if (authors.Length == 0) return null;
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (attempt % authors.Length == 0) Random.Shared.Shuffle(authors);
            var author = authors[attempt % authors.Length];
            try
            {
                if (!_counts.TryGetValue(author, out var count))
                {
                    count = await videos.GetVideoCountOfUp(author, cookie).WaitAsync(token);
                    _counts[author] = count;
                }
                if (count <= 0) continue;
                token.ThrowIfCancellationRequested();
                var video = await videos.GetRandomVideoOfUp(author, count, cookie).WaitAsync(token);
                if (video is not null && !string.IsNullOrWhiteSpace(video.Bvid) && await EligibleAsync(video.Aid, token))
                    return video;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception exception)
            {
                logger.LogWarning("【选源】UP 候选查询失败（{error}），停止重试该来源", exception.GetType().Name);
                return null;
            }
        }
        return null;
    }

    private async Task<bool> EligibleAsync(long aid, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (aid <= 0 || !_seen.Add(aid)) return false;
        var response = await api.GetDonatedCoinsForVideo(new GetAlreadyDonatedCoinsRequest(aid),
            cookie.ToString()).WaitAsync(token);
        if (response?.Code != 0 || response.Data is null || response.Data.Multiply < 0)
            throw new BiliBusinessException($"视频投币状态未知（业务码 {response?.Code}）");
        if (response.Data.Multiply >= 2) return false;
        token.ThrowIfCancellationRequested();
        var detail = await videos.GetVideoDetail(aid.ToString(), cookie).WaitAsync(token);
        return detail.Aid == aid && response.Data.Multiply < (detail.Copyright == 1 ? 2 : 1);
    }
}
