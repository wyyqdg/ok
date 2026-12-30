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

    private sealed class TodayService : ITodayTaskService
    {
        public string? Summary { get; set; } = "步骤：成功 1 / 跳过 1 / 失败 0；漫画签到：成功；漫画阅读：跳过（未配置目标）";
        public int Executions { get; private set; }

        public Task<List<AccountTodayTasksDto>> GetTodayStatusAsync(bool includeBili, bool forceRefresh = false,
            CancellationToken cancellationToken = default) => Task.FromResult<List<AccountTodayTasksDto>>(
        [
            new() { UserId = 1001, UserName = "示例账号", Index = 0, IsCookieValid = true,
                Groups = [new() { TaskKey = "MangaTaskAppService", DisplayName = "漫画签到/阅读",
                    Items = [new() { DisplayName = "漫画签到/阅读", State = TodayTaskItemState.Completed,
                        StateText = "已完成", ExecutionSummary = Summary }] }] },
        ]);

        public Task<TaskRedoResultDto> RedoAsync(long userId, string taskKey, string? itemKey,
            TaskRecordTrigger trigger = TaskRecordTrigger.Manual, CancellationToken cancellationToken = default)
        {
            Executions++;
            throw new InvalidOperationException("Viewing results must not run an activity");
        }

        public Task<int> RedoAllForAccountAsync(long userId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<int> RedoAllMissingAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SaveAutoRecoverSettingsAsync(bool isEnable, int intervalHours, int retentionDays,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task CleanupExpiredRecordsAsync(int retentionDays, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
