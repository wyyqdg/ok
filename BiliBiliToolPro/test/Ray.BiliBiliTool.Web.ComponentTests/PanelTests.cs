using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MudBlazor;
using MudBlazor.Services;
using Ray.BiliBiliTool.Application.Contracts.Tieba;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain;
using Ray.BiliBiliTool.Web.Components;
using Ray.BiliBiliTool.Web.Components.Comps;
using Ray.BiliBiliTool.Web.Services;
using Ray.BiliBiliTool.Web.Services.Pages.BiliAccount;
using Ray.BiliBiliTool.Web.Services.Pages.Tieba;
using Xunit;

namespace Ray.BiliBiliTool.Web.ComponentTests;

public class PanelTests : ComponentTestBase
{
    private readonly IConfigurationRoot _configuration = new ConfigurationBuilder()
        .AddInMemoryCollection()
        .Build();
    private readonly TodayTasks _today = new();
    private readonly TiebaRunState _tieba = new();

    public PanelTests()
    {
        this.AddAuthorization().SetAuthorized("admin");
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddSingleton<IAppInfoProvider>(new FakeAppInfoProvider("test"));
        Services.AddSingleton<ITodayTaskService>(_today);
        Services.AddSingleton<IBiliAccountPageWorkflow>(new BiliAccountPageWorkflow(_configuration, null!));
        Services.AddSingleton<IBiliAccountProbe>(new BiliAccountProbe(null!, null!, null!, null!));
        Services.Configure<TiebaTaskOptions>(options =>
        {
            options.IsEnable = true;
            options.Cron = "0 30 7 * * ?";
        });
        Services.AddSingleton(_tieba);
        Services.AddSingleton<ITiebaAccountPageWorkflow>(provider => new TiebaAccountPageWorkflow(
            _configuration, null!, null!, null!, provider.GetRequiredService<IOptionsMonitor<TiebaTaskOptions>>(), null!
        ));
        SetRendererInfo(new RendererInfo("Server", true));
    }

    private NavigationManager Navigation => ((IServiceProvider)Services).GetRequiredService<NavigationManager>();

    [Fact]
    public void Home_EmptyAccounts_OffersLoginWithoutAnExtraPageOrRemoteQuery()
    {
        var page = Render<Routes>();

        Assert.Equal("B 站任务", page.FindAll("h1").Single().TextContent);
        Assert.Equal(new[] { "/", "/Tieba" }, page.FindAll(".panel-nav a").Select(link => link.GetAttribute("href")));
        Assert.Single(page.FindAll(".panel-empty"));
        Assert.Contains("扫码登录", page.Markup);
        Assert.Contains("手动添加", page.Markup);
        Assert.Equal(new[] { false }, _today.Queries);
    }

    [Fact]
    public async Task Home_ProgressCountsOnlyDueItemsAndAccountDialogClosesOnBack()
    {
        _configuration["BiliBiliCookies:0"] = "DedeUserID=111; SESSDATA=private-cookie-value";
        _today.Accounts.Add(new AccountTodayTasksDto
        {
            Index = 0,
            UserName = "测试账号",
            UserId = 111,
            IsCookieValid = true,
            Groups =
            [
                new TodayTaskGroupDto
                {
                    DisplayName = "每日任务",
                    TaskKey = "DailyTaskAppService",
                    Items =
                    [
                        Item("Login", TodayTaskItemState.Completed),
                        Item("Share", TodayTaskItemState.NotDone),
                        Item("Watch", TodayTaskItemState.Disabled),
                        Item("DonateCoin", TodayTaskItemState.NotToday),
                    ],
                },
            ],
        });
        var page = Render<Routes>();

        page.WaitForAssertion(() => Assert.Equal(new[] { false, true }, _today.Queries));
        Assert.Equal("1 / 2", page.Find(".today-overview .progress-count").TextContent);
        Assert.Equal(2, page.FindAll(".inactive-tasks .task-row").Count);
        Assert.Single(page.FindAll(".task-status button"));
        Assert.NotEmpty(page.FindAll(".task-brief a[href='/?panel=DailyJobConfig']"));
        await page.InvokeAsync(() => Navigation.NavigateTo("/?panel=accounts"));
        page.WaitForAssertion(() => Assert.Contains("UID 111", page.Find(".account-list").TextContent));
        Assert.DoesNotContain("private-cookie-value", page.Markup);
        await page.InvokeAsync(() => Navigation.NavigateTo("/"));
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".panel-dialog")));
        Assert.Equal(new[] { false, true }, _today.Queries);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Tieba_StaysIndependentAndNeverShowsStoredCookies(bool hasAccount)
    {
        if (hasAccount)
        {
            _configuration["TiebaCookies:0"] = "BDUSS=private-cookie-value";
            _tieba.Complete(new TiebaRunSummary([], true, "签到结果已记录"));
        }
        Navigation.NavigateTo("/Tieba");

        var page = Render<Routes>();

        Assert.Equal("贴吧签到", page.FindAll("h1").Single().TextContent);
        Assert.Contains("07:30", page.Find(".panel-header p").TextContent);
        Assert.Single(page.FindAll("button").Where(button => button.TextContent.Trim() == "添加账号"));
        Assert.Equal(hasAccount, page.Markup.Contains("立即签到"));
        Assert.Equal(hasAccount, page.Markup.Contains("签到结果已记录"));
        Assert.DoesNotContain("private-cookie-value", page.Markup);
        Assert.DoesNotContain("同步参考脚本", page.Markup);
        Assert.Empty(_today.Queries);
    }

    [Theory]
    [InlineData(false, "DedeUserID=0; SESSDATA=test; bili_jct=test")]
    [InlineData(false, "DedeUserID=555; SESSDATA=test")]
    [InlineData(false, "DedeUserID=invalid; SESSDATA=test; bili_jct=test")]
    [InlineData(true, "BDUSS=; other=unrelated")]
    public async Task AccountEditor_RequiresPlatformFieldsBeforeReturningTheTrimmedValue(bool isTieba, string invalid)
    {
        var provider = Render<MudDialogProvider>();
        var dialogs = ((IServiceProvider)Services).GetRequiredService<IDialogService>();
        var parameters = new DialogParameters<AccountCookieDialog> { { editor => editor.IsTieba, isTieba } };
        var dialog = await dialogs.ShowAsync<AccountCookieDialog>("添加账号", parameters);
        var submit = provider.Find(".mud-dialog-actions button:last-child");
        Assert.True(submit.HasAttribute("disabled"));

        var input = provider.Find("textarea");
        input.Input(invalid);
        submit.Click();
        Assert.False(dialog.Result.IsCompleted);
        Assert.NotEmpty(provider.FindAll(".mud-input-error"));

        var valid = isTieba ? "other=ok; BDUSS=example==" : "DedeUserID=555; SESSDATA=test; bili_jct=test";
        input.Input($"  {valid}  ");
        Assert.Empty(provider.FindAll(".mud-input-error"));
        submit.Click();
        provider.WaitForAssertion(() => Assert.True(dialog.Result.IsCompleted));
        Assert.Equal(valid, (await dialog.Result)?.Data);
    }

    private static TodayTaskItemDto Item(string name, TodayTaskItemState state) => new()
    {
        ItemKey = name,
        DisplayName = name,
        State = state,
        StateText = state.ToString(),
    };

    private sealed class TodayTasks : ITodayTaskService
    {
        public List<bool> Queries { get; } = [];
        public List<AccountTodayTasksDto> Accounts { get; } = [];

        public Task<List<AccountTodayTasksDto>> GetTodayStatusAsync(
            bool includeBili, bool forceRefresh = false, CancellationToken cancellationToken = default
        )
        {
            Queries.Add(includeBili);
            return Task.FromResult(Accounts);
        }

        public Task<TaskRedoResultDto> RedoAsync(
            long userId, string taskKey, string? itemKey, TaskRecordTrigger trigger, CancellationToken cancellationToken
        ) => throw new NotSupportedException();

        public Task<int> RedoAllForAccountAsync(long userId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<int> RedoAllMissingAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SaveAutoRecoverSettingsAsync(
            bool isEnable, int intervalHours, int retentionDays, CancellationToken cancellationToken
        ) => throw new NotSupportedException();

        public Task CleanupExpiredRecordsAsync(int retentionDays, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
