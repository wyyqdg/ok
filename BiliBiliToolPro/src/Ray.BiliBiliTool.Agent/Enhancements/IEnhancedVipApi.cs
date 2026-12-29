using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Refit;

namespace Ray.BiliBiliTool.Agent.Enhancements;

[Headers("app-key: android64", "env: prod", "Referer: https://big.bilibili.com/mobile/bigPoint/task")]
public interface IEnhancedVipApi
{
    [Post("/pgc/activity/score/task/receive/v2")]
    Task<BiliApiResponse> ReceiveAsync(
        [Body(BodySerializationMethod.UrlEncoded)] VipBigPointTaskAppRequest request,
        [Header("Cookie")] string cookie,
        CancellationToken cancellationToken = default
    );

    [Post("/pgc/activity/deliver/material/receive")]
    Task<BiliApiResponse<StartOgvWatchResponse>> StartAsync(
        [Body(BodySerializationMethod.UrlEncoded)] StartOgvWatchRequest request,
        [Header("Cookie")] string cookie,
        [Header("buvid")] string buvid,
        [Header("x-bili-mid")] string userId,
        CancellationToken cancellationToken = default
    );

    [Post("/pgc/activity/deliver/task/complete")]
    Task<BiliApiResponse> CompleteAsync(
        [Body(BodySerializationMethod.UrlEncoded)] CompleteOgvWatchRequest request,
        [Header("Cookie")] string cookie,
        [Header("buvid")] string buvid,
        [Header("x-bili-mid")] string userId,
        CancellationToken cancellationToken = default
    );
}
