using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Video;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain.Exceptions;
using Ray.BiliBiliTool.DomainService.Dtos;
using Ray.BiliBiliTool.DomainService.Interfaces;

namespace Ray.BiliBiliTool.DomainService.Enhancements;

public interface IPlaybackSessionService : IDomainService
{
    Task WatchAsync(VideoInfoDto video, BiliCookie cookie, CancellationToken cancellationToken);
}

public sealed class PlaybackSessionService(
    IApiApi api,
    IOptionsMonitor<DailyTaskOptions> options,
    IEnhancementDelay delay,
    ILogger<PlaybackSessionService> logger,
    TimeProvider? clock = null
) : IPlaybackSessionService
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task WatchAsync(VideoInfoDto video, BiliCookie cookie, CancellationToken cancellationToken)
    {
        if (!options.CurrentValue.IsUpFriendlyMode) return;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!long.TryParse(video.Aid, out var aid) || aid <= 0)
                throw new BiliBusinessException("视频编号无效，未开始增强播放会话");
            var response = await api.GetVideoDetail(new GetVideoDetailRequest { aid = video.Aid }, cookie.ToString()).WaitAsync(cancellationToken);
            var detail = response.Data;
            if (response.Code != 0 || detail is null || detail.Aid != aid || detail.Duration <= 0)
                throw new BiliBusinessException("未获取到有效视频详情，未开始增强播放会话");
            long cid = video.Cid > 0 ? video.Cid : detail.Cid;
            if (cid <= 0 || string.IsNullOrWhiteSpace(detail.Bvid))
                throw new BiliBusinessException("视频缺少有效分 P 标识，未开始增强播放会话");
            int planned = (int)Math.Min(detail.Duration, Math.Clamp(options.CurrentValue.UpFriendlyWatchSeconds, 1, 3600));
            long start = _clock.GetUtcNow().ToUnixTimeSeconds();
            await HeartbeatAsync(detail, cid, cookie, start, 0, 1, cancellationToken);
            int progress = 0;
            while (progress < planned)
            {
                int segment = Math.Min(15, planned - progress);
                await delay.WaitAsync(TimeSpan.FromSeconds(segment), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                progress += segment;
                await HeartbeatAsync(detail, cid, cookie, start, progress, 0, cancellationToken);
            }
            await HeartbeatAsync(detail, cid, cookie, start, progress, 2, cancellationToken);
            logger.LogInformation("UP 友好播放会话已上报 {seconds} 秒；不下载媒体，有效播放统计以 B 站为准", progress);
        }
        catch (OperationCanceledException) { throw; }
        catch (BiliBusinessException) { throw; }
        catch (Exception) { throw new BiliBusinessException("增强播放会话请求失败，未确认观看完成"); }
    }

    private async Task HeartbeatAsync(VideoDetail video, long cid, BiliCookie cookie, long start, int progress,
        int playType, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var request = new UploadVideoHeartbeatRequest
        {
            Aid = video.Aid, Bvid = video.Bvid, Cid = cid, Mid = long.Parse(cookie.UserId), Csrf = cookie.BiliJct,
            Start_ts = start, Played_time = progress, Real_played_time = progress, Realtime = progress, Play_type = playType,
        };
        var response = await api.UploadVideoHeartbeat(video.Aid, progress, request, cookie.ToString()).WaitAsync(cancellationToken);
        if (response.Code != 0)
            throw new BiliBusinessException($"播放心跳未成功（业务码 {response.Code}），停止后续互动");
    }
}
