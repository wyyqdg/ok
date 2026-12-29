using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.LiveApi;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain.Exceptions;

namespace Ray.BiliBiliTool.DomainService.UnitTests;

public class LiveCookieEnhancementTests
{
    [Fact]
    public async Task LiveHeaders_AreParsedAsSetCookieWithoutCopyingAttributesIntoTheAccount()
    {
        var reads = 0;
        var cookie = EnhancementTest.Cookie();
        var service = Service(EnhancementTest.Api<ILiveApi>((method, _) =>
        {
            if (method == nameof(ILiveApi.GetLiveHome))
                return Task.FromResult(Response("LIVE_BUVID=synthetic-live-device; Path=/; Domain=.bilibili.com; HttpOnly; SameSite=None"));
            Assert.Equal(nameof(ILiveApi.GetFansMedalPanel), method);
            reads++;
            return Task.FromResult(new BiliApiResponse<FansMedalPanelResponse> { Code = 0, Data = new() });
        }));
        await service.LikeFansMedalLive(cookie);
        Assert.Equal("synthetic-live-device", cookie.LiveBuvid);
        Assert.Equal("123", cookie.UserId);
        Assert.False(cookie.CookieItemDictionary.ContainsKey("Path"));
        Assert.False(cookie.CookieItemDictionary.ContainsKey("Domain"));
        Assert.False(cookie.CookieItemDictionary.ContainsKey("SameSite"));
        Assert.Equal(1, reads);
    }

    [Theory]
    [InlineData("unrelated=device; Path=/")]
    [InlineData("DedeUserID=456; Path=/")]
    public async Task MissingOrMismatchedLiveDevice_CannotPretendThatCookieSetupSucceeded(string header)
    {
        var cookie = EnhancementTest.Cookie();
        var before = cookie.CookieStr;
        var service = Service(EnhancementTest.Api<ILiveApi>((method, _) =>
        {
            Assert.Equal(nameof(ILiveApi.GetLiveHome), method);
            return Task.FromResult(Response(header));
        }));
        await Assert.ThrowsAsync<BiliBusinessException>(() => service.LikeFansMedalLive(cookie));
        Assert.Equal(before, cookie.CookieStr);
    }

    [Fact]
    public async Task DisabledInteraction_DoesNotEvenRefreshLiveCookies()
    {
        await Service(EnhancementTest.Api<ILiveApi>((_, _) => throw new InvalidOperationException()),
            new LiveFansMedalTaskOptions { EnableLike = false }).LikeFansMedalLive(EnhancementTest.Cookie());
    }

    [Fact]
    public async Task Cancellation_IsNotHiddenByLiveCookiePreflight()
    {
        using var cancellation = new CancellationTokenSource();
        var service = Service(EnhancementTest.Api<ILiveApi>((method, arguments) =>
        {
            Assert.Equal(nameof(ILiveApi.GetLiveHome), method);
            Assert.Equal(cancellation.Token, Assert.IsType<CancellationToken>(arguments[^1]));
            cancellation.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(cancellation.Token);
        }));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.LikeFansMedalLive(EnhancementTest.Cookie(), cancellation.Token));
    }

    private static HttpResponseMessage Response(string cookie)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"code":0}""") };
        response.Headers.TryAddWithoutValidation("Set-Cookie", cookie);
        return response;
    }

    private static LiveDomainService Service(ILiveApi api, LiveFansMedalTaskOptions? options = null) => new(
        NullLogger<LiveDomainService>.Instance, api, null!, null!,
        EnhancementTest.Options(new DailyTaskOptions()), EnhancementTest.Options(new LiveLotteryTaskOptions()),
        EnhancementTest.Options(options ?? new LiveFansMedalTaskOptions { EnableLike = true, LikeNumber = 1 }),
        EnhancementTest.Options(new SecurityOptions()), EnhancementTest.Options(new Silver2CoinTaskOptions()));
}
