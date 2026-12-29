using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Ray.BiliBiliTool.Agent.Tieba.Dtos;

namespace Ray.BiliBiliTool.Agent.Tieba;

/// <summary>
/// 百度贴吧开放接口客户端。请求参数与签名规则对齐上游脚本（Sitoi/dailycheckin）。
/// </summary>
public interface ITiebaApi
{
    /// <summary>校验登录状态并获取 tbs</summary>
    Task<TiebaTbsResult> GetTbsAsync(string cookie, CancellationToken cancellationToken);

    /// <summary>获取百度账号昵称（登录信息），失败时返回空</summary>
    Task<string> GetLoginUserNameAsync(string cookie, CancellationToken cancellationToken);

    /// <summary>获取关注的贴吧列表（一页）</summary>
    Task<TiebaForumListResult> GetFavoriteForumsAsync(
        string cookie,
        int pageNo,
        CancellationToken cancellationToken
    );

    /// <summary>为单个贴吧签到</summary>
    Task<TiebaSignResult> SignForumAsync(
        string cookie,
        string fid,
        string kw,
        string tbs,
        CancellationToken cancellationToken
    );
}

/// <inheritdoc cref="ITiebaApi" />
public class TiebaApi(IHttpClientFactory httpClientFactory, ILogger<TiebaApi> logger) : ITiebaApi
{
    private const string SignKey = "tiebaclient!!!";
    private const string TbsUrl = "https://tieba.baidu.com/dc/common/tbs";
    private const string LikeUrl = "https://c.tieba.baidu.com/c/f/forum/like";
    private const string SignUrl = "https://c.tieba.baidu.com/c/c/forum/sign";
    private const string LoginInfoUrl = "https://zhidao.baidu.com/api/loginInfo";
    private const int MaxAttempts = 3;
    private const int MaxRedirects = 3;

    private static readonly Dictionary<string, string> ClientSignData = new()
    {
        ["_client_type"] = "2",
        ["_client_version"] = "9.7.8.0",
        ["_phone_imei"] = "000000000000000",
        ["model"] = "MI+5",
        ["net_type"] = "1",
    };

    public async Task<TiebaTbsResult> GetTbsAsync(
        string cookie,
        CancellationToken cancellationToken
    )
    {
        var response = await SendAsync(
            () => SendFormAsync(cookie, TbsUrl, null, cancellationToken),
            cancellationToken
        );
        if (response is null)
            return new TiebaTbsResult(false, "", "请求贴吧 tbs 失败");

        using var document = ParseJson(response);
        if (document is null)
            return new TiebaTbsResult(false, "", "贴吧 tbs 返回内容无法解析");

        var root = document.RootElement;
        var isLogin = ReadInt(root, "is_login");
        if (isLogin == 0)
            return new TiebaTbsResult(false, "", "登录失败，Cookie 异常");

        var tbs = ReadString(root, "tbs");
        if (string.IsNullOrWhiteSpace(tbs))
            return new TiebaTbsResult(false, "", "未获取到 tbs 令牌");

        return new TiebaTbsResult(true, tbs, "登录成功");
    }

    public async Task<string> GetLoginUserNameAsync(
        string cookie,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var response = await SendAsync(
                () => SendFormAsync(cookie, LoginInfoUrl, null, cancellationToken),
                cancellationToken
            );
            if (string.IsNullOrWhiteSpace(response))
                return string.Empty;

            using var document = ParseJson(response);
            var name = document?.RootElement is { } root ? ReadString(root, "userName") : "";
            return string.IsNullOrWhiteSpace(name) ? "" : name;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "获取贴吧账号昵称失败");
            return "";
        }
    }

    public async Task<TiebaForumListResult> GetFavoriteForumsAsync(
        string cookie,
        int pageNo,
        CancellationToken cancellationToken
    )
    {
        var bduss = ReadCookieValue(cookie, "BDUSS");
        if (string.IsNullOrWhiteSpace(bduss))
            return new TiebaForumListResult([], false, "Cookie 中未找到 BDUSS", false);

        var data = new Dictionary<string, string>
        {
            ["BDUSS"] = bduss,
            ["_client_id"] = "wappc_1534235498291_488",
            ["from"] = "1008621y",
            ["page_no"] = pageNo.ToString(CultureInfo.InvariantCulture),
            ["page_size"] = "200",
            ["timestamp"] = Timestamp(),
            ["vcode_tag"] = "11",
        };
        foreach (var item in ClientSignData)
            data[item.Key] = item.Value;

        var response = await SendAsync(
            () => SendFormAsync(cookie, LikeUrl, data, cancellationToken),
            cancellationToken
        );
        if (response is null)
            return new TiebaForumListResult([], false, "请求贴吧列表失败", false);

        using var document = ParseJson(response);
        if (document is null)
            return new TiebaForumListResult([], false, "贴吧列表返回内容无法解析", false);

        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || ReadString(root, "error_code") is not ("" or "0"))
        {
            var failureMessage = root.ValueKind == JsonValueKind.Object
                ? ReadString(root, "error_msg")
                : "";
            return new TiebaForumListResult(
                [], false,
                string.IsNullOrWhiteSpace(failureMessage) ? "贴吧列表接口返回错误" : failureMessage,
                false
            );
        }

        var forums = new List<TiebaForum>();
        if (!root.TryGetProperty("forum_list", out var forumList) || forumList.ValueKind != JsonValueKind.Object)
            return new TiebaForumListResult([], false, "贴吧列表缺少有效的 forum_list", false);
        if (forumList.ValueKind == JsonValueKind.Object)
        {
            foreach (var group in new[] { "non-gconforum", "gconforum" })
            {
                if (!forumList.TryGetProperty(group, out var items))
                    continue;

                if (items.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in items.EnumerateArray())
                        AddForum(forums, item);
                }
                else if (items.ValueKind == JsonValueKind.Object)
                {
                    AddForum(forums, items);
                }
            }
        }

        var hasMore = ReadString(root, "has_more") == "1";
        var errorMessage = ReadString(root, "error_msg");
        return new TiebaForumListResult(forums, hasMore, errorMessage);
    }

    public async Task<TiebaSignResult> SignForumAsync(
        string cookie,
        string fid,
        string kw,
        string tbs,
        CancellationToken cancellationToken
    )
    {
        var bduss = ReadCookieValue(cookie, "BDUSS");
        if (string.IsNullOrWhiteSpace(bduss))
            return new TiebaSignResult("no_bduss", "Cookie 中未找到 BDUSS", null);

        var data = new Dictionary<string, string>(ClientSignData)
        {
            ["BDUSS"] = bduss,
            ["fid"] = fid,
            ["kw"] = kw,
            ["tbs"] = tbs,
            ["timestamp"] = Timestamp(),
        };

        var response = await SendAsync(
            () => SendFormAsync(cookie, SignUrl, data, cancellationToken),
            cancellationToken
        );
        if (response is null)
            return new TiebaSignResult("request_failed", "签到请求失败", null);

        using var document = ParseJson(response);
        if (document is null)
            return new TiebaSignResult("parse_failed", "签到返回内容无法解析", null);

        var root = document.RootElement;
        var errorCode = ReadString(root, "error_code");
        var errorMessage = ReadString(root, "error_msg");
        int? signRank = null;
        if (root.TryGetProperty("user_info", out var userInfo))
            signRank = ReadNullableInt(userInfo, "user_sign_rank");

        return new TiebaSignResult(errorCode, errorMessage, signRank);
    }

    private async Task<string?> SendFormAsync(
        string cookie,
        string url,
        Dictionary<string, string>? data,
        CancellationToken cancellationToken
    )
    {
        var client = httpClientFactory.CreateClient(TiebaClientExtensions.HttpClientName);
        var original = new Uri(url);
        var target = original;

        for (var redirect = 0; redirect <= MaxRedirects; redirect++)
        {
            using var request = new HttpRequestMessage(
                data is null ? HttpMethod.Get : HttpMethod.Post,
                target
            );
            request.Headers.TryAddWithoutValidation("Cookie", NormalizeCookieHeader(cookie));

            if (data is not null)
            {
                var signed = Sign(data);
                request.Content = new FormUrlEncodedContent(signed);
            }

            using var response = await client.SendAsync(request, cancellationToken);

            if (IsRedirect(response.StatusCode) && response.Headers.Location is not null)
            {
                var location = response.Headers.Location.IsAbsoluteUri
                    ? response.Headers.Location
                    : new Uri(target, response.Headers.Location);
                if (
                    location.Scheme != Uri.UriSchemeHttps
                    || !location.IsDefaultPort
                    || !string.IsNullOrEmpty(location.UserInfo)
                    || !string.Equals(location.Host, original.Host, StringComparison.OrdinalIgnoreCase)
                )
                {
                    logger.LogWarning("拒绝贴吧接口的跨主机或不安全跳转");
                    return null;
                }

                logger.LogInformation(
                    "贴吧接口 {url} 返回 {status}，跟随跳转到 {location}",
                    target.GetLeftPart(UriPartial.Path),
                    (int)response.StatusCode,
                    location.GetLeftPart(UriPartial.Path)
                );
                if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther)
                    data = null;
                target = location;
                continue;
            }

            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "贴吧接口 {url} 返回 HTTP {status}",
                    target.GetLeftPart(UriPartial.Path),
                    (int)response.StatusCode
                );
                return null;
            }

            return await response.Content.ReadAsStringAsync(cancellationToken);
        }

        logger.LogWarning("贴吧接口 {url} 跳转次数过多", url);
        return null;
    }

    private static bool IsRedirect(HttpStatusCode statusCode) =>
        statusCode
            is HttpStatusCode.MovedPermanently
                or HttpStatusCode.Found
                or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect
                or HttpStatusCode.PermanentRedirect;

    private async Task<string?> SendAsync(
        Func<Task<string?>> send,
        CancellationToken cancellationToken
    )
    {
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var response = await send();
                if (!string.IsNullOrWhiteSpace(response))
                    return response;
                logger.LogWarning("贴吧接口返回空内容，第 {attempt} 次尝试", attempt);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                logger.LogWarning(e, "贴吧接口请求失败，第 {attempt} 次尝试", attempt);
            }

            if (attempt < MaxAttempts)
                await Task.Delay(
                    TimeSpan.FromMilliseconds(
                        1500 * Math.Pow(2, attempt - 1) + Random.Shared.NextDouble() * 1000
                    ),
                    cancellationToken
                );
        }

        return null;
    }

    /// <summary>参数按键名排序后拼接 "k=v"，再追加固定密钥做 MD5（大写），与上游脚本一致</summary>
    private static Dictionary<string, string> Sign(Dictionary<string, string> data)
    {
        var sb = new StringBuilder();
        foreach (var pair in data.OrderBy(x => x.Key, StringComparer.Ordinal))
            sb.Append(pair.Key).Append('=').Append(pair.Value);

        var sign = Convert.ToHexString(
            MD5.HashData(Encoding.UTF8.GetBytes(sb.Append(SignKey).ToString()))
        );

        var signed = new Dictionary<string, string>(data) { ["sign"] = sign };
        return signed;
    }

    private static void AddForum(List<TiebaForum> forums, JsonElement item)
    {
        var id = ReadString(item, "id");
        var name = ReadString(item, "name");
        if (string.IsNullOrWhiteSpace(id))
            return;

        forums.Add(new TiebaForum(id, name));
    }

    private static JsonDocument? ParseJson(string content)
    {
        try
        {
            return JsonDocument.Parse(content);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string ReadString(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
            return string.Empty;

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? string.Empty,
            JsonValueKind.Number => value.ToString(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => string.Empty,
        };
    }

    private static int ReadInt(JsonElement element, string name)
    {
        var raw = ReadString(element, name);
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : 0;
    }

    private static int? ReadNullableInt(JsonElement element, string name)
    {
        var raw = ReadString(element, name);
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    /// <summary>从 cookie 字符串中读取指定字段</summary>
    public static string ReadCookieValue(string cookie, string name)
    {
        if (string.IsNullOrWhiteSpace(cookie))
            return string.Empty;

        foreach (var item in cookie.Split(';', StringSplitOptions.TrimEntries))
        {
            var separator = item.IndexOf('=');
            if (separator <= 0)
                continue;

            if (item[..separator].Trim() == name)
                return item[(separator + 1)..].Trim();
        }

        return string.Empty;
    }

    private static string NormalizeCookieHeader(string cookie) =>
        string.Join(
            "; ",
            cookie.Split(
                ';',
                StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries
            )
        );

    private static string Timestamp() =>
        DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
}
