using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Ray.BiliBiliTool.Agent.Enhancements;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain.Exceptions;
using Ray.BiliBiliTool.DomainService.Interfaces;
using CompleteRequest = Ray.BiliBiliTool.Agent.Enhancements.CompleteOgvWatchRequest;
using StartRequest = Ray.BiliBiliTool.Agent.Enhancements.StartOgvWatchRequest;

namespace Ray.BiliBiliTool.DomainService.Enhancements;

public enum VipEpisodeWatchResult
{
    Unconfirmed,
    AlreadyCompleted,
    Confirmed,
}

public interface IVipEpisodeWatchService : IDomainService
{
    Task<VipEpisodeWatchResult> CompleteAsync(BiliCookie cookie, CancellationToken cancellationToken);
}

public sealed class VipEpisodeWatchService(
    IEnhancedVipApi episodeApi,
    IApiApi api,
    IVipBigPointDomainService vipService,
    IOptionsMonitor<VipBigPointOptions> options,
    IEnhancementDelay delay,
    ILogger<VipEpisodeWatchService> logger,
    TimeProvider? clock = null
) : IVipEpisodeWatchService
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<VipEpisodeWatchResult> CompleteAsync(BiliCookie cookie, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var settings = options.CurrentValue;
        if (!settings.AccessKeys.TryGetValue(cookie.UserId, out var accessKey) || string.IsNullOrWhiteSpace(accessKey)
            || accessKey.Length > 2048 || accessKey.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)))
            throw new BiliBusinessException("剧集观看尚未授权，请在账号管理中为当前 UID 完成 TV 授权");
        if (settings.AccessKeyExpiresAt.TryGetValue(cookie.UserId, out var expiresAt)
            && expiresAt != 0 && (expiresAt <= _clock.GetUtcNow().ToUnixTimeSeconds() || expiresAt > 253402300799))
            throw new BiliBusinessException("当前账号的 TV 授权已过期，请在账号管理中重新授权");
        var seasons = settings.ViewBangumiList.Where(season => season > 0).Distinct().ToArray();
        if (seasons.Length == 0)
            throw new BiliBusinessException("请在会员大积分配置中填写可用的番剧 season_id");
        try
        {
            var snapshot = await vipService.GetCombineAsync(cookie).WaitAsync(cancellationToken);
            var task = VipEpisodeMission.Find(snapshot);
            if (task is null) throw new BiliBusinessException("积分中心未下发观看剧集任务，无法确认执行");
            var progress = VipEpisodeMission.Inspect(snapshot);
            if (progress == VipEpisodeProgress.Completed) return VipEpisodeWatchResult.AlreadyCompleted;
            if (progress != VipEpisodeProgress.Incomplete)
                throw new BiliBusinessException("积分中心的观看状态不明确，未提交观看请求");
            if (task.state == 0)
            {
                var receive = new VipBigPointTaskAppRequest(VipEpisodeMission.Code, cookie.BiliJct);
                VipBigPointAppRequestSigner.PopulateAppSign(receive, accessKey);
                var receipt = await episodeApi.ReceiveAsync(receive, cookie.ToString(), cancellationToken);
                if (receipt.Code != 0)
                    throw new BiliBusinessException($"观看任务领取未成功（业务码 {receipt.Code}），未继续起播");
            }
            var season = seasons[Random.Shared.Next(seasons.Length)];
            var metadata = await api.GetBangumiBySsid(season, cookie.ToString()).WaitAsync(cancellationToken);
            if (metadata.Code != 0 || metadata.Result?.episodes is null)
                throw new BiliBusinessException("无法取得可用剧集，未提交观看完成");
            var episodes = metadata.Result.episodes.Where(episode => episode.status == 2 && episode.ep_id > 0 && episode.cid > 0).ToArray();
            if (episodes.Length == 0) throw new BiliBusinessException("配置的番剧没有可用正片，请更换番剧编号");
            var episode = episodes[Random.Shared.Next(episodes.Length)];
            var start = new StartRequest(episode.ep_id, season, cookie.BiliJct) { ts = _clock.GetUtcNow().ToUnixTimeSeconds() };
            VipBigPointAppRequestSigner.PopulateAppSign(start, accessKey);
            var response = await episodeApi.StartAsync(start, cookie.ToString(), cookie.Buvid, cookie.UserId, cancellationToken);
            if (response.Code != 0 || response.Data is null)
                throw new BiliBusinessException($"观看起播未成功（业务码 {response.Code}），未提交完成");
            var context = response.Data;
            if (!context.HasValidTaskContext || context.watch_count_down_cfg is null
                || context.watch_count_down_cfg.milliseconds <= 0 || context.watch_count_down_cfg.milliseconds > 3_600_000)
                throw new BiliBusinessException("起播响应缺少有效任务凭据或倒计时，未提交观看完成");
            var duration = TimeSpan.FromMilliseconds((long)context.CountdownMilliseconds + 5000);
            logger.LogInformation("等待服务端剧集倒计时 {seconds} 秒，不下载音视频媒体", duration.TotalSeconds);
            await delay.WaitAsync(duration, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var complete = new CompleteRequest(context.task_id, context.token!, cookie.BiliJct)
            {
                timestamp = _clock.GetUtcNow().ToUnixTimeMilliseconds(),
                ts = _clock.GetUtcNow().ToUnixTimeSeconds(),
            };
            VipBigPointAppRequestSigner.PopulateOgvTaskSigns(complete);
            VipBigPointAppRequestSigner.PopulateAppSign(complete, accessKey);
            var result = await episodeApi.CompleteAsync(complete, cookie.ToString(), cookie.Buvid, cookie.UserId, cancellationToken);
            if (result.Code != 0) throw new BiliBusinessException($"观看完成上报未成功（业务码 {result.Code}）");
            var confirmation = await vipService.GetCombineAsync(cookie).WaitAsync(cancellationToken);
            if (VipEpisodeMission.Inspect(confirmation) != VipEpisodeProgress.Completed)
                throw new BiliBusinessException("观看上报已发送，但服务端尚未确认任务完成，请稍后检查积分明细");
            logger.LogInformation("剧集任务已由服务端确认完成，实际到账以积分明细为准");
            return VipEpisodeWatchResult.Confirmed;
        }
        catch (OperationCanceledException) { throw; }
        catch (BiliBusinessException) { throw; }
        catch (Exception) { throw new BiliBusinessException("剧集观看请求失败，未确认完成；请检查网络或重新进行 TV 授权"); }
    }
}
