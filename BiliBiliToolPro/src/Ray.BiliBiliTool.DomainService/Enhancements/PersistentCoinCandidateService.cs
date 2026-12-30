using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Coin;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.UpInfo;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Video;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain.Tasks;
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
        using var scan = await state.EnterScanAsync(cancellationToken);
        var today = state.Today;
        var budget = 4;
        foreach (var upId in settings.SupportUpIdList.Where(identifier => identifier > 0 && identifier.ToString() != cookie.UserId).Distinct())
        {
            var cursor = await state.GetAsync(cookie.UserId, upId, cancellationToken);
            if (cursor.OldestFirst != settings.ScanOldestFirst || cursor.ScanThroughPage is null)
                cursor = new(today) { OldestFirst = settings.ScanOldestFirst, TerminalAids = cursor.TerminalAids };
            if (cursor.Day == today && cursor.Exhausted) continue;
            while (budget > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int page = cursor.Day == today && cursor.VideoCount.HasValue ? cursor.Page : 1;
                budget--;
                var response = await QueryAsync(() => api.SearchVideosByUpId(new SearchVideosByUpIdDto
                {
                    mid = upId, ps = 30, pn = page,
                }, cookie.ToString()), cancellationToken);
                var items = response?.Data?.List?.Vlist;
                var pagination = response?.Data?.Page;
                if (response?.Code != 0 || pagination is null || items is null || pagination.Count < 0
                    || pagination.Pn != 0 && pagination.Pn != page || pagination.Ps != 0 && pagination.Ps != 30)
                {
                    logger.LogWarning("【配置UP】{up} 第{page}页查询失败（业务码 {code}），保留断点", upId, page, response?.Code);
                    return null;
                }
                int total = pagination.Count;
                int expected = (int)Math.Clamp(total - (page - 1L) * 30, 0, 30);
                bool replacingSnapshot = cursor.VideoCount.HasValue && (cursor.Day != today || cursor.VideoCount != total);
                if (items.Count != expected
                    || items.Any(video => video is null || video.Aid <= 0 || string.IsNullOrWhiteSpace(video.Bvid))
                    || (replacingSnapshot && items.Select(video => video.Aid).Distinct().Count() != items.Count))
                {
                    logger.LogWarning("【配置UP】{up} 第{page}页列表与总数不一致，保留断点且不认定扫描完成", upId, page);
                    return null;
                }
                if (cursor.VideoCount != total && page != 1)
                {
                    cursor = NewScan(cursor, total, incremental: false, today);
                    await state.SetAsync(cookie.UserId, upId, cursor, cancellationToken);
                    logger.LogInformation("【配置UP】{up} 投稿总数变化，重新按当前方向校验扫描范围", upId);
                    continue;
                }
                if (cursor.Day != today || !cursor.VideoCount.HasValue)
                {
                    bool incremental = cursor.Day < today && cursor.Exhausted && !cursor.HasUnconfirmedCandidates
                        && cursor.VideoCount.HasValue && total >= cursor.VideoCount.Value;
                    cursor = NewScan(cursor, total, incremental, today);
                    logger.LogInformation("【配置UP】{up}：{mode}，本轮检查第1至{last}页，总投稿 {total}",
                        upId, incremental ? "跨天增量扫描" : "完整范围扫描", cursor.ScanThroughPage, total);
                    await state.SetAsync(cookie.UserId, upId, cursor, cancellationToken);
                }
                else if (cursor.VideoCount != total)
                {
                    cursor = NewScan(cursor, total, incremental: false, today);
                    await state.SetAsync(cookie.UserId, upId, cursor, cancellationToken);
                }
                if (cursor.Page != page) continue;
                if (total == 0)
                {
                    await state.SetAsync(cookie.UserId, upId, cursor with { Exhausted = true }, cancellationToken);
                    LogPage(upId, page, 0, 0, 0, "已确认暂无投稿");
                    break;
                }
                int checks = 0;
                int historical = 0;
                if (cursor.Offset > items.Count)
                {
                    logger.LogWarning("【配置UP】{up} 第{page}页断点超出列表，未推进扫描", upId, page);
                    return null;
                }
                for (int offset = cursor.Offset; offset < items.Count; offset++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var video = items[cursor.OldestFirst ? items.Count - 1 - offset : offset];
                    if (cursor.TerminalAids.Contains(video.Aid) || cursor.VisitedAids.Contains(video.Aid))
                    {
                        historical++;
                        cursor = cursor with { Offset = offset + 1 };
                        await state.SetAsync(cookie.UserId, upId, cursor, cancellationToken);
                        continue;
                    }
                    checks++;
                    var donated = await QueryAsync(() => api.GetDonatedCoinsForVideo(
                        new GetAlreadyDonatedCoinsRequest(video.Aid), cookie.ToString()), cancellationToken);
                    if (donated?.Code != 0 || donated.Data is null || donated.Data.Multiply < 0)
                    {
                        LogPage(upId, page, checks, historical, items.Count - offset, "投币状态未知，未推进该候选断点");
                        return null;
                    }
                    bool eligible = false;
                    if (donated.Data.Multiply < 2)
                    {
                        var detail = await QueryAsync(() => api.GetVideoDetail(
                            new GetVideoDetailRequest { aid = video.Aid.ToString() }, cookie.ToString()), cancellationToken);
                        if (detail?.Code != 0 || detail.Data is null || detail.Data.Aid != video.Aid)
                        {
                            LogPage(upId, page, checks, historical, items.Count - offset, "视频详情未知，未推进该候选断点");
                            return null;
                        }
                        eligible = donated.Data.Multiply < (detail.Data.Copyright == 1 ? 2 : 1);
                    }
                    cursor = cursor with
                    {
                        Offset = offset + 1,
                        VisitedAids = cursor.VisitedAids.Append(video.Aid).Distinct().TakeLast(500).ToArray(),
                        TerminalAids = eligible ? cursor.TerminalAids : cursor.TerminalAids.Append(video.Aid).Distinct().TakeLast(500).ToArray(),
                        HasUnconfirmedCandidates = cursor.HasUnconfirmedCandidates || eligible,
                    };
                    await state.SetAsync(cookie.UserId, upId, cursor, cancellationToken);
                    if (eligible)
                    {
                        LogPage(upId, page, checks, historical, items.Count - cursor.Offset, "找到可投候选，后续投币仍需单独确认");
                        return video;
                    }
                }
                if (cursor.OldestFirst ? page == 1 : page >= cursor.ScanThroughPage)
                {
                    await state.SetAsync(cookie.UserId, upId, cursor with { Exhausted = true }, cancellationToken);
                    LogPage(upId, page, checks, historical, 0, "本轮范围已扫描完成");
                    break;
                }
                LogPage(upId, page, checks, historical, 0, "本页完成，保留下一页断点");
                cursor = cursor with { Page = page + (cursor.OldestFirst ? -1 : 1), Offset = 0 };
                await state.SetAsync(cookie.UserId, upId, cursor, cancellationToken);
            }
            if (budget <= 0) break;
        }
        if (budget == 0)
            logger.LogInformation("本次配置 UP 扫描达到4页预算，保留断点；继续使用原有选源回退");
        return null;
    }

    private static CoinScanCursor NewScan(CoinScanCursor previous, int total, bool incremental, DateOnly today)
    {
        int last = (int)Math.Max(1, (total + 29L) / 30);
        if (incremental)
            last = Math.Min(last, (int)Math.Max(1, (total - previous.VideoCount!.Value + 29L) / 30));
        return new(today, Page: previous.OldestFirst ? last : 1)
        {
            VideoCount = total, ScanThroughPage = last, OldestFirst = previous.OldestFirst,
            TerminalAids = previous.VideoCount > total ? [] : previous.TerminalAids,
        };
    }

    private async Task<T?> QueryAsync<T>(Func<Task<T>> query, CancellationToken cancellationToken) where T : class
    {
        try { return await query().WaitAsync(cancellationToken); }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception)
        {
            logger.LogWarning("配置 UP 查询异常，未确认扫描完成：{reason}", TaskStepAccumulator.DescribeException(exception));
            return null;
        }
    }

    private void LogPage(long upId, int page, int checks, int historical, int remaining, string result) =>
        logger.LogInformation("【配置UP】{up} 第{page}页汇总：接口检查 {checks}，历史跳过 {historical}，本页剩余 {remaining}；{result}",
            upId, page, checks, historical, remaining, result);
}
