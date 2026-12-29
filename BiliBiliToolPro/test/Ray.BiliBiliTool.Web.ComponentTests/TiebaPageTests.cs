using Bunit;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Ray.BiliBiliTool.Application.Contracts.Tieba;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Web.Services.Pages.Tieba;
using Xunit;
using TiebaPage = Ray.BiliBiliTool.Web.Components.Pages.Tieba.Tieba;

namespace Ray.BiliBiliTool.Web.ComponentTests;

public class TiebaPageTests : ComponentTestBase
{
    private readonly FakeWorkflow _workflow = new();

    public TiebaPageTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddSingleton<ITiebaAccountPageWorkflow>(_workflow);
        Services.AddSingleton<TiebaRunState>();
        Services.Configure<TiebaTaskOptions>(options => options.IsEnable = false);
    }

    [Fact]
    public void EmptyPage_LinksToIndependentSettingsWithoutProbingAccounts()
    {
        var page = Render<TiebaPage>();

        Assert.Contains("添加贴吧账号", page.Markup);
        Assert.Contains("扫码登录", page.Markup);
        Assert.Contains("导入 Cookie", page.Markup);
        Assert.Contains(page.FindAll("a"), anchor => anchor.GetAttribute("href") == "/Configurations/TiebaTaskConfig");
        Assert.Contains(page.FindAll("a"), anchor => anchor.GetAttribute("href") == "/Schedules");
        Assert.DoesNotContain("?panel=", page.Markup);
    }

    [Fact]
    public void DisabledTask_DoesNotExposeCookieOrPermitExecution()
    {
        const string cookieMarker = nameof(DisabledTask_DoesNotExposeCookieOrPermitExecution);
        _workflow.Accounts.Add(new TiebaAccountDto(0, "测试账号", cookieMarker));
        var page = Render<TiebaPage>();

        Assert.DoesNotContain(cookieMarker, page.Markup);
        var run = page.FindAll("button").Single(button => button.TextContent.Contains("立即签到"));
        Assert.True(run.HasAttribute("disabled"));
    }

    [Fact]
    public void QueuedTask_DisablesAccountChangesAndAnotherRun()
    {
        _workflow.Accounts.Add(new TiebaAccountDto(0, "fixture", "BDUSS=synthetic"));
        Services.Configure<TiebaTaskOptions>(options => options.IsEnable = true);
        Assert.True(((IServiceProvider)Services).GetRequiredService<TiebaRunState>().TryQueue());

        var page = Render<TiebaPage>();

        Assert.Contains("等待调度", page.Markup);
        Assert.True(page.FindAll("button").Single(button => button.TextContent.Contains("排队中")).HasAttribute("disabled"));
        Assert.True(page.FindAll("button").Single(button => button.TextContent.Contains("导入 Cookie")).HasAttribute("disabled"));
        Assert.True(page.FindAll("button").Single(button => button.TextContent.Contains("扫码登录")).HasAttribute("disabled"));
    }

    private sealed class FakeWorkflow : ITiebaAccountPageWorkflow
    {
        public List<TiebaAccountDto> Accounts { get; } = [];
        public Task<List<TiebaAccountDto>> GetAllAccountsAsync() => Task.FromResult(Accounts);
        public Task AddAsync(string cookieStr) => throw new NotSupportedException();
        public Task AddOrUpdateQrLoginAsync(string cookieStr) => throw new NotSupportedException();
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
