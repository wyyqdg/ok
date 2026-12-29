using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Ray.BiliBiliTool.Config.Options;

namespace Ray.BiliBiliTool.DomainService.UnitTests;

public class DeviceCookieEnhancementTests
{
    [Fact]
    public async Task ExistingEnrolledDevice_RemainsStableWithoutFingerprintRequests()
    {
        var cookie = EnhancementTest.Cookie();
        cookie.CookieItemDictionary["_uuid"] = "synthetic-stable-device";
        var before = cookie.CookieStr;
        var service = Service(EnhancementTest.Api<IHomeApi>((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))),
            EnhancementTest.Api<IGaiaApi>((_, _) => throw new InvalidOperationException("Fingerprint must remain stable")));
        await service.SetCookieAsync(cookie, default);
        Assert.Equal(before, cookie.CookieStr);
    }

    [Fact]
    public async Task MissingEnrollment_IsReportedOnceWithoutSendingAccountCredentialsToTheReport()
    {
        var reports = 0;
        var cookie = EnhancementTest.Cookie();
        var service = Service(EnhancementTest.Api<IHomeApi>((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))),
            EnhancementTest.Api<IGaiaApi>((method, arguments) =>
            {
                Assert.Equal(nameof(IGaiaApi.ReportDeviceFingerprint), method);
                Assert.DoesNotContain("SESSDATA", Assert.IsType<string>(arguments[0]));
                Assert.DoesNotContain("bili_jct", Assert.IsType<string>(arguments[0]));
                reports++;
                return Task.FromResult(new BiliApiResponse<object> { Code = 0 });
            }));
        await service.SetCookieAsync(cookie, default);
        var uuid = cookie.CookieItemDictionary["_uuid"];
        await service.SetCookieAsync(cookie, default);
        Assert.Equal(1, reports);
        Assert.Equal(uuid, cookie.CookieItemDictionary["_uuid"]);
    }

    [Fact]
    public async Task RejectedFingerprintRefresh_DoesNotReplaceExistingDeviceCookies()
    {
        var cookie = EnhancementTest.Cookie();
        cookie.CookieItemDictionary.Remove("buvid3");
        cookie.CookieItemDictionary["buvid4"] = "synthetic-old-four";
        var service = Service(EnhancementTest.Api<IHomeApi>((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))),
            EnhancementTest.Api<IGaiaApi>((method, _) =>
            {
                Assert.Equal(nameof(IGaiaApi.GetDeviceFingerprint), method);
                return Task.FromResult(new BiliApiResponse<DeviceFingerprintResponse>
                {
                    Code = -400, Data = new() { B_3 = "must-not-use", B_4 = "must-not-use" },
                });
            }));
        await service.SetCookieAsync(cookie, default);
        Assert.False(cookie.CookieItemDictionary.ContainsKey("buvid3"));
        Assert.Equal("synthetic-old-four", cookie.CookieItemDictionary["buvid4"]);
    }

    [Fact]
    public async Task PinnedDevices_AreAppliedWithoutRequestingNewFingerprints()
    {
        var cookie = EnhancementTest.Cookie();
        var service = Service(EnhancementTest.Api<IHomeApi>((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))),
            EnhancementTest.Api<IGaiaApi>((_, _) => throw new InvalidOperationException()),
            device: new() { Buvid3 = "pinned-three", Buvid4 = "pinned-four", BNut = "pinned-nut" });
        await service.SetCookieAsync(cookie, default);
        Assert.Equal("pinned-three", cookie.Buvid);
        Assert.Equal("pinned-four", cookie.CookieItemDictionary["buvid4"]);
        Assert.Equal("pinned-nut", cookie.CookieItemDictionary["b_nut"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HomepageFailure_NeverLogsCookiesOrAnExceptionPayload(bool transportError)
    {
        var logger = new EnhancementLogger<LoginDomainService>();
        var cookie = EnhancementTest.Cookie();
        var before = cookie.CookieStr;
        var service = Service(EnhancementTest.Api<IHomeApi>((_, _) =>
        {
            if (transportError) throw new HttpRequestException("synthetic-private-cookie-value");
            var response = new HttpResponseMessage(HttpStatusCode.BadGateway)
            {
                RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://www.bilibili.com"),
                Content = new StringContent("synthetic-private-cookie-value"),
            };
            response.RequestMessage.Headers.Add("Cookie", "SESSDATA=synthetic-private-cookie-value");
            return Task.FromResult(response);
        }), EnhancementTest.Api<IGaiaApi>((_, _) => throw new InvalidOperationException()), logger);
        await service.SetCookieAsync(cookie, default);
        Assert.Equal(before, cookie.CookieStr);
        Assert.DoesNotContain(logger.Messages, message => message.Contains("synthetic-private-cookie-value"));
    }

    [Fact]
    public async Task Cancellation_IsPassedToHttpAndIsNotConvertedToSuccessfulRefresh()
    {
        using var cancellation = new CancellationTokenSource();
        var service = Service(EnhancementTest.Api<IHomeApi>((_, arguments) =>
        {
            Assert.Equal(cancellation.Token, Assert.IsType<CancellationToken>(arguments[^1]));
            cancellation.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(cancellation.Token);
        }), EnhancementTest.Api<IGaiaApi>((_, _) => throw new InvalidOperationException()));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.SetCookieAsync(EnhancementTest.Cookie(), cancellation.Token));
    }

    private static LoginDomainService Service(IHomeApi home, IGaiaApi gaia,
        EnhancementLogger<LoginDomainService>? logger = null, DeviceCookieOptions? device = null) => new(
        logger ?? new EnhancementLogger<LoginDomainService>(), null!, null!, null!, null!, null!,
        home, gaia, new ConfigurationBuilder().Build(), null!, null!, null!, Options.Create(device ?? new()));
}
