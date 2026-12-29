using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using Ray.BiliBiliTool.Agent.Tieba;
using Ray.BiliBiliTool.Application.Contracts.Tieba;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Web.Components.Pages.Tieba;
using Ray.BiliBiliTool.Web.Services.Pages.Tieba;
using Xunit;

namespace Ray.BiliBiliTool.Web.ComponentTests;

public class TiebaQrLoginDialogTests : ComponentTestBase
{
    private readonly FakeFactory _factory = new();
    private readonly FakeWorkflow _workflow = new();

    public TiebaQrLoginDialogTests()
    {
        Services.AddMudServices();
        Services.AddSingleton<ITiebaQrLoginSessionFactory>(_factory);
        Services.AddSingleton<ITiebaAccountPageWorkflow>(_workflow);
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [Fact]
    public async Task Page_OpensLoginAndReloadsAccountsOnlyAfterSaving()
    {
        Services.AddSingleton<TiebaRunState>();
        Services.Configure<TiebaTaskOptions>(options => options.IsEnable = false);
        var session = new FakeSession();
        _factory.Sessions.Enqueue(session);
        var provider = Render<MudDialogProvider>();
        var page = Render<Ray.BiliBiliTool.Web.Components.Pages.Tieba.Tieba>();

        var opening = page.FindAll("button").Single(button => button.TextContent == "扫码登录")
            .ClickAsync(new MouseEventArgs());
        provider.WaitForAssertion(() => Assert.Contains("等待扫码", provider.Markup));
        Assert.Empty(page.FindAll(".account-list li"));
        session.Reply.TrySetResult(new(TiebaQrLoginStatus.Success, "BDUSS=synthetic-page"));
        await opening.WaitAsync(TimeSpan.FromSeconds(5));

        page.WaitForAssertion(() => Assert.Single(page.FindAll(".account-list li")));
        Assert.DoesNotContain("synthetic-page", page.Markup);
        Assert.Single(_workflow.Saved);
    }

    [Fact]
    public async Task Waiting_ShowsInlineImageAndInstructionsWithoutSaving()
    {
        var session = new FakeSession();
        _factory.Sessions.Enqueue(session);
        var (provider, dialog) = await OpenAsync();

        provider.WaitForAssertion(() => Assert.Contains("等待扫码", provider.Markup));
        Assert.StartsWith("data:image/png;base64,", provider.Find("img").GetAttribute("src"));
        Assert.Contains("百度 App 或贴吧 App", provider.Markup);
        Assert.Empty(_workflow.Saved);
        Assert.False(session.Disposed);

        provider.FindAll("button").Single(button => button.TextContent == "取消").Click();
        Assert.True((await dialog.Result!.WaitAsync(TimeSpan.FromSeconds(3)))!.Canceled);
        provider.WaitForAssertion(() => Assert.True(session.Disposed));
        Assert.True(session.PollToken.IsCancellationRequested);
    }

    [Fact]
    public async Task ConfirmedLogin_SavesOnceAndNeverRendersCookie()
    {
        var session = new FakeSession();
        _factory.Sessions.Enqueue(session);
        var (provider, dialog) = await OpenAsync();
        provider.WaitForAssertion(() => Assert.Contains("等待扫码", provider.Markup));

        session.Reply.TrySetResult(new(TiebaQrLoginStatus.Success, "BDUSS=synthetic-confirmed; STOKEN=synthetic-token"));

        provider.WaitForAssertion(() => Assert.Single(_workflow.Saved));
        Assert.False((await dialog.Result!.WaitAsync(TimeSpan.FromSeconds(3)))!.Canceled);
        Assert.Equal("BDUSS=synthetic-confirmed; STOKEN=synthetic-token", _workflow.Saved.Single());
        Assert.DoesNotContain("synthetic-confirmed", provider.Markup);
        Assert.DoesNotContain("synthetic-token", provider.Markup);
        Assert.Equal(1, _workflow.SaveAttempts);
        provider.WaitForAssertion(() => Assert.True(session.Disposed));
    }

    [Theory]
    [InlineData(TiebaQrLoginStatus.Scanned, "已扫码，请在手机上确认登录")]
    [InlineData(TiebaQrLoginStatus.Expired, "二维码已过期")]
    [InlineData(TiebaQrLoginStatus.Canceled, "手机端已取消登录")]
    [InlineData(TiebaQrLoginStatus.Failed, "百度未完成登录")]
    public async Task ScanStates_DoNotSaveBeforeLoginSucceeds(TiebaQrLoginStatus state, string text)
    {
        var session = new FakeSession();
        session.Results.Enqueue(new(state));
        _factory.Sessions.Enqueue(session);
        var (provider, _) = await OpenAsync();

        provider.WaitForAssertion(() => Assert.Contains(text, provider.Markup));
        Assert.Empty(_workflow.Saved);
        if (state != TiebaQrLoginStatus.Scanned)
        {
            Assert.Empty(provider.FindAll("img"));
            Assert.Contains("刷新二维码", provider.Markup);
            Assert.True(session.Disposed);
        }
    }

    [Fact]
    public async Task Refresh_CreatesANewSessionRatherThanReusingAnExpiredOne()
    {
        var expired = new FakeSession();
        expired.Results.Enqueue(new(TiebaQrLoginStatus.Expired));
        var fresh = new FakeSession();
        _factory.Sessions.Enqueue(expired);
        _factory.Sessions.Enqueue(fresh);
        var (provider, _) = await OpenAsync();
        provider.WaitForAssertion(() => Assert.Contains("二维码已过期", provider.Markup));

        provider.FindAll("button").Single(button => button.TextContent == "刷新二维码").Click();

        provider.WaitForAssertion(() => Assert.Contains("等待扫码", provider.Markup));
        Assert.Equal(2, _factory.Created);
        Assert.True(expired.Disposed);
        Assert.False(fresh.Disposed);
        Assert.Empty(_workflow.Saved);
    }

    [Fact]
    public async Task SaveFailure_CanRetryWithoutExchangingOrScanningAgain()
    {
        _workflow.FailFirstSave = true;
        var session = new FakeSession();
        session.Results.Enqueue(new(TiebaQrLoginStatus.Success, "BDUSS=synthetic-retry"));
        _factory.Sessions.Enqueue(session);
        var (provider, dialog) = await OpenAsync();
        provider.WaitForAssertion(() => Assert.Contains("重试保存", provider.Markup));
        Assert.DoesNotContain("synthetic-retry", provider.Markup);

        provider.FindAll("button").Single(button => button.TextContent == "重试保存").Click();

        provider.WaitForAssertion(() => Assert.Single(_workflow.Saved));
        Assert.False((await dialog.Result!.WaitAsync(TimeSpan.FromSeconds(3)))!.Canceled);
        Assert.Equal(2, _workflow.SaveAttempts);
        Assert.Equal(1, _factory.Created);
        Assert.Equal(1, session.Polls);
    }

    [Fact]
    public async Task Cancel_IgnoresALateSuccessfulResponse()
    {
        var session = new FakeSession { IgnoreCancellation = true };
        _factory.Sessions.Enqueue(session);
        var (provider, dialog) = await OpenAsync();
        provider.WaitForAssertion(() => Assert.Contains("等待扫码", provider.Markup));

        provider.FindAll("button").Single(button => button.TextContent == "取消").Click();
        Assert.True((await dialog.Result!.WaitAsync(TimeSpan.FromSeconds(3)))!.Canceled);
        session.Reply.TrySetResult(new(TiebaQrLoginStatus.Success, "BDUSS=must-not-save"));

        provider.WaitForAssertion(() => Assert.True(session.Disposed));
        Assert.Empty(_workflow.Saved);
    }

    [Fact]
    public async Task ClosingDialogExternally_CancelsPollingAndDoesNotSave()
    {
        var session = new FakeSession();
        _factory.Sessions.Enqueue(session);
        var (provider, dialog) = await OpenAsync();
        provider.WaitForAssertion(() => Assert.Contains("等待扫码", provider.Markup));

        await provider.InvokeAsync(() => dialog.Close(DialogResult.Cancel()));

        await session.Disposal.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(session.PollToken.IsCancellationRequested);
        Assert.Empty(_workflow.Saved);
    }

    [Fact]
    public async Task GenerationFailure_DoesNotDisplayRawErrorsOrClaimLoginSucceeded()
    {
        _factory.Sessions.Enqueue(new FakeSession
        {
            GenerationError = new InvalidOperationException("bduss=never-render-this"),
        });
        var (provider, _) = await OpenAsync();

        provider.WaitForAssertion(() => Assert.Contains("刷新二维码", provider.Markup));
        Assert.DoesNotContain("never-render-this", provider.Markup);
        Assert.Empty(_workflow.Saved);
    }

    private async Task<(IRenderedComponent<MudDialogProvider> Provider, IDialogReference Dialog)> OpenAsync()
    {
        var provider = Render<MudDialogProvider>();
        var dialog = await ((IServiceProvider)Services).GetRequiredService<IDialogService>()
            .ShowAsync<TiebaQrLoginDialog>("贴吧扫码登录");
        return (provider, dialog);
    }

    private sealed class FakeFactory : ITiebaQrLoginSessionFactory
    {
        public Queue<FakeSession> Sessions { get; } = new();
        public int Created { get; private set; }
        public ITiebaQrLoginSession Create()
        {
            Created++;
            return Sessions.Dequeue();
        }
    }

    private sealed class FakeSession : ITiebaQrLoginSession
    {
        public Queue<TiebaQrLoginResult> Results { get; } = new();
        public TaskCompletionSource<TiebaQrLoginResult> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Disposal { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Exception? GenerationError { get; init; }
        public bool IgnoreCancellation { get; init; }
        public bool Disposed { get; private set; }
        public int Polls { get; private set; }
        public CancellationToken PollToken { get; private set; }

        public Task<TiebaQrCode> GenerateAsync(CancellationToken cancellationToken) => GenerationError is not null
            ? Task.FromException<TiebaQrCode>(GenerationError)
            : Task.FromResult(new TiebaQrCode("data:image/png;base64,iVBORw0KGgo=", DateTimeOffset.UtcNow.AddMinutes(5)));

        public Task<TiebaQrLoginResult> PollAsync(CancellationToken cancellationToken)
        {
            Polls++;
            PollToken = cancellationToken;
            return Results.Count > 0
                ? Task.FromResult(Results.Dequeue())
                : IgnoreCancellation ? Reply.Task : Reply.Task.WaitAsync(cancellationToken);
        }

        public void Dispose()
        {
            Disposed = true;
            Disposal.TrySetResult();
        }
    }

    private sealed class FakeWorkflow : ITiebaAccountPageWorkflow
    {
        public List<string> Saved { get; } = [];
        public bool FailFirstSave { get; set; }
        public int SaveAttempts { get; private set; }
        public Task AddOrUpdateQrLoginAsync(string cookieStr)
        {
            SaveAttempts++;
            if (FailFirstSave && SaveAttempts == 1)
                throw new InvalidOperationException(cookieStr);
            Saved.Add(cookieStr);
            return Task.CompletedTask;
        }

        public Task<List<TiebaAccountDto>> GetAllAccountsAsync() => Task.FromResult(Saved
            .Select((cookie, index) => new TiebaAccountDto(index, $"fixture-{index}", cookie)).ToList());
        public Task AddAsync(string cookieStr) => throw new NotSupportedException();
        public Task UpdateAsync(int index, string cookieStr) => throw new NotSupportedException();
        public Task DeleteAsync(int index) => throw new NotSupportedException();
        public Task ReorderAsync(int fromIndex, int toIndex) => throw new NotSupportedException();
        public Task<TiebaAccountProbeResult> ProbeAsync(string cookieStr) => throw new NotSupportedException();
        public Task<bool> RunNowAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<TiebaUpstreamState> GetUpstreamStateAsync() => throw new NotSupportedException();
        public Task<TiebaUpstreamState> CheckUpstreamAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<TiebaUpstreamState> SyncUpstreamAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
