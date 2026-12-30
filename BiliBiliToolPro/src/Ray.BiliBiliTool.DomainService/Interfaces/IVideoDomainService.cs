using System.Threading.Tasks;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Daily;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Video;
using Ray.BiliBiliTool.DomainService.Dtos;

namespace Ray.BiliBiliTool.DomainService.Interfaces;

/// <summary>
/// 视频
/// </summary>
public interface IVideoDomainService : IDomainService
{
    /// <summary>
    /// 获取视频详情（WBI 签名版，避免 -412）
    /// </summary>
    /// <param name="aid"></param>
    /// <param name="ck"></param>
    /// <returns></returns>
    Task<VideoDetail> GetVideoDetail(string aid, BiliCookie ck);

    /// <summary>
    /// 从排行榜获取一个随机视频
    /// </summary>
    /// <returns></returns>
    Task<RankingInfo> GetRandomVideoOfRanking();

    Task<RankingInfo> GetRandomVideoOfRanking(CancellationToken cancellationToken) =>
        GetRandomVideoOfRanking().WaitAsync(cancellationToken);

    /// <summary>
    /// 从某个指定UP下获取随机视频
    /// </summary>
    /// <param name="upId"></param>
    /// <param name="total"></param>
    /// <returns></returns>
    Task<UpVideoInfo?> GetRandomVideoOfUp(long upId, int total, BiliCookie ck);

    Task<int> GetVideoCountOfUp(long upId, BiliCookie ck);

    /// <summary>
    /// 观看并分享视频
    /// </summary>
    /// <param name="dailyTaskStatus"></param>
    Task WatchAndShareVideo(DailyTaskInfo dailyTaskStatus, BiliCookie ck);

    Task WatchAndShareVideo(DailyTaskInfo dailyTaskStatus, BiliCookie cookie, CancellationToken cancellationToken) =>
        WatchAndShareVideo(dailyTaskStatus, cookie);

    /// <summary>
    /// 观看
    /// </summary>
    /// <param name="aid"></param>
    /// <param name="dailyTaskStatus"></param>
    Task WatchVideo(VideoInfoDto videoInfo, BiliCookie ck);

    Task WatchVideo(VideoInfoDto videoInfo, BiliCookie cookie, CancellationToken cancellationToken) =>
        WatchVideo(videoInfo, cookie);

    /// <summary>
    /// 分享
    /// </summary>
    /// <param name="aid"></param>
    /// <param name="dailyTaskStatus"></param>
    Task ShareVideo(VideoInfoDto videoInfo, BiliCookie ck);

    Task ShareVideo(VideoInfoDto videoInfo, BiliCookie cookie, CancellationToken cancellationToken) =>
        ShareVideo(videoInfo, cookie).WaitAsync(cancellationToken);

    /// <summary>
    /// 取一个用于观看/分享的随机视频（「今日任务」页面补做单项时使用）
    /// </summary>
    Task<VideoInfoDto> GetRandomVideoForWatchAndShare(BiliCookie ck);

    Task<VideoInfoDto> GetRandomVideoForWatchAndShare(BiliCookie cookie, CancellationToken cancellationToken) =>
        GetRandomVideoForWatchAndShare(cookie).WaitAsync(cancellationToken);

    /// <summary>
    /// 打开视频（上报一次播放进度，补做分享前使用）
    /// </summary>
    Task<bool> OpenVideo(VideoInfoDto videoInfo, BiliCookie ck);

    Task<bool> OpenVideo(VideoInfoDto videoInfo, BiliCookie cookie, CancellationToken cancellationToken) =>
        OpenVideo(videoInfo, cookie).WaitAsync(cancellationToken);
}
