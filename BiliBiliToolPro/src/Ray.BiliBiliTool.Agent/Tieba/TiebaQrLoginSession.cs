using System.Net;
using System.Text.Json;

namespace Ray.BiliBiliTool.Agent.Tieba;

public enum TiebaQrLoginStatus
{
    Waiting,
    Scanned,
    Success,
    Expired,
    Canceled,
    Failed,
}

public sealed record TiebaQrCode(string ImageDataUri, DateTimeOffset ExpiresAt);

public sealed class TiebaQrLoginResult(
    TiebaQrLoginStatus status,
    string? cookie = null,
    string? message = null
)
{
    public TiebaQrLoginStatus Status { get; } = status;
    public string? Cookie { get; } = cookie;
    public string? Message { get; } = message;
}

public sealed class TiebaQrLoginException(string message) : Exception(message) { }

public interface ITiebaQrLoginSession : IDisposable
{
    Task<TiebaQrCode> GenerateAsync(CancellationToken cancellationToken);
    Task<TiebaQrLoginResult> PollAsync(CancellationToken cancellationToken);
}

public interface ITiebaQrLoginSessionFactory
{
    ITiebaQrLoginSession Create();
}

public sealed class TiebaQrLoginSessionFactory(IHttpClientFactory httpClientFactory)
    : ITiebaQrLoginSessionFactory
{
    public ITiebaQrLoginSession Create() =>
        new TiebaQrLoginSession(httpClientFactory.CreateClient(TiebaClientExtensions.QrLoginClientName));
}

public sealed class TiebaQrLoginSession(HttpClient client, TimeProvider? timeProvider = null)
    : ITiebaQrLoginSession
{
    private static readonly Uri PassportUri = new("https://passport.baidu.com/");
    private static readonly Uri TiebaUri = new("https://tieba.baidu.com/");
    private readonly CookieContainer _cookies = new();
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private readonly string _gid = Guid.NewGuid().ToString().ToUpperInvariant();
    private string? _sign;
    private DateTimeOffset _expiresAt;
    private bool _finished;
    private bool _disposed;

    public async Task<TiebaQrCode> GenerateAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_sign is not null)
            throw new TiebaQrLoginException("请刷新二维码后重新扫码");

        using var response = await GetAsync(
            "v2/api/getqrcode",
            new()
            {
                ["lp"] = "pc",
                ["qrloginfrom"] = "pc",
                ["tpl"] = "tb",
                ["apiver"] = "v3",
                ["gid"] = _gid,
                ["tt"] = Timestamp(),
            },
            cancellationToken
        );
        using var document = ParseResponse(await response.Content.ReadAsStringAsync(cancellationToken));
        var metadata = document.RootElement;
        var sign = Read(metadata, "sign");
        if (Read(metadata, "errno") != "0" || string.IsNullOrWhiteSpace(sign))
            throw new TiebaQrLoginException("百度未能生成二维码，请稍后重试或导入 Cookie");

        using var image = await GetAsync(
            "v2/api/qrcode",
            new() { ["sign"] = sign, ["lp"] = "pc", ["qrloginfrom"] = "pc" },
            cancellationToken
        );
        var bytes = await image.Content.ReadAsByteArrayAsync(cancellationToken);
        if (bytes.Length < 8 || !bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            throw new TiebaQrLoginException("百度返回的二维码图片异常，请刷新重试");

        _sign = sign;
        _expiresAt = _clock.GetUtcNow().AddMinutes(5);
        return new TiebaQrCode($"data:image/png;base64,{Convert.ToBase64String(bytes)}", _expiresAt);
    }

    public async Task<TiebaQrLoginResult> PollAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (_sign is null || _finished)
            throw new TiebaQrLoginException("扫码会话已结束，请刷新二维码");
        if (_clock.GetUtcNow() >= _expiresAt)
            return new(TiebaQrLoginStatus.Expired);

        using var response = await GetAsync(
            "channel/unicast",
            new()
            {
                ["channel_id"] = _sign,
                ["tpl"] = "tb",
                ["gid"] = _gid,
                ["apiver"] = "v3",
                ["callback"] = "",
                ["tt"] = Timestamp(),
            },
            cancellationToken
        );
        using var document = ParseResponse(await response.Content.ReadAsStringAsync(cancellationToken));
        var state = document.RootElement;
        var error = Read(state, "errno");
        if (_clock.GetUtcNow() >= _expiresAt)
            return new(TiebaQrLoginStatus.Expired);
        if (error == "1")
            return new(TiebaQrLoginStatus.Waiting);
        if (error != "0" || !state.TryGetProperty("channel_v", out var channelValue))
            return new(TiebaQrLoginStatus.Failed, message: "二维码已失效或被百度拒绝，请刷新重试");

        using var channel = ParseResponse(
            channelValue.ValueKind == JsonValueKind.String
                ? channelValue.GetString() ?? ""
                : channelValue.GetRawText()
        );
        var scan = channel.RootElement;
        switch (Read(scan, "status"))
        {
            case "1":
                return new(TiebaQrLoginStatus.Scanned);
            case "2":
                return new(TiebaQrLoginStatus.Canceled);
            case "0":
                var ticket = Read(scan, "v");
                if (!string.IsNullOrWhiteSpace(ticket))
                    return await CompleteAsync(ticket, cancellationToken);
                break;
        }
        return new(TiebaQrLoginStatus.Failed, message: "百度未完成扫码确认，请刷新二维码重试");
    }

    private async Task<TiebaQrLoginResult> CompleteAsync(string ticket, CancellationToken cancellationToken)
    {
        var timestamp = Timestamp();
        using var response = await GetAsync(
            "v3/login/main/qrbdusslogin",
            new()
            {
                ["bduss"] = ticket,
                ["v"] = timestamp,
                ["tt"] = timestamp,
                ["time"] = _clock.GetUtcNow().ToUnixTimeSeconds().ToString(),
                ["u"] = TiebaUri.AbsoluteUri,
                ["tpl"] = "tb",
                ["apiver"] = "v3",
                ["qrcode"] = "1",
                ["loginVersion"] = "v4",
                ["callback"] = "",
            },
            cancellationToken
        );
        using var document = ParseResponse(await response.Content.ReadAsStringAsync(cancellationToken));
        var login = document.RootElement;
        _finished = true;
        if (
            login.TryGetProperty("errInfo", out var errorInfo)
            && Read(errorInfo, "no") is { } error
            && error != "0"
        )
            return new(TiebaQrLoginStatus.Failed, message: "百度未完成登录，请在手机上完成安全验证后重新扫码，或导入 Cookie");

        if (
            login.TryGetProperty("data", out var data)
            && data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("session", out var session)
        )
        {
            AddCredential(session, "bduss", "BDUSS");
            AddCredential(session, "ptoken", "PTOKEN");
            AddCredential(session, "stoken", "STOKEN");
        }

        if (string.IsNullOrWhiteSpace(_cookies.GetCookies(TiebaUri)["BDUSS"]?.Value))
            return new(TiebaQrLoginStatus.Failed, message: "百度未返回贴吧登录凭据，请重新扫码或导入 Cookie");

        return new(TiebaQrLoginStatus.Success, _cookies.GetCookieHeader(TiebaUri));
    }

    private void AddCredential(JsonElement session, string property, string name)
    {
        if (_cookies.GetCookies(TiebaUri)[name] is not null)
            return;
        var value = Read(session, property);
        if (string.IsNullOrWhiteSpace(value))
            return;
        try
        {
            _cookies.Add(new Cookie(name, value, "/", ".baidu.com") { Secure = true });
        }
        catch (CookieException)
        {
            throw new TiebaQrLoginException("百度返回的登录凭据格式异常，请重新扫码");
        }
    }

    private async Task<HttpResponseMessage> GetAsync(
        string path,
        Dictionary<string, string> parameters,
        CancellationToken cancellationToken
    )
    {
        var query = string.Join("&", parameters.Select(item => $"{Uri.EscapeDataString(item.Key)}={Uri.EscapeDataString(item.Value)}"));
        var uri = new Uri(PassportUri, $"{path}?{query}");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        var cookie = _cookies.GetCookieHeader(uri);
        if (!string.IsNullOrWhiteSpace(cookie))
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException)
        {
            throw new TiebaQrLoginException("无法连接百度登录服务，请稍后重试或导入 Cookie");
        }
        if (!response.IsSuccessStatusCode)
        {
            response.Dispose();
            throw new TiebaQrLoginException("百度登录服务请求失败，请稍后重试或导入 Cookie");
        }
        if (response.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            foreach (var header in cookies)
            {
                try
                {
                    _cookies.SetCookies(uri, header);
                }
                catch (CookieException) { }
            }
        }
        return response;
    }

    private string Timestamp() => _clock.GetUtcNow().ToUnixTimeMilliseconds().ToString();

    private static JsonDocument ParseResponse(string content)
    {
        var json = content.Trim();
        if (!json.StartsWith('{'))
        {
            var opening = json.IndexOf('(');
            var closing = json.LastIndexOf(')');
            if (opening < 0 || closing <= opening)
                throw new TiebaQrLoginException("百度登录服务返回异常，请刷新二维码重试");
            json = json[(opening + 1)..closing];
        }
        try
        {
            var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
                return document;
            document.Dispose();
        }
        catch (JsonException) { }
        throw new TiebaQrLoginException("百度登录服务返回异常，请刷新二维码重试");
    }

    private static string? Read(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value)
            ? value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString()
            : null;

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _sign = null;
        foreach (Cookie cookie in _cookies.GetAllCookies())
            cookie.Expired = true;
        client.Dispose();
    }
}
