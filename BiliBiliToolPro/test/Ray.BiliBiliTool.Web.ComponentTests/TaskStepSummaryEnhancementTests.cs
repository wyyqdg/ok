using Bunit;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain;
using Ray.BiliBiliTool.Web.Components.Pages.Today;
using Ray.BiliBiliTool.Web.Services;
using Xunit;

namespace Ray.BiliBiliTool.Web.ComponentTests;

public class TaskStepSummaryEnhancementTests : ComponentTestBase
{
    private readonly TodayService _today = new();

    public TaskStepSummaryEnhancementTests()
    {
        Services.AddMudServices();
        Services.AddOptions<AutoRecoverOptions>();
        Services.AddSingleton<ITodayTaskService>(_today);
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [Fact]
    public void SuccessfulRecordsStillExposeTheirSuccessfulAndSkippedSteps()
    {
        var dialog = Render<MudDialogProvider>();
        var page = Render<Today>();
        page.WaitForAssertion(() => Assert.Single(page.FindAll("a").Where(link => link.TextContent == "执行摘要")));
        page.FindAll("a").Single(link => link.TextContent == "执行摘要").Click();
        dialog.WaitForAssertion(() => Assert.Contains("漫画签到：成功", dialog.Markup));
        Assert.Contains("漫画阅读：跳过", dialog.Markup);
        Assert.Equal(0, _today.Executions);
    }

    [Fact]
    public void LegacyRecordsWithoutASummaryDoNotAddAnEmptyAction()
    {
        _today.Summary = null;
        var page = Render<Today>();
        page.WaitForAssertion(() => Assert.Contains("示例账号", page.Markup));
        Assert.DoesNotContain(page.FindAll("a"), link => link.TextContent == "执行摘要");
    }

    [Fact]
    public void EpisodeButtonUsesJustTheSelectedAccountAndVanishesAfterConfirmation()
    {
        _today.ShowEpisode = true;
        var page = Render<Today>();
        page.WaitForAssertion(() => Assert.Contains("TV 授权流程", page.Markup));
        var button = Assert.Single(page.FindAll(".today-task-row button")
            .Where(candidate => candidate.TextContent.Contains("只补观看")));
        button.Click();
        page.WaitForAssertion(() => Assert.DoesNotContain("只补观看", page.Markup));
        Assert.Equal(1, _today.Executions);
        Assert.Equal((1001L, TaskCatalog.VipPointTaskKey, TaskCatalog.VipEpisodeItemKey), _today.LastRequest);
    }

    private sealed class TodayService : ITodayTaskService
    {
        public bool ShowEpisode { get; set; }
        public (long UserId, string Task, string? Item) LastRequest { get; private set; }
        public string? Summary { get; set; } = "步骤：成功 1 / 跳过 1 / 失败 0；漫画签到：成功；漫画阅读：跳过（未配置目标）";
        public int Executions { get; private set; }

        public Task<List<AccountTodayTasksDto>> GetTodayStatusAsync(bool includeBili, bool forceRefresh = false,
            CancellationToken cancellationToken = default) => Task.FromResult<List<AccountTodayTasksDto>>(
        [
            new() { UserId = 1001, UserName = "示例账号", Index = 0, IsCookieValid = true,
                Groups = ShowEpisode ? [new() { TaskKey = TaskCatalog.VipPointTaskKey, DisplayName = "大会员积分",
                    Items = [new() { DisplayName = "签到、福利与浏览", ItemKey = TaskCatalog.VipRegularItemKey,
                        State = TodayTaskItemState.Completed, StateText = "已完成" },
                        new() { DisplayName = "观看剧集", ItemKey = TaskCatalog.VipEpisodeItemKey,
                            State = Executions == 0 ? TodayTaskItemState.NotDone : TodayTaskItemState.Completed,
                            StateText = Executions == 0 ? "未完成" : "已完成", Detail = "TV 授权流程" }] }]
                : [new() { TaskKey = "MangaTaskAppService", DisplayName = "漫画签到/阅读",
                    Items = [new() { DisplayName = "漫画签到/阅读", State = TodayTaskItemState.Completed,
                        StateText = "已完成", ExecutionSummary = Summary }] }] },
        ]);

        public Task<TaskRedoResultDto> RedoAsync(long userId, string taskKey, string? itemKey,
            TaskRecordTrigger trigger = TaskRecordTrigger.Manual, CancellationToken cancellationToken = default)
        {
            Executions++;
            LastRequest = (userId, taskKey, itemKey);
            if (ShowEpisode) return Task.FromResult(new TaskRedoResultDto(true, "已确认"));
            throw new InvalidOperationException("Viewing results must not run an activity");
        }

        public Task<int> RedoAllForAccountAsync(long userId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<int> RedoAllMissingAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SaveAutoRecoverSettingsAsync(bool isEnable, int intervalHours, int retentionDays,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task CleanupExpiredRecordsAsync(int retentionDays, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
