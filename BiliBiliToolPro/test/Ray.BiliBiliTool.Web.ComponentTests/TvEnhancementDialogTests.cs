using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.Enhancements;
using Ray.BiliBiliTool.DomainService.Enhancements;
using Ray.BiliBiliTool.Web.Components.Pages.BiliAccount;
using Ray.BiliBiliTool.Web.Services.Pages.BiliAccount;
using Xunit;

namespace Ray.BiliBiliTool.Web.ComponentTests;

public class TvEnhancementDialogTests : ComponentTestBase
{
    private readonly FakePassport _passport = new();
    private readonly FakeAuthorization _authorization = new();
    private readonly FakeDelay _delay = new();

    public TvEnhancementDialogTests()
    {
        Services.AddMudServices();
        Services.AddSingleton<ITvLoginSessionFactory>(new TvLoginSessionFactory(_passport));
        Services.AddSingleton<ITvAuthorizationWorkflow>(_authorization);
        Services.AddSingleton<IEnhancementDelay>(_delay);
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [Fact]
    public async Task Waiting_ShowsQrAndSelectedUidWithoutExposingSessionCredentials()
    {
        var (provider, dialog) = await OpenAsync();
        provider.WaitForAssertion(() => Assert.Contains("等待扫描", provider.Markup));
        Assert.Contains("123", provider.Markup);
        Assert.StartsWith("data:image/png;base64,", provider.Find("img").GetAttribute("src"));
        Assert.DoesNotContain("synthetic-auth", provider.Markup);
        Assert.DoesNotContain(_passport.Token, provider.Markup);
        Assert.Equal(0, _authorization.Saves);
        await provider.FindAll("button").Single(button => button.TextContent == "取消").ClickAsync(new MouseEventArgs());
        Assert.True((await dialog.Result!.WaitAsync(TimeSpan.FromSeconds(3)))!.Canceled);
        Assert.True(_delay.Token.IsCancellationRequested);
    }

    [Fact]
    public async Task Success_SavesOnlyTheSelectedUidAndDoesNotRenderTheToken()
    {
        _delay.Continue = true;
        var (provider, dialog) = await OpenAsync();
        provider.WaitForAssertion(() => Assert.Equal(1, _authorization.Saves));
        Assert.False((await dialog.Result!.WaitAsync(TimeSpan.FromSeconds(3)))!.Canceled);
        Assert.Equal("123", _authorization.SavedUid);
        Assert.DoesNotContain("synthetic-tv-token", provider.Markup);
    }

    [Fact]
    public async Task WrongAccount_CannotSaveOrExposeReturnedCredentials()
    {
        _delay.Continue = true;
        _passport.ReturnedUid = 456;
        var (provider, _) = await OpenAsync();
        provider.WaitForAssertion(() => Assert.Contains("账号不一致", provider.Markup));
        Assert.Empty(provider.FindAll("img"));
        Assert.Equal(0, _authorization.Saves);
        Assert.DoesNotContain("synthetic-tv-token", provider.Markup);
    }

    [Fact]
    public async Task PersistenceError_CannotExposeTheTokenThroughAnExceptionMessage()
    {
        _delay.Continue = true;
        _authorization.FailSave = true;
        var (provider, _) = await OpenAsync();
        provider.WaitForAssertion(() => Assert.Contains("无法保存", provider.Markup));
        Assert.DoesNotContain("synthetic-tv-token", provider.Markup);
    }

    private async Task<(IRenderedComponent<MudDialogProvider> Provider, IDialogReference Dialog)> OpenAsync()
    {
        var provider = Render<MudDialogProvider>();
        IDialogReference? dialog = null;
        await provider.InvokeAsync(async () => dialog = await ((IServiceProvider)Services).GetRequiredService<IDialogService>()
            .ShowAsync<TvAuthorizationDialog>("TV 授权", new DialogParameters { [nameof(TvAuthorizationDialog.UserId)] = "123" }));
        return (provider, dialog!);
    }

    private sealed class FakeDelay : IEnhancementDelay
    {
        public bool Continue { get; set; }
        public CancellationToken Token { get; private set; }
        public Task WaitAsync(TimeSpan duration, CancellationToken cancellationToken)
        {
            Token = cancellationToken;
            return Continue ? Task.CompletedTask : Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
    }

    private sealed class FakePassport : ITvPassportApi
    {
        public long ReturnedUid { get; set; } = 123;
        public string Token { get; } = "synthetic-tv-token";
        public Task<BiliApiResponse<PassportTvQrCodeData>> GenerateAsync(PassportTvQrCodeAuthRequest request,
            string localId, CancellationToken cancellationToken = default) => Task.FromResult(new BiliApiResponse<PassportTvQrCodeData>
            { Code = 0, Data = new() { url = "https://passport.bilibili.com/qrcode", auth_code = "synthetic-auth" } });
        public Task<BiliApiResponse<PassportTvPollData>> PollAsync(PassportTvQrCodePollRequest request,
            string localId, CancellationToken cancellationToken = default) => Task.FromResult(new BiliApiResponse<PassportTvPollData>
            { Code = 0, Data = new() { mid = ReturnedUid, access_token = Token, expires_in = 600 } });
    }

    private sealed class FakeAuthorization : ITvAuthorizationWorkflow
    {
        public int Saves { get; private set; }
        public string? SavedUid { get; private set; }
        public bool FailSave { get; set; }
        public TvAuthorizationStatus GetStatus(string userId) => new(false, false, null);
        public Task RevokeAsync(string userId) => Task.CompletedTask;
        public Task SaveAsync(TvAuthorizationCredential credential)
        {
            if (FailSave) throw new InvalidOperationException("synthetic-tv-token");
            Saves++;
            SavedUid = credential.UserId;
            return Task.CompletedTask;
        }
    }
}
