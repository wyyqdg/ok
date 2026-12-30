using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using MudBlazor;
using MudBlazor.Extensions;
using MudBlazor.Services;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain;
using Ray.BiliBiliTool.Web.Components.Layout;
using Ray.BiliBiliTool.Web.Components.Pages.Today;
using Ray.BiliBiliTool.Web.Services;
using Xunit;

namespace Ray.BiliBiliTool.Web.ComponentTests;

public class WebCompatibilityEnhancementTests : ComponentTestBase
{
    private readonly TodayService _today = new();

    public WebCompatibilityEnhancementTests()
    {
        Services.AddMudServices();
        Services.AddOptions<AutoRecoverOptions>();
        Services.AddSingleton<ITodayTaskService>(_today);
        Services.AddSingleton<IAppInfoProvider>(new FakeAppInfoProvider("test"));
        this.AddAuthorization().SetAuthorized("admin");
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [Theory]
    [InlineData("storage")]
    [InlineData("disconnected")]
    [InlineData("prerender")]
    [InlineData("cancelled")]
    public async Task UnavailableBrowserStorageDoesNotPreventThemeReadOrWrite(string reason)
    {
        Exception failure = reason switch
        {
            "storage" => new JSException("Storage is blocked"),
            "disconnected" => new JSDisconnectedException("Circuit disconnected"),
            "cancelled" => new OperationCanceledException(),
            _ => new InvalidOperationException("JavaScript is unavailable during prerender"),
        };
        var browser = new FailedStorage(failure);
        Assert.False(await AppTheme.IsDarkModePreferredAsync(browser));
        await AppTheme.SaveDarkModePreferenceAsync(browser, true);
    }

    [Fact]
    public void BlockedThemePersistenceStillAllowsTheInMemoryThemeToChange()
    {
        JSInterop.SetupVoid("localStorage.setItem", "bilitool-dark", "1").SetException(new JSException("Storage is blocked"));
        var layout = Render<MainLayout>();
        layout.Find("button[aria-label='切换暗色模式']").Click();
        layout.WaitForAssertion(() => Assert.True(layout.FindComponent<MudThemeProvider>().Instance.GetState(theme => theme.IsDarkMode)));
    }

    [Fact]
    public void LoginFieldsRemainDisabledUntilBrowserInitializationCompletes()
    {
        var storage = JSInterop.Setup<string>("localStorage.getItem", "bilitool-dark");
        var layout = Render<LoginLayout>();
        Assert.True(layout.Find(".app-login-fields").HasAttribute("disabled"));
        storage.SetResult(string.Empty);
        layout.WaitForAssertion(() => Assert.False(layout.Find(".app-login-fields").HasAttribute("disabled")));
    }

    [Fact]
    public void LoginLayoutDoesNotFailWhenStorageIsBlocked()
    {
        JSInterop.Setup<string>("localStorage.getItem", "bilitool-dark").SetException(new JSException("Storage is blocked"));
        var layout = Render<LoginLayout>();
        Assert.Single(layout.FindAll(".app-login-shell"));
    }

    [Fact]
    public async Task SavedSettingsWithAnUnchangedScheduleShowAWarningAndAllowRetry()
    {
        _today.SaveError = new AutoRecoverScheduleException(new InvalidOperationException("internal detail"));
        var page = Render<Today>();
        var snackbars = ((IServiceProvider)Services).GetRequiredService<ISnackbar>();
        async Task SaveAsync() => await page.FindAll("button").Single(button => button.TextContent.Trim() == "保存设置")
            .ClickAsync(new MouseEventArgs());

        await SaveAsync();
        Assert.Equal(Severity.Warning, Assert.Single(snackbars.ShownSnackbars).Severity);
        _today.SaveError = null;
        await SaveAsync();
        Assert.Contains(snackbars.ShownSnackbars, message => message.Severity == Severity.Success);
    }

    [Fact]
    public async Task SettingsStorageFailureDoesNotClaimThatSettingsWereSaved()
    {
        _today.SaveError = new InvalidOperationException("storage unavailable");
        var page = Render<Today>();
        await page.FindAll("button").Single(button => button.TextContent.Trim() == "保存设置")
            .ClickAsync(new MouseEventArgs());
        var snackbars = ((IServiceProvider)Services).GetRequiredService<ISnackbar>();
        Assert.Equal(Severity.Error, Assert.Single(snackbars.ShownSnackbars).Severity);
    }

    [Fact]
    public async Task SingleItemRedoExceptionsAreReportedWithoutBreakingFurtherInteraction()
    {
        _today.FailRedo = true;
        var page = Render<Today>();
        page.WaitForAssertion(() => Assert.Contains("新结果", page.Markup));
        await page.FindAll("button").Single(button => button.TextContent.Trim() == "补做").ClickAsync(new MouseEventArgs());
        Assert.Equal(1, _today.Executions);
        Assert.Contains(((IServiceProvider)Services).GetRequiredService<ISnackbar>().ShownSnackbars, snackbar => snackbar.Severity == Severity.Error);
        int previous = _today.RemoteQueries;
        await page.FindAll("button").Single(button => button.TextContent.Trim() == "立即刷新").ClickAsync(new MouseEventArgs());
        Assert.True(_today.RemoteQueries > previous);
    }

    [Fact]
    public async Task LeavingTodayCancelsItsPendingStatusQuery()
    {
        _today.DelayFirstRemote = true;
        var host = Render<PageHost>();
        var page = host.FindComponent<Today>();
        page.WaitForState(() => _today.RemoteQueries == 1);
        var token = _today.QueryToken;
        await host.InvokeAsync(host.Instance.HidePage);
        host.WaitForAssertion(() => Assert.True(token.IsCancellationRequested));
        Assert.Empty(((IServiceProvider)Services).GetRequiredService<ISnackbar>().ShownSnackbars);
    }

    [Fact]
    public async Task LeavingTodayDoesNotCancelAnAlreadyStartedManualTask()
    {
        _today.PendingRedo = new();
        var host = Render<PageHost>();
        var page = host.FindComponent<Today>();
        page.WaitForAssertion(() => Assert.Contains("新结果", page.Markup));
        var activity = page.FindAll("button").Single(button => button.TextContent.Trim() == "补做").ClickAsync(new MouseEventArgs());
        page.WaitForState(() => _today.Executions == 1);
        int queries = _today.RemoteQueries;
        await host.InvokeAsync(host.Instance.HidePage);
        Assert.False(_today.ActionToken.CanBeCanceled);
        _today.PendingRedo.SetResult(new TaskRedoResultDto(true, "执行完成"));
        await activity;
        Assert.Equal(queries, _today.RemoteQueries);
    }

    [Fact]
    public async Task AnOlderBackgroundResponseCannotOverwriteAManualRefresh()
    {
        _today.DelayFirstRemote = true;
        var page = Render<Today>();
        page.WaitForState(() => _today.RemoteQueries == 1);
        await page.FindAll("button").Single(button => button.TextContent.Trim() == "立即刷新").ClickAsync(new MouseEventArgs());
        page.WaitForAssertion(() => Assert.Contains("新结果", page.Markup));
        await page.InvokeAsync(() => _today.FirstRemote.SetResult(TodayService.Snapshot("旧结果")));
        Assert.Contains("新结果", page.Markup);
        Assert.DoesNotContain("旧结果", page.Markup);
    }

    private sealed class FailedStorage(Exception failure) : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? arguments) => ValueTask.FromException<TValue>(failure);
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? arguments) =>
            ValueTask.FromException<TValue>(failure);
    }

    public sealed class PageHost : ComponentBase
    {
        private bool _visible = true;

        public void HidePage()
        {
            _visible = false;
            StateHasChanged();
        }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            if (!_visible) return;
            builder.OpenComponent<Today>(0);
            builder.CloseComponent();
        }
    }

    private sealed class TodayService : ITodayTaskService
    {
        public Exception? SaveError { get; set; }
        public bool FailRedo { get; set; }
        public bool DelayFirstRemote { get; set; }
        public int RemoteQueries { get; private set; }
        public int Executions { get; private set; }
        public CancellationToken QueryToken { get; private set; }
        public CancellationToken ActionToken { get; private set; }
        public TaskCompletionSource<TaskRedoResultDto>? PendingRedo { get; set; }
        public TaskCompletionSource<List<AccountTodayTasksDto>> FirstRemote { get; } = new();

        public Task<List<AccountTodayTasksDto>> GetTodayStatusAsync(bool includeBili, bool forceRefresh = false,
            CancellationToken cancellationToken = default)
        {
            if (!includeBili) return Task.FromResult(Snapshot("本地状态"));
            RemoteQueries++;
            QueryToken = cancellationToken;
            return DelayFirstRemote && RemoteQueries == 1
                ? FirstRemote.Task.WaitAsync(cancellationToken)
                : Task.FromResult(Snapshot("新结果"));
        }

        public Task<TaskRedoResultDto> RedoAsync(long userId, string taskKey, string? itemKey,
            TaskRecordTrigger trigger = TaskRecordTrigger.Manual, CancellationToken cancellationToken = default)
        {
            Executions++;
            ActionToken = cancellationToken;
            if (FailRedo) throw new InvalidOperationException("服务暂时不可用");
            return PendingRedo?.Task ?? Task.FromResult(new TaskRedoResultDto(true, "执行结束"));
        }

        public static List<AccountTodayTasksDto> Snapshot(string accountName) =>
        [
            new() { UserId = 1001, UserName = accountName, Index = 0, IsCookieValid = true,
                Groups = [new() { TaskKey = "MangaTaskAppService", DisplayName = "漫画签到/阅读",
                    Items = [new() { DisplayName = "漫画签到/阅读", State = TodayTaskItemState.Failed,
                        StateText = "失败", ExecutionSummary = "步骤：成功 0 / 跳过 0 / 失败 1；漫画阅读：失败" }] }] },
        ];

        public Task<int> RedoAllForAccountAsync(long userId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<int> RedoAllMissingAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SaveAutoRecoverSettingsAsync(bool isEnable, int intervalHours, int retentionDays,
            CancellationToken cancellationToken = default) => SaveError is null ? Task.CompletedTask : Task.FromException(SaveError);
        public Task CleanupExpiredRecordsAsync(int retentionDays, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
