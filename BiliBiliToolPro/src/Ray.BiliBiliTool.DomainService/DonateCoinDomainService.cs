using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Coin;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Video;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain.Exceptions;
using Ray.BiliBiliTool.Domain.Tasks;
using Ray.BiliBiliTool.DomainService.Enhancements;
using Ray.BiliBiliTool.DomainService.Interfaces;

namespace Ray.BiliBiliTool.DomainService;

/// <summary>
/// 投币
/// </summary>
public class DonateCoinDomainService(
    ILogger<DonateCoinDomainService> logger,
    IOptionsMonitor<DailyTaskOptions> dailyTaskOptions,
    IAccountApi accountApi,
    ICoinDomainService coinDomainService,
    IVideoDomainService videoDomainService,
    IApiApi apiApi,
    IPlaybackSessionService? playbackSession = null,
    IFavoriteCollectionService? favoriteCollection = null,
    IPersistentCoinCandidateService? persistentCandidates = null
) : IDonateCoinDomainService
{
    public Task AddCoinsForVideos(BiliCookie ck) => AddCoinsForVideos(ck, CancellationToken.None);

    public Task AddCoinsForVideos(BiliCookie ck, CancellationToken cancellationToken) =>
        AddCoinsForVideos(ck, new CoinDonationBudget(), cancellationToken);

    public async Task AddCoinsForVideos(BiliCookie cookie, CoinDonationBudget budget, CancellationToken cancellationToken)
    {
        var settings = dailyTaskOptions.CurrentValue;
        var needed = await budget.RefreshAsync(settings, coinDomainService, cookie, logger, cancellationToken);
        if (needed == 0) return;
        var selector = new CoinVideoSelector(cookie, settings, apiApi, videoDomainService, persistentCandidates, logger);
        logger.LogInformation("【选视频】配置 UP → 特别关注 → 普通关注 → 排行榜");
        for (int attempt = 0; attempt < 10 && budget.Remaining > 0; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var video = await selector.FindAsync(cancellationToken);
            if (video is null) break;
            logger.LogInformation("【视频】{title}", video.Title);
            if (settings.IsUpFriendlyMode)
            {
                if (playbackSession is null) throw new InvalidOperationException("播放增强服务未注册");
                try
                {
                    await playbackSession.WatchAsync(new Dtos.VideoInfoDto
                    {
                        Aid = video.Aid.ToString(), Bvid = video.Bvid, Title = video.Title, Duration = video.Duration,
                    }, cookie, cancellationToken);
                }
                catch (BiliBusinessException error)
                {
                    logger.LogWarning("投币前播放未完成，跳过当前视频：{message}", error.Message);
                    continue;
                }
                if (settings.SelectFavorite && favoriteCollection is not null
                    && !await favoriteCollection.AddAsync(video.Aid, cookie, cancellationToken))
                    logger.LogWarning("本次专用收藏未完成，继续投币流程");
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (await DoAddCoinForVideo(video, settings.SelectLike, cookie)) budget.Confirm();
        }
        var succeeded = needed - budget.Remaining;
        if (succeeded < needed)
            throw new BiliBusinessException($"视频投币已确认 {succeeded}/{needed} 次，未达到本轮目标");
        TaskStepAccumulator.Record("投币", TaskStepStatus.Succeeded, $"视频已确认 {succeeded} 次投币");
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var response = await accountApi.GetCoinBalanceAsync(cookie.ToString()).WaitAsync(cancellationToken);
            if (response?.Code == 0 && response.Data?.Money is decimal balance)
                logger.LogInformation("【硬币余额】{balance}", balance);
            else
                logger.LogWarning("刷新硬币余额失败，保留已确认的投币结果");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { logger.LogWarning("刷新硬币余额失败，保留已确认的投币结果"); }
    }

    public Task<UpVideoInfo?> TryGetCanDonatedVideo(BiliCookie ck) =>
        new CoinVideoSelector(ck, dailyTaskOptions.CurrentValue, apiApi, videoDomainService,
            persistentCandidates, logger).FindAsync(CancellationToken.None);

    public async Task<bool> DoAddCoinForVideo(UpVideoInfo video, bool select_like, BiliCookie ck)
    {
        var request = new AddCoinRequest(video.Aid, ck.BiliJct) { Select_like = select_like ? 1 : 0 };
        var result = await apiApi.AddCoinForVideo(request, ck.ToString(), $"https://www.bilibili.com/video/{video.Bvid}/");
        if (result?.Code == 0) return true;
        if (result?.Code is 34002 or 34005)
        {
            logger.LogWarning("该视频不可投币（业务码 {code}），尝试其他候选", result.Code);
            return false;
        }
        throw new BiliBusinessException($"视频投币未确认（业务码 {result?.Code}），停止本轮，请核对余额");
    }
}
