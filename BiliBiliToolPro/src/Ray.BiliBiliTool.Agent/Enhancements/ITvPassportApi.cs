using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Refit;

namespace Ray.BiliBiliTool.Agent.Enhancements;

public interface ITvPassportApi
{
    [Post("/x/passport-tv-login/qrcode/auth_code")]
    Task<BiliApiResponse<PassportTvQrCodeData>> GenerateAsync(
        [Body(BodySerializationMethod.UrlEncoded)] PassportTvQrCodeAuthRequest request,
        [Header("buvid")] string localId,
        CancellationToken cancellationToken = default
    );

    [Post("/x/passport-tv-login/qrcode/poll")]
    Task<BiliApiResponse<PassportTvPollData>> PollAsync(
        [Body(BodySerializationMethod.UrlEncoded)] PassportTvQrCodePollRequest request,
        [Header("buvid")] string localId,
        CancellationToken cancellationToken = default
    );
}
