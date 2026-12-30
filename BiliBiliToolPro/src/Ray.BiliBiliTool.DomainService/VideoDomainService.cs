using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Daily;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Relation;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Video;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain.Exceptions;
using Ray.BiliBiliTool.Domain.Tasks;
using Ray.BiliBiliTool.DomainService.Dtos;
using Ray.BiliBiliTool.DomainService.Interfaces;

namespace Ray.BiliBiliTool.DomainService;

/// <summary>
/// 视频
/// </summary>
public class VideoDomainService(
    ILogger<VideoDomainService> logger,
    IOptionsMonitor<DailyTaskOptions> dailyTaskOptions,
    IApiApi apiApi,
    Ray.BiliBiliTool.DomainService.Enhancements.IPlaybackSessionService? playbackSession = null,
    Ray.BiliBiliTool.DomainService.Enhancements.IFavoriteCollectionService? favoriteCollection = null,
    Ray.BiliBiliTool.DomainService.Enhancements.RankingVideoCache? rankingCache = null
) : IVideoDomainService
{
    private static readonly int[] RankingRegions = [1, 3, 4, 5, 36, 119, 155, 160, 181];
    private readonly DailyTaskOptions _dailyTaskOptions = dailyTaskOptions.CurrentValue;
    private readonly Dictionary<string, int> _expDic = Config.Constants.ExpDic;

    /// <summary>
    /// 获取视频详情（WBI 签名版，避免 -412）
    /// </summary>
    /// <param name="aid"></param>
    /// <param name="ck"></param>
    /// <returns></returns>
    public async Task<VideoDetail> GetVideoDetail(string aid, BiliCookie ck)
    {
        var re = await apiApi.GetVideoDetail(
            new GetVideoDetailRequest { aid = aid },
            ck.ToString()
        );
        if (re?.Code != 0 || re.Data is null)
            throw new BiliBusinessException($"获取视频详情失败（业务码 {re?.Code}）");
        return re.Data;
    }

    /// <summary>
    /// 从排行榜获取随机视频
    /// </summary>
    /// <returns></returns>
    public Task<RankingInfo> GetRandomVideoOfRanking() => GetRandomVideoOfRanking(CancellationToken.None);

    public async Task<RankingInfo> GetRandomVideoOfRanking(CancellationToken cancellationToken)
    {
        async Task<IReadOnlyList<RankingInfo>> LoadAsync(CancellationToken token)
        {
            var response = await apiApi.GetRegionRankingVideosV2(token);
            if (response?.Code != 0 || response.Data?.List is not { Count: > 0 })
                throw new BiliBusinessException($"获取排行榜失败或列表为空（业务码 {response?.Code}）");
            return ValidRankings(response.Data.List);
        }
        var videos = rankingCache is null ? await LoadAsync(cancellationToken)
            : await rankingCache.GetOrLoadAsync(LoadAsync, cancellationToken);
        logger.LogDebug("获取排行榜成功");
        return videos[Random.Shared.Next(videos.Count)];
    }

    private static RankingInfo[] ValidRankings(IEnumerable<RankingInfo> entries)
    {
        var valid = entries.Where(entry => entry is { Aid: > 0 } && !string.IsNullOrWhiteSpace(entry.Bvid)).ToArray();
        if (valid.Length == 0) throw new BiliBusinessException("排行榜没有有效视频");
        return valid;
    }

    private async Task<RankingInfo> GetRegionalVideoAsync(CancellationToken token)
    {
        var region = RankingRegions[Random.Shared.Next(RankingRegions.Length)];
        var response = await apiApi.GetRegionalRankingAsync(region, token);
        if (response?.Code != 0 || response.Data?.List is null)
            throw new BiliBusinessException($"获取分区排行榜失败（业务码 {response?.Code}）");
        var entries = ValidRankings(response.Data.List);
        logger.LogInformation("观看和分享选用分区排行榜，分区 {region}", region);
        return entries[Random.Shared.Next(entries.Length)];
    }

    public async Task<UpVideoInfo?> GetRandomVideoOfUp(long upId, int total, BiliCookie ck)
    {
        if (total <= 0)
            return null;

        var req = new SearchVideosByUpIdDto()
        {
            mid = upId,
            ps = 1,
            pn = Random.Shared.Next(total) + 1,
        };

        BiliApiResponse<SearchUpVideosResponse> re = await apiApi.SearchVideosByUpId(
            req,
            ck.ToString()
        );

        if (re?.Code != 0 || re.Data?.Page is not { Count: >= 0 } page || re.Data.List?.Vlist is not { } videos)
            throw new BiliBusinessException($"获取 UP 投稿失败：缺少有效响应或分页（业务码 {re?.Code}）");
        if ((page.Pn > 0 && page.Pn != req.pn) || videos.Count != (req.pn <= page.Count ? 1 : 0))
            throw new BiliBusinessException("获取 UP 投稿失败：返回的视频与请求页不一致");
        return videos.FirstOrDefault();
    }

    /// <summary>
    /// 获取UP主的视频总数量
    /// </summary>
    /// <param name="upId"></param>
    /// <returns></returns>
    public async Task<int> GetVideoCountOfUp(long upId, BiliCookie ck)
    {
        var req = new SearchVideosByUpIdDto() { mid = upId };

        BiliApiResponse<SearchUpVideosResponse> re = await apiApi.SearchVideosByUpId(
            req,
            ck.ToString()
        );
        if (re?.Code != 0 || re.Data?.Page is not { Count: >= 0 })
            throw new BiliBusinessException($"获取 UP 投稿数量失败：缺少有效分页信息（业务码 {re?.Code}）");
        return re.Data.Page.Count;
    }

    public Task WatchAndShareVideo(DailyTaskInfo dailyTaskStatus, BiliCookie ck) =>
        WatchAndShareVideo(dailyTaskStatus, ck, CancellationToken.None);

    public async Task WatchAndShareVideo(DailyTaskInfo dailyTaskStatus, BiliCookie cookie, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var watch = _dailyTaskOptions.IsWatchVideo && !dailyTaskStatus.Watch;
        var share = _dailyTaskOptions.IsShareVideo && !dailyTaskStatus.Share;
        if (!watch)
            TaskStepAccumulator.Record("观看视频", TaskStepStatus.Skipped, dailyTaskStatus.Watch ? "B 站已确认今日完成" : "配置未开启");
        if (!share)
            TaskStepAccumulator.Record("分享视频", TaskStepStatus.Skipped, dailyTaskStatus.Share ? "B 站已确认今日完成" : "配置未开启");
        if (!watch && !share)
        {
            logger.LogInformation("观看和分享已完成或已关闭，跳过选源和请求");
            return;
        }

        VideoInfoDto video;
        try
        {
            video = await GetRandomVideoForWatchAndShare(cookie, cancellationToken);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception)
        {
            TaskStepAccumulator.Record("视频选源", TaskStepStatus.Failed, TaskStepAccumulator.DescribeException(exception));
            throw;
        }
        cancellationToken.ThrowIfCancellationRequested();
        logger.LogInformation("【随机视频】{title}", video.Title);
        if (watch)
        {
            try
            {
                await WatchVideo(video, cookie, cancellationToken);
                TaskStepAccumulator.Record("观看视频", TaskStepStatus.Succeeded, "播放上报接口已确认，实际经验以 B 站记录为准");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception exception)
            {
                TaskStepAccumulator.Record("观看视频", TaskStepStatus.Failed, TaskStepAccumulator.DescribeException(exception));
                if (share) TaskStepAccumulator.Record("分享视频", TaskStepStatus.Skipped, "观看未获确认，未继续分享");
                throw;
            }
        }
        if (share)
        {
            try
            {
                if (!watch && !await OpenVideo(video, cookie, cancellationToken))
                    throw new BiliBusinessException("打开视频失败，未继续分享");
                await ShareVideo(video, cookie, cancellationToken);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception exception)
            {
                TaskStepAccumulator.Record("分享视频", TaskStepStatus.Failed, TaskStepAccumulator.DescribeException(exception));
                throw;
            }
        }
    }

    public Task WatchVideo(VideoInfoDto videoInfo, BiliCookie ck) =>
        WatchVideo(videoInfo, ck, CancellationToken.None);

    public async Task WatchVideo(VideoInfoDto videoInfo, BiliCookie ck, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_dailyTaskOptions.IsUpFriendlyMode)
        {
            if (playbackSession is null) throw new InvalidOperationException("播放增强服务未注册");
            await playbackSession.WatchAsync(videoInfo, ck, cancellationToken);
            if (_dailyTaskOptions.SelectFavorite && favoriteCollection is not null)
            {
                if (!await favoriteCollection.AddAsync(long.Parse(videoInfo.Aid), ck, cancellationToken))
                    logger.LogWarning("本次专用收藏未完成，观看结果保留");
            }
            return;
        }

        //开始上报一次
        if (!await OpenVideo(videoInfo, ck, cancellationToken))
            throw new BiliBusinessException("打开视频失败，未继续上报观看");

        //结束上报一次
        videoInfo.Duration = videoInfo.Duration ?? 15;
        int max = Math.Clamp(videoInfo.Duration.Value, 1, 15);
        int playedTime = Random.Shared.Next(1, max + 1);

        var request = new UploadVideoHeartbeatRequest
        {
            Aid = long.Parse(videoInfo.Aid),
            Bvid = videoInfo.Bvid,
            Cid = videoInfo.Cid,
            Mid = long.Parse(ck.UserId),
            Csrf = ck.BiliJct,

            Played_time = playedTime,
            Realtime = playedTime,
            Real_played_time = playedTime,
        };
        BiliApiResponse apiResponse = await apiApi.UploadVideoHeartbeat(
            request.Aid,
            request.Played_time,
            request,
            ck.ToString(),
            cancellationToken
        );

        if (apiResponse?.Code == 0)
        {
            _expDic.TryGetValue("每日观看视频", out int exp);
            logger.LogInformation(
                "视频播放成功，已观看到第{playedTime}秒，经验+{exp} √",
                playedTime,
                exp
            );
        }
        else
        {
            throw new BiliBusinessException($"视频播放失败（业务码 {apiResponse?.Code}），未继续分享或投币");
        }
    }

    /// <summary>
    /// 分享视频
    /// </summary>
    /// <param name="videoInfo">视频</param>
    public Task ShareVideo(VideoInfoDto videoInfo, BiliCookie cookie) =>
        ShareVideo(videoInfo, cookie, CancellationToken.None);

    public async Task ShareVideo(VideoInfoDto videoInfo, BiliCookie cookie, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!long.TryParse(videoInfo.Aid, out var aid) || aid <= 0)
            throw new BiliBusinessException("视频编号无效，未执行分享");
        var bvid = videoInfo.Bvid;
        var referer = !string.IsNullOrWhiteSpace(bvid) && bvid.Length <= 64
            && bvid.StartsWith("BV", StringComparison.Ordinal) && bvid.All(char.IsAsciiLetterOrDigit)
                ? $"https://www.bilibili.com/video/{bvid}/"
                : $"https://www.bilibili.com/video/av{aid}/";
        var response = await apiApi.ShareVideo(new ShareVideoRequest(aid, cookie.BiliJct),
            cookie.ToString(), referer, cancellationToken);
        if (response?.Code == -403)
        {
            logger.LogWarning("视频分享被-403拒绝（账号级风控标记），跳过当日分享，aid：{aid}", aid);
            TaskStepAccumulator.Record("分享视频", TaskStepStatus.Skipped, "接口返回 -403，本次不重试；未认定今日分享已完成");
            return;
        }
        if (response?.Code != 0)
        {
            logger.LogError("视频分享失败，aid：{aid}，业务码：{code}", aid, response?.Code);
            throw new BiliBusinessException($"视频分享失败（业务码 {response?.Code}），本次不重试");
        }
        logger.LogInformation("视频分享成功（接口已确认），实际经验以 B 站记录为准");
        TaskStepAccumulator.Record("分享视频", TaskStepStatus.Succeeded, "分享接口已确认，实际经验以 B 站记录为准");
    }

    public Task<bool> OpenVideo(VideoInfoDto videoInfo, BiliCookie cookie) =>
        OpenVideo(videoInfo, cookie, CancellationToken.None);

    public async Task<bool> OpenVideo(VideoInfoDto videoInfo, BiliCookie ck, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var request = new UploadVideoHeartbeatRequest
        {
            Aid = long.Parse(videoInfo.Aid),
            Bvid = videoInfo.Bvid,
            Cid = videoInfo.Cid,

            Mid = long.Parse(ck.UserId),
            Csrf = ck.BiliJct,
        };

        //开始上报一次
        BiliApiResponse apiResponse = await apiApi.UploadVideoHeartbeat(
            request.Aid,
            request.Played_time,
            request,
            ck.ToString(),
            cancellationToken
        );

        if (apiResponse?.Code == 0)
        {
            logger.LogDebug("打开视频成功");
            return true;
        }
        else
        {
            logger.LogError("视频打开失败，业务码：{code}", apiResponse?.Code);
            return false;
        }
    }

    #region private
    /// <summary>
    /// 获取一个视频用来观看并分享
    /// </summary>
    /// <returns></returns>
    public Task<VideoInfoDto> GetRandomVideoForWatchAndShare(BiliCookie ck) =>
        GetRandomVideoForWatchAndShare(ck, CancellationToken.None);

    public async Task<VideoInfoDto> GetRandomVideoForWatchAndShare(BiliCookie ck, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        //先从配置的或关注的up中取
        var video = await GetRandomVideoOfFollowingUps(ck).WaitAsync(cancellationToken);
        if (video != null)
            return video;

        //然后从排行榜中取
        cancellationToken.ThrowIfCancellationRequested();
        var entry = _dailyTaskOptions.UseRegionalRanking
            ? await GetRegionalVideoAsync(cancellationToken)
            : await GetRandomVideoOfRanking(cancellationToken);
        return new VideoInfoDto
        {
            Aid = entry.Aid.ToString(),
            Bvid = entry.Bvid,
            Cid = entry.Cid,
            Copyright = entry.Copyright,
            Duration = entry.Duration,
            Title = entry.Title,
        };
    }

    private async Task<VideoInfoDto?> GetRandomVideoOfFollowingUps(BiliCookie ck)
    {
        //配置的UpId
        int configUpsCount = _dailyTaskOptions.SupportUpIdList.Count;
        if (configUpsCount > 0)
        {
            var video = await GetRandomVideoOfUps(_dailyTaskOptions.SupportUpIdList, ck);
            if (video != null)
                return video;
        }

        //关注列表
        var request = new GetFollowingsRequest(long.Parse(ck.UserId));
        BiliApiResponse<GetFollowingsResponse> result = await apiApi.GetFollowings(
            request,
            ck.ToString()
        );
        if (result?.Code != 0 || result.Data is null || result.Data.List is null)
            throw new BiliBusinessException($"获取关注列表失败（业务码 {result?.Code}）");
        if (result.Data.Total > 0 && result.Data.List.Count > 0)
        {
            var video = await GetRandomVideoOfUps(result.Data.List.Select(x => x.Mid).ToList(), ck);
            if (video != null)
                return video;
        }

        return null;
    }

    /// <summary>
    /// 从up集合中获取一个随机视频
    /// </summary>
    /// <param name="upIds"></param>
    /// <returns></returns>
    private async Task<VideoInfoDto?> GetRandomVideoOfUps(List<long> upIds, BiliCookie ck)
    {
        var eligible = upIds.Where(identifier => identifier > 0 && identifier.ToString() != ck.UserId).Distinct().ToArray();
        if (eligible.Length == 0) return null;
        long upId = eligible[Random.Shared.Next(eligible.Length)];

        int count = await GetVideoCountOfUp(upId, ck);

        if (count > 0)
        {
            var video = await GetRandomVideoOfUp(upId, count, ck);
            if (video is null || video.Aid <= 0 || string.IsNullOrWhiteSpace(video.Bvid))
                return null;
            return new VideoInfoDto
            {
                Aid = video.Aid.ToString(),
                Bvid = video.Bvid,
                //Cid=,
                //Copyright=
                Title = video.Title,
                Duration = video.Duration,
            };
        }

        return null;
    }
    #endregion private
}
