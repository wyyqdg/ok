using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Ray.BiliBiliTool.Agent.Tieba;
using Xunit;

namespace Ray.BiliBiliTool.Agent.UnitTests;

public class TiebaQrLoginTests
{
    private static readonly byte[] Png = [137, 80, 78, 71, 13, 10, 26, 10, 0];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_AcceptsJsonAndJsonpAndKeepsTheSessionOnTheServer(bool jsonp)
    {
        using var handler = new StubHandler(request => request.RequestUri!.AbsolutePath == "/v2/api/getqrcode"
            ? Json(jsonp ? "qr_callback({\"errno\":0,\"sign\":\"fixture-channel\"});" : "{\"errno\":0,\"sign\":\"fixture-channel\"}")
            : Image());
        using var session = new TiebaQrLoginSession(new HttpClient(handler));
        var started = DateTimeOffset.UtcNow;

        var code = await session.GenerateAsync(CancellationToken.None);

        Assert.Equal($"data:image/png;base64,{Convert.ToBase64String(Png)}", code.ImageDataUri);
        Assert.InRange(code.ExpiresAt, started.AddMinutes(5), DateTimeOffset.UtcNow.AddMinutes(5));
        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains("tpl=tb", handler.Requests[0].Uri.Query);
        Assert.Contains("sign=fixture-channel", handler.Requests[1].Uri.Query);
        Assert.All(handler.Requests, request => Assert.Equal("https://passport.baidu.com", request.Uri.GetLeftPart(UriPartial.Authority)));
    }

    [Theory]
    [InlineData("{\"errno\":1}", TiebaQrLoginStatus.Waiting)]
    [InlineData("({\"errno\":\"1\"})", TiebaQrLoginStatus.Waiting)]
    [InlineData("{\"errno\":0,\"channel_v\":\"{\\\"status\\\":1,\\\"v\\\":\\\"not-yet-confirmed\\\"}\"}", TiebaQrLoginStatus.Scanned)]
    [InlineData("{\"errno\":0,\"channel_v\":{\"status\":1}}", TiebaQrLoginStatus.Scanned)]
    [InlineData("{\"errno\":0,\"channel_v\":{\"status\":2}}", TiebaQrLoginStatus.Canceled)]
    [InlineData("{\"errno\":0,\"channel_v\":{\"status\":0}}", TiebaQrLoginStatus.Failed)]
    [InlineData("{\"errno\":0,\"channel_v\":{\"status\":9}}", TiebaQrLoginStatus.Failed)]
    [InlineData("{\"errno\":9}", TiebaQrLoginStatus.Failed)]
    public async Task Poll_RequiresPhoneConfirmationBeforeExchangingCredentials(string json, TiebaQrLoginStatus expected)
    {
        using var handler = HandlerWithPoll(json);
        using var session = new TiebaQrLoginSession(new HttpClient(handler));
        await session.GenerateAsync(CancellationToken.None);

        var result = await session.PollAsync(CancellationToken.None);

        Assert.Equal(expected, result.Status);
        Assert.Null(result.Cookie);
        Assert.Equal(3, handler.Requests.Count);
        Assert.DoesNotContain(handler.Requests, request => request.Uri.AbsolutePath.EndsWith("qrbdusslogin"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfirmedLogin_ExchangesTheTemporaryTicketForRealCredentials(bool bodyCredentials)
    {
        using var handler = HandlerWithPoll(
            "cb({\"errno\":0,\"channel_v\":\"{\\\"status\\\":0,\\\"v\\\":\\\"fixture-ticket\\\"}\"})",
            () =>
            {
                var response = Json(bodyCredentials
                    ? "{\"errInfo\":{\"no\":\"0\"},\"code\":\"110000\",\"data\":{\"session\":{\"bduss\":\"fixture-persistent\",\"ptoken\":\"fixture-ptoken\",\"stoken\":\"fixture-stoken\"}}}"
                    : "({\"errInfo\":{\"no\":0},\"code\":\"110000\",\"data\":{}})");
                if (!bodyCredentials)
                    response.Headers.TryAddWithoutValidation("Set-Cookie", new[]
                    {
                        "BDUSS=fixture-persistent; Domain=.baidu.com; Path=/; Secure; HttpOnly",
                        "PTOKEN=fixture-ptoken; Domain=.baidu.com; Path=/; Secure; HttpOnly",
                        "STOKEN=fixture-stoken; Domain=.baidu.com; Path=/; Secure; HttpOnly",
                        "passport-only=not-for-tieba; Path=/; Secure",
                    });
                return response;
            });
        using var session = new TiebaQrLoginSession(new HttpClient(handler));
        await session.GenerateAsync(CancellationToken.None);

        var result = await session.PollAsync(CancellationToken.None);

        Assert.Equal(TiebaQrLoginStatus.Success, result.Status);
        Assert.Equal("fixture-persistent", TiebaApi.ReadCookieValue(result.Cookie!, "BDUSS"));
        Assert.Equal("fixture-ptoken", TiebaApi.ReadCookieValue(result.Cookie!, "PTOKEN"));
        Assert.Equal("fixture-stoken", TiebaApi.ReadCookieValue(result.Cookie!, "STOKEN"));
        Assert.DoesNotContain("fixture-ticket", result.Cookie);
        Assert.DoesNotContain("passport-only", result.Cookie);
        Assert.DoesNotContain("fixture-persistent", result.ToString());
        Assert.Equal(4, handler.Requests.Count);
        var exchange = handler.Requests.Last();
        Assert.Equal("/v3/login/main/qrbdusslogin", exchange.Uri.AbsolutePath);
        Assert.Contains("bduss=fixture-ticket", exchange.Uri.Query);
        Assert.Contains("tpl=tb", exchange.Uri.Query);
        await Assert.ThrowsAsync<TiebaQrLoginException>(() => session.PollAsync(CancellationToken.None));
        Assert.Equal(4, handler.Requests.Count);
    }

    [Theory]
    [InlineData("{\"errInfo\":{\"no\":310005},\"data\":{\"session\":{\"bduss\":\"must-not-save\"}}}")]
    [InlineData("{\"errInfo\":{\"no\":0},\"data\":{}}")]
    public async Task LoginFailure_DoesNotSaveAnUnconfirmedTicketOrAnErrorResponse(string loginJson)
    {
        using var handler = HandlerWithPoll("{\"errno\":0,\"channel_v\":{\"status\":0,\"v\":\"fixture-ticket\"}}", () => Json(loginJson));
        using var session = new TiebaQrLoginSession(new HttpClient(handler));
        await session.GenerateAsync(CancellationToken.None);

        var result = await session.PollAsync(CancellationToken.None);

        Assert.Equal(TiebaQrLoginStatus.Failed, result.Status);
        Assert.Null(result.Cookie);
        Assert.DoesNotContain("fixture-ticket", result.Message);
        Assert.DoesNotContain("must-not-save", result.Message);
    }

    [Fact]
    public async Task ExpiredSession_DoesNotSendMoreRequests()
    {
        var clock = new TestClock();
        using var handler = HandlerWithPoll("{\"errno\":1}");
        using var session = new TiebaQrLoginSession(new HttpClient(handler), clock);
        await session.GenerateAsync(CancellationToken.None);
        clock.Now = clock.Now.AddMinutes(5);

        var result = await session.PollAsync(CancellationToken.None);

        Assert.Equal(TiebaQrLoginStatus.Expired, result.Status);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Sessions_SharingATransportDoNotShareLoginCookies()
    {
        var generation = 0;
        using var handler = new StubHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/v2/api/getqrcode")
            {
                var response = Json("{\"errno\":0,\"sign\":\"fixture-channel\"}");
                response.Headers.TryAddWithoutValidation("Set-Cookie", $"BAIDUID=fixture-{++generation}; Domain=.baidu.com; Path=/");
                return response;
            }
            if (request.RequestUri.AbsolutePath == "/v2/api/qrcode")
                return Image();
            return Json("{\"errno\":1}");
        });
        var factory = new TiebaQrLoginSessionFactory(new ClientFactory(handler));
        using var first = factory.Create();
        using var second = factory.Create();
        await first.GenerateAsync(CancellationToken.None);
        await second.GenerateAsync(CancellationToken.None);

        await first.PollAsync(CancellationToken.None);
        await second.PollAsync(CancellationToken.None);

        Assert.Null(handler.Requests[0].Cookie);
        Assert.Null(handler.Requests[2].Cookie);
        Assert.Equal("BAIDUID=fixture-1", handler.Requests[4].Cookie);
        Assert.Equal("BAIDUID=fixture-2", handler.Requests[5].Cookie);
    }

    [Fact]
    public async Task Cancel_InterruptsTheLongPoll()
    {
        using var handler = HandlerWithPoll("{\"errno\":1}");
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.PollOverride = async token =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Json("{\"errno\":1}");
        };
        using var session = new TiebaQrLoginSession(new HttpClient(handler));
        await session.GenerateAsync(CancellationToken.None);
        using var cancellation = new CancellationTokenSource();
        var polling = session.PollAsync(cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => polling);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Theory]
    [InlineData("<html>login challenge</html>")]
    [InlineData("invalid_callback(fixture-channel)")]
    [InlineData("{\"errno\":0}")]
    [InlineData("{\"errno\":1,\"sign\":\"fixture-channel\"}")]
    public async Task InvalidGenerationResponse_ReturnsAnActionableMessageWithoutLeakingTheResponse(string json)
    {
        using var handler = new StubHandler(_ => Json(json));
        using var session = new TiebaQrLoginSession(new HttpClient(handler));

        var error = await Assert.ThrowsAsync<TiebaQrLoginException>(() => session.GenerateAsync(CancellationToken.None));

        Assert.Contains("二维码", error.Message);
        Assert.DoesNotContain("fixture-channel", error.Message);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task UnexpectedImage_IsNotRenderedAsAQRCode()
    {
        using var handler = new StubHandler(request => request.RequestUri!.AbsolutePath == "/v2/api/getqrcode"
            ? Json("{\"errno\":0,\"sign\":\"fixture-channel\"}")
            : Json("<html>verification required</html>"));
        using var session = new TiebaQrLoginSession(new HttpClient(handler));

        await Assert.ThrowsAsync<TiebaQrLoginException>(() => session.GenerateAsync(CancellationToken.None));
    }

    [Fact]
    public async Task NetworkErrors_DoNotExposeRequestUrisOrCredentials()
    {
        using var handler = new StubHandler(_ => throw new HttpRequestException("https://passport.baidu.com/?bduss=fixture-private"));
        using var session = new TiebaQrLoginSession(new HttpClient(handler));

        var error = await Assert.ThrowsAsync<TiebaQrLoginException>(() => session.GenerateAsync(CancellationToken.None));

        Assert.DoesNotContain("fixture-private", error.ToString());
        Assert.Null(error.InnerException);
    }

    private static StubHandler HandlerWithPoll(string pollJson, Func<HttpResponseMessage>? exchange = null) =>
        new(request => request.RequestUri!.AbsolutePath switch
        {
            "/v2/api/getqrcode" => Json("{\"errno\":0,\"sign\":\"fixture-channel\"}"),
            "/v2/api/qrcode" => Image(),
            "/channel/unicast" => Json(pollJson),
            "/v3/login/main/qrbdusslogin" => exchange?.Invoke() ?? throw new InvalidOperationException("Unexpected credential exchange"),
            _ => throw new InvalidOperationException("Unexpected login endpoint"),
        });

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };

    private static HttpResponseMessage Image() => new(HttpStatusCode.OK) { Content = new ByteArrayContent(Png) };

    private sealed record RecordedRequest(Uri Uri, string? Cookie);

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<RecordedRequest> Requests { get; } = [];
        public Func<CancellationToken, Task<HttpResponseMessage>>? PollOverride { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new(request.RequestUri!, request.Headers.TryGetValues("Cookie", out var cookies) ? string.Join("; ", cookies) : null));
            return request.RequestUri!.AbsolutePath == "/channel/unicast" && PollOverride is not null
                ? PollOverride(cancellationToken)
                : Task.FromResult(respond(request));
        }
    }

    private sealed class ClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            Assert.Equal(TiebaClientExtensions.QrLoginClientName, name);
            return new HttpClient(handler, disposeHandler: false);
        }
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 29, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
