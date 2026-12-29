using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.Enhancements;
using Ray.BiliBiliTool.Domain.Exceptions;
using Ray.BiliBiliTool.DomainService.Enhancements;
using Xunit;

namespace Ray.BiliBiliTool.DomainService.UnitTests;

public class TvEnhancementLoginTests
{
    [Theory]
    [InlineData(86101, TvLoginState.Waiting)]
    [InlineData(86039, TvLoginState.Waiting)]
    [InlineData(86090, TvLoginState.Scanned)]
    [InlineData(86038, TvLoginState.Expired)]
    public async Task Poll_MapsDocumentedStatesWithoutSavingCredentials(int code, TvLoginState expected)
    {
        using var session = new TvLoginSession(Api(new() { Code = code }), "123");
        await session.GenerateAsync(CancellationToken.None);
        Assert.NotEmpty(session.QrImageBase64!);
        Assert.Equal(expected, await session.PollAsync(CancellationToken.None));
        Assert.Null(session.Credential);
    }

    [Fact]
    public async Task Success_IsBoundToUidAndKeepsOnlyAnExpiringToken()
    {
        var clock = new EnhancementClock();
        using var session = new TvLoginSession(Api(new() { Code = 0, Data = new() { mid = 123, access_token = "synthetic-tv-token", expires_in = 600 } }), "123", clock);
        await session.GenerateAsync(CancellationToken.None);
        Assert.Equal(TvLoginState.Success, await session.PollAsync(CancellationToken.None));
        Assert.Equal("123", session.Credential!.UserId);
        Assert.Equal("synthetic-tv-token", session.Credential.AccessKey);
        Assert.Equal(clock.Now.AddSeconds(600), session.Credential.ExpiresAt);
        Assert.Null(session.QrImageBase64);
        Assert.Equal(TvLoginState.Success, await session.PollAsync(CancellationToken.None));
        Assert.DoesNotContain("synthetic-tv-token", session.Credential.ToString());
    }

    [Theory]
    [InlineData("root")]
    [InlineData("nested")]
    [InlineData("cookie")]
    [InlineData("missing")]
    public async Task IdentityMismatchOrMissingUid_CannotOverwriteSelectedAuthorization(string field)
    {
        var data = new PassportTvPollData { mid = 123, access_token = "synthetic-tv-token" };
        if (field == "root") data.mid = 456;
        if (field == "nested") data.token_info = new() { mid = 456 };
        if (field == "cookie") data.cookie_info = new() { cookies = [new() { name = "DedeUserID", value = "456" }] };
        if (field == "missing") data.mid = 0;
        using var session = new TvLoginSession(Api(new() { Code = 0, Data = data }), "123");
        await session.GenerateAsync(CancellationToken.None);
        var error = await Assert.ThrowsAsync<BiliBusinessException>(() => session.PollAsync(CancellationToken.None));
        Assert.DoesNotContain("synthetic-tv-token", error.Message);
        Assert.Null(session.Credential);
    }

    [Theory]
    [InlineData("http://passport.bilibili.com/qrcode")]
    [InlineData("https://bilibili.com.evil.test/qrcode")]
    [InlineData("https://user@passport.bilibili.com/qrcode")]
    [InlineData("https://passport.bilibili.com:8080/qrcode")]
    public async Task UntrustedQrDestination_IsNeverRendered(string url)
    {
        using var session = new TvLoginSession(Api(new() { Code = 86101 }, url), "123");
        await Assert.ThrowsAsync<BiliBusinessException>(() => session.GenerateAsync(CancellationToken.None));
        Assert.Null(session.QrImageBase64);
    }

    [Fact]
    public async Task ExpiredQr_DoesNotKeepPollingTheServer()
    {
        var clock = new EnhancementClock();
        int pollCalls = 0;
        using var session = new TvLoginSession(Api(new() { Code = 86101 }, onPoll: () => pollCalls++), "123", clock);
        await session.GenerateAsync(CancellationToken.None);
        clock.Now = clock.Now.AddMinutes(3);
        Assert.Equal(TvLoginState.Expired, await session.PollAsync(CancellationToken.None));
        Assert.Equal(0, pollCalls);
    }

    [Fact]
    public async Task DisposedSession_DropsALateNetworkResponse()
    {
        var pending = new TaskCompletionSource<BiliApiResponse<PassportTvQrCodeData>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var api = EnhancementTest.Api<ITvPassportApi>((_, _) => pending.Task);
        var session = new TvLoginSession(api, "123");
        var generating = session.GenerateAsync(CancellationToken.None);
        session.Dispose();
        pending.SetResult(new() { Code = 0, Data = new() { url = "https://passport.bilibili.com/qrcode", auth_code = "synthetic-auth" } });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => generating);
        Assert.Null(session.QrImageBase64);
        Assert.Null(session.Credential);
    }

    [Fact]
    public async Task NetworkErrors_CannotExposeRequestTokens()
    {
        var api = EnhancementTest.Api<ITvPassportApi>((_, _) => throw new HttpRequestException("synthetic-tv-token"));
        using var session = new TvLoginSession(api, "123");
        var error = await Assert.ThrowsAsync<BiliBusinessException>(() => session.GenerateAsync(CancellationToken.None));
        Assert.DoesNotContain("synthetic-tv-token", error.ToString());
    }

    private static ITvPassportApi Api(BiliApiResponse<PassportTvPollData> response,
        string url = "https://passport.bilibili.com/qrcode", Action? onPoll = null) =>
        EnhancementTest.Api<ITvPassportApi>((method, _) =>
        {
            if (method == nameof(ITvPassportApi.GenerateAsync))
                return Task.FromResult(new BiliApiResponse<PassportTvQrCodeData> { Code = 0, Data = new() { url = url, auth_code = "synthetic-auth" } });
            onPoll?.Invoke();
            return Task.FromResult(response);
        });
}
