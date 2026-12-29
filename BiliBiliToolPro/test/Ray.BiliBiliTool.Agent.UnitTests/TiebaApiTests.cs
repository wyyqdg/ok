using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Ray.BiliBiliTool.Agent.Tieba;
using Xunit;

namespace Ray.BiliBiliTool.Agent.UnitTests;

public class TiebaApiTests
{
    private const string Cookie = "BDUSS=synthetic; other=fixture";

    [Theory]
    [InlineData("tbs", "{\"is_login\":1,\"tbs\":\"fixture\"}")]
    [InlineData("forums", "{\"error_code\":\"0\",\"forum_list\":{},\"has_more\":\"0\"}")]
    [InlineData("sign", "{\"error_code\":\"0\"}")]
    [InlineData("user", "{\"userName\":\"fixture\"}")]
    public async Task Requests_SendCookiesOnlyOverHttps(string operation, string json)
    {
        using var handler = new RecordingHandler(_ => Json(json));
        using var client = new HttpClient(handler);
        var api = Create(client);

        await Invoke(api, operation);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(Uri.UriSchemeHttps, request.Uri.Scheme);
        Assert.Equal(Cookie, request.Cookie);
    }

    [Theory]
    [InlineData("https://untrusted.invalid/collect")]
    [InlineData("http://tieba.baidu.com/collect")]
    [InlineData("https://c.tieba.baidu.com/collect")]
    [InlineData("https://tieba.baidu.com:8443/collect")]
    [InlineData("https://user@tieba.baidu.com/collect")]
    public async Task Redirects_RejectCrossHostDowngradeNonDefaultPortAndUserInfo(string location)
    {
        using var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.Found)
        {
            Headers = { Location = new Uri(location) },
        });
        using var client = new HttpClient(handler);

        var result = await Create(client).GetTbsAsync(Cookie, CancellationToken.None);

        Assert.False(result.IsLoggedIn);
        Assert.NotEmpty(handler.Requests);
        Assert.All(handler.Requests, request =>
        {
            Assert.Equal("https://tieba.baidu.com/dc/common/tbs", request.Uri.AbsoluteUri);
            Assert.Equal(Cookie, request.Cookie);
        });
    }

    [Theory]
    [InlineData(301, true)]
    [InlineData(302, true)]
    [InlineData(303, true)]
    [InlineData(307, false)]
    [InlineData(308, false)]
    public async Task SameHostHttpsRedirect_UsesCorrectMethod(int status, bool changesToGet)
    {
        using var handler = new RecordingHandler(request => request.RequestUri!.AbsolutePath == "/c/c/forum/sign"
            ? new HttpResponseMessage((HttpStatusCode)status)
            {
                Headers = { Location = new Uri("/after-redirect", UriKind.Relative) },
            }
            : Json("{\"error_code\":\"0\"}"));
        using var client = new HttpClient(handler);

        var result = await Create(client).SignForumAsync(Cookie, "1", "fixture", "fixture", CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(HttpMethod.Post, handler.Requests[0].Method);
        Assert.Contains("BDUSS=synthetic", handler.Requests[0].Body);
        Assert.Equal(changesToGet ? HttpMethod.Get : HttpMethod.Post, handler.Requests[1].Method);
        Assert.Equal("https://c.tieba.baidu.com/after-redirect", handler.Requests[1].Uri.AbsoluteUri);
        Assert.Equal(changesToGet, string.IsNullOrEmpty(handler.Requests[1].Body));
    }

    [Theory]
    [InlineData("not JSON")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"error_code\":\"1\",\"error_msg\":\"fixture failure\"}")]
    public async Task ForumList_InvalidOrRejectedResponse_IsNotAnEmptySuccessfulPage(string json)
    {
        using var handler = new RecordingHandler(_ => Json(json));
        using var client = new HttpClient(handler);

        var result = await Create(client).GetFavoriteForumsAsync(Cookie, 2, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.NotEmpty(result.ErrorMessage);
    }

    [Theory]
    [InlineData("{\"forum_list\":{},\"has_more\":\"0\"}")]
    [InlineData("{\"error_code\":0,\"forum_list\":{},\"has_more\":\"0\"}")]
    public async Task ForumList_ValidEmptyPageDoesNotRequireAnOptionalSuccessCode(string json)
    {
        using var handler = new RecordingHandler(_ => Json(json));
        using var client = new HttpClient(handler);

        var result = await Create(client).GetFavoriteForumsAsync(Cookie, 1, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.False(result.HasMore);
        Assert.Empty(result.Forums);
    }

    private static TiebaApi Create(HttpClient client) =>
        new(new ClientFactory(client), NullLogger<TiebaApi>.Instance);

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json) };

    private static async Task Invoke(TiebaApi api, string operation)
    {
        switch (operation)
        {
            case "tbs": await api.GetTbsAsync(Cookie, CancellationToken.None); break;
            case "forums": await api.GetFavoriteForumsAsync(Cookie, 1, CancellationToken.None); break;
            case "sign": await api.SignForumAsync(Cookie, "1", "fixture", "fixture", CancellationToken.None); break;
            case "user": await api.GetLoginUserNameAsync(Cookie, CancellationToken.None); break;
            default: throw new ArgumentOutOfRangeException(nameof(operation));
        }
    }

    private sealed class ClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed record RecordedRequest(Uri Uri, HttpMethod Method, string Cookie, string Body);

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<RecordedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new RecordedRequest(
                request.RequestUri!,
                request.Method,
                string.Join("; ", request.Headers.GetValues("Cookie")),
                request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken)
            ));
            return respond(request);
        }
    }
}
