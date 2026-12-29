using QRCoder;
using Ray.BiliBiliTool.Agent.Enhancements;
using Ray.BiliBiliTool.Domain.Exceptions;
using Ray.BiliBiliTool.DomainService.Interfaces;

namespace Ray.BiliBiliTool.DomainService.Enhancements;

public enum TvLoginState { Waiting, Scanned, Success, Expired }

public sealed class TvAuthorizationCredential(string userId, string accessKey, DateTimeOffset? expiresAt)
{
    public string UserId { get; } = userId;
    public string AccessKey { get; } = accessKey;
    public DateTimeOffset? ExpiresAt { get; } = expiresAt;
}

public interface ITvLoginSessionFactory : IDomainService
{
    TvLoginSession Create(string userId);
}

public sealed class TvLoginSessionFactory(ITvPassportApi passportApi, TimeProvider? clock = null) : ITvLoginSessionFactory
{
    public TvLoginSession Create(string userId) => new(passportApi, userId, clock);
}

public sealed class TvLoginSession : IDisposable
{
    private readonly ITvPassportApi _passportApi;
    private readonly TimeProvider _clock;
    private readonly string _localId = PassportTvLoginRequestSigner.CreateLocalId();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _authCode;
    private DateTimeOffset _qrExpiresAt;
    private bool _disposed;

    public TvLoginSession(ITvPassportApi passportApi, string userId, TimeProvider? clock = null)
    {
        if (!long.TryParse(userId, out var numericId) || numericId <= 0)
            throw new ArgumentException("B 站 UID 无效", nameof(userId));
        _passportApi = passportApi;
        UserId = numericId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _clock = clock ?? TimeProvider.System;
    }

    public string UserId { get; }
    public string? QrImageBase64 { get; private set; }
    public TvAuthorizationCredential? Credential { get; private set; }

    public async Task GenerateAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        await _gate.WaitAsync(linked.Token);
        try
        {
            Credential = null;
            _authCode = null;
            QrImageBase64 = null;
            var request = new PassportTvQrCodeAuthRequest(_localId) { ts = _clock.GetUtcNow().ToUnixTimeSeconds() };
            request.sign = PassportTvLoginRequestSigner.BuildSignedQuery(_localId, request.ts).Split("&sign=")[^1];
            var response = await _passportApi.GenerateAsync(request, _localId, linked.Token);
            linked.Token.ThrowIfCancellationRequested();
            if (response.Code != 0 || response.Data is null || string.IsNullOrWhiteSpace(response.Data.auth_code)
                || response.Data.auth_code.Length > 2048 || response.Data.auth_code.Any(char.IsControl)
                || !Uri.TryCreate(response.Data.url, UriKind.Absolute, out var url)
                || url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort || url.UserInfo.Length != 0
                || !(url.Host == "bilibili.com" || url.Host.EndsWith(".bilibili.com", StringComparison.OrdinalIgnoreCase)))
                throw new BiliBusinessException("无法生成有效的 TV 授权二维码，请稍后重试");
            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(url.AbsoluteUri, QRCodeGenerator.ECCLevel.M);
            using var image = new PngByteQRCode(data);
            QrImageBase64 = Convert.ToBase64String(image.GetGraphic(6));
            _authCode = response.Data.auth_code;
            _qrExpiresAt = _clock.GetUtcNow().AddMinutes(2);
        }
        catch (OperationCanceledException) { throw; }
        catch (BiliBusinessException) { throw; }
        catch (Exception) { throw new BiliBusinessException("TV 授权请求失败，请检查网络后重试"); }
        finally { _gate.Release(); }
    }

    public async Task<TvLoginState> PollAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        await _gate.WaitAsync(linked.Token);
        try
        {
            if (Credential is not null) return TvLoginState.Success;
            if (_authCode is null) throw new BiliBusinessException("请先生成 TV 授权二维码");
            if (_clock.GetUtcNow() >= _qrExpiresAt) return TvLoginState.Expired;
            var request = new PassportTvQrCodePollRequest(_localId, _authCode) { ts = _clock.GetUtcNow().ToUnixTimeSeconds() };
            request.sign = PassportTvLoginRequestSigner.BuildSignedQuery(_localId, request.ts,
                $"auth_code={Uri.EscapeDataString(_authCode)}").Split("&sign=")[^1];
            var response = await _passportApi.PollAsync(request, _localId, linked.Token);
            linked.Token.ThrowIfCancellationRequested();
            if (response.Code is 86101 or 86039) return TvLoginState.Waiting;
            if (response.Code == 86090) return TvLoginState.Scanned;
            if (response.Code == 86038) return TvLoginState.Expired;
            if (response.Code != 0 || response.Data is null)
                throw new BiliBusinessException($"TV 授权未成功（业务码 {response.Code}），请重新扫码");
            var result = response.Data;
            var identifiers = new List<string>();
            if (result.mid > 0) identifiers.Add(result.mid.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (result.token_info?.mid > 0) identifiers.Add(result.token_info.mid.ToString(System.Globalization.CultureInfo.InvariantCulture));
            foreach (var cookie in result.cookie_info?.cookies ?? [])
                if (cookie.name == "DedeUserID" && !string.IsNullOrWhiteSpace(cookie.value)) identifiers.Add(cookie.value.Trim());
            if (identifiers.Count == 0 || identifiers.Any(identifier => identifier != UserId))
                throw new BiliBusinessException("扫码账号与所选 B 站账号不一致，未保存授权，请换用对应账号扫码");
            var accessKey = result.access_token ?? result.token_info?.access_token;
            if (string.IsNullOrWhiteSpace(accessKey) || accessKey.Length > 2048 || accessKey.Any(character => char.IsWhiteSpace(character) || char.IsControl(character))
                || (result.access_token is not null && result.token_info?.access_token is not null
                    && result.access_token != result.token_info.access_token))
                throw new BiliBusinessException("TV 授权未返回有效凭据，请重新扫码");
            int expiresIn = result.expires_in > 0 ? result.expires_in : result.token_info?.expires_in ?? 0;
            Credential = new(UserId, accessKey, expiresIn > 0 ? _clock.GetUtcNow().AddSeconds(expiresIn) : null);
            _authCode = null;
            QrImageBase64 = null;
            return TvLoginState.Success;
        }
        catch (OperationCanceledException) { throw; }
        catch (BiliBusinessException) { throw; }
        catch (Exception) { throw new BiliBusinessException("TV 授权状态查询失败，请稍后重试"); }
        finally { _gate.Release(); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        Credential = null;
        _authCode = null;
        QrImageBase64 = null;
    }
}
