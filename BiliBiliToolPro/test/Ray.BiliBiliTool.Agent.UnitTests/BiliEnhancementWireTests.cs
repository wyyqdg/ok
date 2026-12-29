using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Net;
using System.Text;
using Ray.BiliBiliTool.Agent.Enhancements;
using Refit;
using Ray.BiliBiliTool.Agent.HttpClientDelegatingHandlers;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Xunit;

namespace Ray.BiliBiliTool.Agent.UnitTests;

public class BiliEnhancementWireTests
{
    [Fact]
    public async Task TvLogin_UsesFormFieldsAndDoesNotPutTheAuthCodeInTheUrl()
    {
        using var handler = new CaptureHandler("{\"code\":86101}");
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://passport.bilibili.com") };
        var api = RestService.For<ITvPassportApi>(client);
        await api.PollAsync(new("synthetic-local-id", "synthetic-auth") { ts = 123, sign = "synthetic-sign" }, "synthetic-local-id");
        Assert.Equal("/x/passport-tv-login/qrcode/poll", handler.Uri!.AbsolutePath);
        Assert.Empty(handler.Uri.Query);
        Assert.Equal("synthetic-auth", handler.Form["auth_code"]);
        Assert.Equal("synthetic-sign", handler.Form["sign"]);
        Assert.Equal("application/x-www-form-urlencoded", handler.ContentType);
        Assert.Equal("synthetic-local-id", handler.Buvid);
    }

    [Fact]
    public async Task EpisodeRequests_UseDedicatedHostHeadersAndServerTaskFields()
    {
        using var handler = new CaptureHandler("{\"code\":0}");
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://api.bilibili.com") };
        var api = RestService.For<IEnhancedVipApi>(client);
        var request = new CompleteOgvWatchRequest(900, "synthetic-task-token", "synthetic-csrf")
        {
            access_key = "synthetic-tv-token", timestamp = 123, task_sign = "synthetic-task-sign", sign = "synthetic-app-sign",
        };
        await api.CompleteAsync(request, "SESSDATA=synthetic-session", "synthetic-buvid", "123");
        Assert.Equal("/pgc/activity/deliver/task/complete", handler.Uri!.AbsolutePath);
        Assert.Empty(handler.Uri.Query);
        Assert.Equal("900", handler.Form["task_id"]);
        Assert.Equal("synthetic-task-token", handler.Form["token"]);
        Assert.Equal(request.access_key, handler.Form["access_key"]);
        Assert.Equal("123", handler.UserId);
        Assert.Equal("synthetic-buvid", handler.Buvid);
        Assert.Equal("SESSDATA=synthetic-session", handler.Cookie);
    }

    [Fact]
    public async Task FavoriteWrite_AddsOnlyToTheSpecifiedFolderAndNeverRemovesAnyResources()
    {
        using var handler = new CaptureHandler("{\"code\":0}");
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://api.bilibili.com") };
        var api = RestService.For<IFavoriteCollectionApi>(client);
        await api.AddAsync(new(123, 999, "synthetic-csrf"), "SESSDATA=synthetic-session");
        Assert.Equal("/x/v3/fav/resource/deal", handler.Uri!.AbsolutePath);
        Assert.Equal("123", handler.Form["rid"]);
        Assert.Equal("999", handler.Form["add_media_ids"]);
        Assert.Equal("", handler.Form["del_media_ids"]);
        Assert.Equal("2", handler.Form["type"]);
        Assert.Equal("synthetic-csrf", handler.Form["csrf"]);
    }

    [Fact]
    public async Task Sharing_UsesADynamicVideoRefererWithoutExposingTheCookieInTheUrl()
    {
        using var handler = new CaptureHandler("{\"code\":0}");
        using var normalizer = new FormUrlEncodedKeyNormalizingDelegatingHandler { InnerHandler = handler };
        using var client = new HttpClient(normalizer) { BaseAddress = new Uri("https://api.bilibili.com") };
        var api = RestService.For<IApiApi>(client);
        await api.ShareVideo(new(123, "synthetic-csrf"), "SESSDATA=synthetic-session",
            "https://www.bilibili.com/video/BVsynthetic/");
        Assert.Equal("/x/web-interface/share/add", handler.Uri!.AbsolutePath);
        Assert.Empty(handler.Uri.Query);
        Assert.Equal("https://www.bilibili.com/video/BVsynthetic/", handler.Referer);
        Assert.Equal("123", handler.Form["aid"]);
        Assert.Equal("synthetic-csrf", handler.Form["csrf"]);
        Assert.False(handler.Form.ContainsKey("Aid"));
        Assert.Equal("SESSDATA=synthetic-session", handler.Cookie);
    }

    private sealed class CaptureHandler(string response) : HttpMessageHandler
    {
        public Uri? Uri { get; private set; }
        public Dictionary<string, string> Form { get; } = [];
        public string? ContentType { get; private set; }
        public string? Buvid { get; private set; }
        public string? UserId { get; private set; }
        public string? Cookie { get; private set; }
        public string? Referer { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri = request.RequestUri;
            Referer = request.Headers.Referrer?.ToString();
            ContentType = request.Content?.Headers.ContentType?.MediaType;
            Buvid = request.Headers.TryGetValues("buvid", out var buvid) ? buvid.Single() : null;
            UserId = request.Headers.TryGetValues("x-bili-mid", out var userId) ? userId.Single() : null;
            Cookie = request.Headers.TryGetValues("Cookie", out var cookie) ? cookie.Single() : null;
            foreach (var part in (await request.Content!.ReadAsStringAsync(cancellationToken)).Split('&'))
            {
                var pair = part.Split('=', 2);
                Form[System.Uri.UnescapeDataString(pair[0].Replace('+', ' '))] = pair.Length > 1 ? System.Uri.UnescapeDataString(pair[1].Replace('+', ' ')) : "";
            }
            return new(HttpStatusCode.OK) { Content = new StringContent(response, Encoding.UTF8, "application/json") };
        }
    }
}
