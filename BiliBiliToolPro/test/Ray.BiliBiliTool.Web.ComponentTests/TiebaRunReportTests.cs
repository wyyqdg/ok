using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MudBlazor.Services;
using Ray.BiliBiliTool.Application.Contracts.Tieba;
using Ray.BiliBiliTool.Web.Components.Pages.Tieba;
using Ray.BiliBiliTool.Web.Services.Pages.Tieba;
using Xunit;

namespace Ray.BiliBiliTool.Web.ComponentTests;

public class TiebaRunReportTests : ComponentTestBase
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-29T04:00:00Z");

    public TiebaRunReportTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
    }

    [Fact]
    public void NoReport_DoesNotPretendThatZeroFailuresMeansSuccess()
    {
        var card = Show(null);

        Assert.Contains("今日尚无签到记录", card.Markup);
        Assert.Empty(card.FindAll("[data-count]"));
        Assert.Equal("no-record", card.Find("[data-day-state]").GetAttribute("data-day-state"));
    }

    [Fact]
    public void YesterdaysReport_DoesNotPopulateTodaysCounters()
    {
        var card = Show(Report(Now.AddDays(-1), 1, 0, 0, 0));

        Assert.Contains("今日尚无签到记录", card.Markup);
        Assert.Contains("不是今天的结果", card.Markup);
        Assert.Empty(card.FindAll("[data-count]"));
    }

    [Fact]
    public void AllSigned_ShowsConfirmedTotalsAndBothSuccessStates()
    {
        var card = Show(Report(Now, 1, 1, 0, 0));

        Assert.Contains("今日全部签到完成", card.Markup);
        Assert.Equal("complete", card.Find("[data-day-state]").GetAttribute("data-day-state"));
        Assert.Equal("2 / 2", card.Find("[data-count=signed]").TextContent.Trim());
        Assert.Equal("1", card.Find("[data-count=success]").TextContent.Trim());
        Assert.Equal("1", card.Find("[data-count=already]").TextContent.Trim());
        Assert.Contains("本次签到成功", card.Markup);
        Assert.Contains("今日已经签到", card.Markup);
    }

    [Fact]
    public void PartialCompletion_ShowsFailureAndBlockedCountsAndPerForumReasons()
    {
        var card = Show(Report(Now, 1, 1, 1, 1));

        Assert.Contains("今日部分签到完成", card.Markup);
        Assert.Equal("2 / 4", card.Find("[data-count=signed]").TextContent.Trim());
        Assert.Equal("1", card.Find("[data-count=failed]").TextContent.Trim());
        Assert.Equal("1", card.Find("[data-count=blocked]").TextContent.Trim());
        Assert.Contains("网络请求失败", card.Markup);
        Assert.Contains("吧已屏蔽", card.Markup);
        Assert.True(card.Find("details").HasAttribute("open"));
        Assert.DoesNotContain("今日全部签到完成", card.Markup);
    }

    [Fact]
    public void LoginOrListFailure_ExplicitlyMarksCountsAsUnverified()
    {
        var summary = new TiebaRunSummary([new(0, "fixture", false, "登录失败", 0, 0, 0, 0, 0, [])], false, "登录失败");
        var card = Show(new(Now, Now, summary));

        Assert.Contains("实际未签到的吧数无法确认", card.Markup);
        Assert.Contains("失败数为 0 不等于全部成功", card.Markup);
        Assert.Equal("incomplete", card.Find("[data-day-state]").GetAttribute("data-day-state"));
    }

    [Fact]
    public void InProgress_KeepsPreviousResultsVisibleAndExplainsTheyWillBeUpdated()
    {
        var card = Render<TiebaRunReportCard>(parameters => parameters
            .Add(component => component.Report, Report(Now, 1, 1, 0, 0))
            .Add(component => component.CurrentTime, Now)
            .Add(component => component.IsPending, true)
            .Add(component => component.IsPersisted, true));

        Assert.Contains("结果将在执行结束后自动更新", card.Markup);
        Assert.Equal("2 / 2", card.Find("[data-count=signed]").TextContent.Trim());
    }

    [Fact]
    public void MidnightRerender_DropsYesterdaysCountsWithoutReloadingThePage()
    {
        var ending = DateTimeOffset.Parse("2026-12-29T15:59:59Z");
        var card = Render<TiebaRunReportCard>(parameters => parameters
            .Add(component => component.Report, Report(ending, 1, 0, 0, 0))
            .Add(component => component.CurrentTime, ending)
            .Add(component => component.IsPersisted, true));
        Assert.Single(card.FindAll("[data-count=success]"));

        card.Render(parameters => parameters.Add(component => component.CurrentTime, ending.AddSeconds(2)));

        Assert.Empty(card.FindAll("[data-count]"));
        Assert.Contains("今日尚无签到记录", card.Markup);
    }

    [Fact]
    public void CrossMidnightRun_ReportsAmbiguousDayInsteadOfGreenSuccess()
    {
        var ending = DateTimeOffset.Parse("2026-12-29T16:00:01Z");
        var report = Report(ending, 1, 0, 0, 0) with { StartedAt = ending.AddMinutes(-1) };
        var card = Render<TiebaRunReportCard>(parameters => parameters
            .Add(component => component.Report, report)
            .Add(component => component.CurrentTime, ending)
            .Add(component => component.IsPersisted, true));

        Assert.Contains("今日状态待确认", card.Markup);
        Assert.Contains("混合了两个自然日", card.Markup);
        Assert.DoesNotContain("今日全部签到完成", card.Markup);
    }

    [Fact]
    public void InterruptedAndUnsavedRun_ShowsBothWarningsAndRetainsKnownCounts()
    {
        var card = Render<TiebaRunReportCard>(parameters => parameters
            .Add(component => component.Report, Report(Now, 1, 0, 0, 0) with { Interrupted = true })
            .Add(component => component.CurrentTime, Now));

        Assert.Contains("本次执行中断", card.Markup);
        Assert.Contains("尚未保存到数据库", card.Markup);
        Assert.Contains("未返回的账号或贴吧数量未知", card.Markup);
        Assert.Equal("1 / 1", card.Find("[data-count=signed]").TextContent.Trim());
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("{\"Summary\":null}")]
    [InlineData("{\"Summary\":{\"Accounts\":[null]}}")]
    [InlineData("{\"Summary\":{\"Accounts\":[{\"Details\":[null]}]}}")]
    [InlineData("{\"Summary\":{\"Accounts\":[{\"Total\":1,\"Success\":2,\"Details\":[]}]}}")]
    [InlineData("{\"Summary\":{\"Accounts\":[{\"Total\":2147483647,\"Details\":[]},{\"Total\":2147483647,\"Details\":[]}]}}")]
    public void MalformedPersistedReport_IsIgnoredRatherThanCrashingThePanel(string json)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [TiebaRunReportStore.ReportKey] = json,
        }).Build();
        var store = new TiebaRunReportStore(configuration, NullLogger<TiebaRunReportStore>.Instance);

        Assert.Null(store.Load());
        Assert.Null(new TiebaRunState(store).LastReport);
    }

    [Fact]
    public void NegativePersistedCounters_AreRejected()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [TiebaRunReportStore.ReportKey] = System.Text.Json.JsonSerializer.Serialize(Report(Now, 2, 0, -1, 0)),
        }).Build();
        var store = new TiebaRunReportStore(configuration, NullLogger<TiebaRunReportStore>.Instance);

        Assert.Null(store.Load());
    }

    private IRenderedComponent<TiebaRunReportCard> Show(TiebaRunReport? report) =>
        Render<TiebaRunReportCard>(parameters => parameters
            .Add(component => component.Report, report)
            .Add(component => component.CurrentTime, Now)
            .Add(component => component.IsPersisted, true));

    private static TiebaRunReport Report(DateTimeOffset time, int success, int already, int failed, int blocked)
    {
        var details = new List<TiebaForumRunResult>();
        if (success > 0) details.Add(new("成功吧", "success", "接口返回成功"));
        if (already > 0) details.Add(new("已签吧", "already", "服务端确认今日已签"));
        if (failed > 0) details.Add(new("失败吧", "failed", "网络请求失败"));
        if (blocked > 0) details.Add(new("屏蔽吧", "blocked", "吧已屏蔽"));
        var account = new TiebaAccountRunResult(0, "fixture", true, "fixture",
            success + already + failed + blocked, success, already, blocked, failed, details);
        return new(time.AddSeconds(-1), time, new([account], failed == 0 && blocked == 0, "fixture"));
    }
}
