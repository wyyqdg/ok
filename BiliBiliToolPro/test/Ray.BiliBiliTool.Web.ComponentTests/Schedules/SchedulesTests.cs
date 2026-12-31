using BlazingQuartz.Core.Events;
using BlazingQuartz.Core.Models;
using BlazingQuartz.Core.Services;
using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MudBlazor.Services;
using Quartz;
using Ray.BiliBiliTool.Web.ComponentTests;
using Ray.BiliBiliTool.Web.Services;
using Ray.BiliBiliTool.Web.Services.Pages.Schedules;
using Xunit;
using SchedulesPage = Ray.BiliBiliTool.Web.Components.Pages.Schedules.Schedules;

namespace Ray.BiliBiliTool.Web.ComponentTests.Schedules;

public class SchedulesTests : ComponentTestBase
{
    public SchedulesTests()
    {
        Services.AddMudServices();
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton<Microsoft.Extensions.Logging.ILogger<SchedulesPage>>(
            NullLogger<SchedulesPage>.Instance
        );
        Services.AddSingleton<ISchedulerListenerService>(new FakeSchedulerListenerService());
    }

    [Fact]
    public void OnInitializedAsync_ValidState_ShowsSchedulerHeading()
    {
        Services.AddSingleton<ISchedulerPageWorkflow>(new FakeSchedulerPageWorkflow());

        var cut = Render<SchedulesPage>();

        cut.Find("h1").TextContent.Should().Be("计划任务");
    }

    [Fact]
    public void OnInitializedAsync_EmptyJobs_RendersDataGrid()
    {
        Services.AddSingleton<ISchedulerPageWorkflow>(new FakeSchedulerPageWorkflow());

        var cut = Render<SchedulesPage>();

        // MudDataGrid is rendered (table element present)
        cut.Markup.Should().Contain("mud-table");
    }

    [Fact]
    public void JobsShowMatchingChineseNamesScheduleAndSettingsWithSeparateVipActions()
    {
        Services.AddSingleton<ISchedulerPageWorkflow>(new FakeSchedulerPageWorkflow(
            new ScheduleModel
            {
                JobName = "VipBigPointJob", TriggerType = BlazingQuartz.TriggerType.Cron,
                TriggerDetail = new() { CronExpression = "0 5 9 * * ?" },
            },
            new ScheduleModel { JobName = "VipPrivilegeJob" },
            new ScheduleModel { JobName = "TiebaJob" },
            new ScheduleModel { JobName = "AutoRecoverJob", TriggerType = BlazingQuartz.TriggerType.Simple,
                TriggerDetail = new() { RepeatForever = true, TriggerInterval = 2,
                    TriggerIntervalUnit = BlazingQuartz.IntervalUnit.Hour } },
            new ScheduleModel { JobName = "ExternalJob" }));
        var page = Render<SchedulesPage>();
        page.WaitForAssertion(() => Assert.Contains("大会员积分", page.Markup));
        var points = page.FindAll("tr").Single(row => row.TextContent.Contains("VipBigPointJob"));
        Assert.Contains("每天 09:05", points.TextContent);
        Assert.Contains("执行整组", points.TextContent);
        Assert.Contains("观看剧集", points.TextContent);
        Assert.NotNull(points.QuerySelector("a[href='/Configurations/VipBigPointConfig']"));
        Assert.NotNull(points.QuerySelector("a[href='/Today']"));
        Assert.Contains("大会员福利", page.Markup);
        Assert.Contains("贴吧签到", page.Markup);
        Assert.Contains("每隔 2 小时", page.Markup);
        Assert.Contains("ExternalJob", page.Markup);
    }

    [Fact]
    public void TodayTasksHaveMatchingNamesAndConfigurationLinks()
    {
        foreach (var task in TaskCatalog.All)
        {
            var display = ScheduleDisplay.For(task.JobName);
            Assert.Equal(task.DisplayName, display.Name);
            Assert.StartsWith("/Configurations/", display.Url);
        }
        Assert.Equal("/Today", ScheduleDisplay.For("AutoRecoverJob").Url);
        Assert.Equal("/Configurations/TiebaTaskConfig", ScheduleDisplay.For("TiebaJob").Url);
        Assert.Equal("/BiliAccount", ScheduleDisplay.For("TestBiliJob").Url);
        Assert.Equal("/BiliAccount", ScheduleDisplay.For("LoginJob").Url);
        Assert.Null(ScheduleDisplay.For("ExternalJob").Url);
    }

    private sealed class FakeSchedulerPageWorkflow(params ScheduleModel[] jobs) : ISchedulerPageWorkflow
    {
        public async IAsyncEnumerable<ScheduleModel> GetAllJobsAsync(ScheduleJobFilter? filter = null)
        {
            await Task.Yield();
            foreach (var job in jobs) yield return job;
        }

        public Task<JobDetailModel?> GetJobDetailAsync(string? jobName, string? jobGroup) =>
            Task.FromResult<JobDetailModel?>(null);

        public Task<ScheduleModel> GetScheduleModelAsync(ITrigger trigger) =>
            Task.FromResult(new ScheduleModel());

        public Task EnrichWithLastExecutionAsync(IEnumerable<ScheduleModel> scheduleModels) =>
            Task.CompletedTask;

        public Task<SchedulerActionResult> ResumeJobAsync(ScheduleModel model) =>
            Task.FromResult(new SchedulerActionResult(true, null));

        public Task<SchedulerActionResult> PauseJobAsync(ScheduleModel model) =>
            Task.FromResult(new SchedulerActionResult(true, null));

        public Task<SchedulerActionResult> TriggerJobNowAsync(ScheduleModel model) =>
            Task.FromResult(new SchedulerActionResult(true, null));
    }

    private sealed class FakeSchedulerListenerService : ISchedulerListenerService
    {
        public event EventHandler<EventArgs<IJobDetail>>? OnJobAdded
        {
            add { }
            remove { }
        }
        public event EventHandler<EventArgs<JobKey>>? OnJobDeleted
        {
            add { }
            remove { }
        }
        public event EventHandler<EventArgs<IJobExecutionContext>>? OnJobExecutionVetoed
        {
            add { }
            remove { }
        }
        public event EventHandler<EventArgs<JobKey>>? OnJobInterrupted
        {
            add { }
            remove { }
        }
        public event EventHandler<EventArgs<JobKey>>? OnJobPaused
        {
            add { }
            remove { }
        }
        public event EventHandler<EventArgs<JobKey>>? OnJobResumed
        {
            add { }
            remove { }
        }
        public event EventHandler<EventArgs<ITrigger>>? OnJobScheduled
        {
            add { }
            remove { }
        }
        public event EventHandler<EventArgs<string>>? OnJobsPaused
        {
            add { }
            remove { }
        }
        public event EventHandler<EventArgs<string>>? OnJobsResumed
        {
            add { }
            remove { }
        }
        public event EventHandler<EventArgs<IJobExecutionContext>>? OnJobToBeExecuted
        {
            add { }
            remove { }
        }
        public event EventHandler<EventArgs<TriggerKey>>? OnJobUnscheduled
        {
            add { }
            remove { }
        }
        public event EventHandler<JobWasExecutedEventArgs>? OnJobWasExecuted
        {
            add { }
            remove { }
        }
        public event EventHandler<SchedulerErrorEventArgs>? OnSchedulerError
        {
            add { }
            remove { }
        }
        public event EventHandler<CancellationToken>? OnSchedulerInStandbyMode
        {
            add { }
            remove { }
        }
        public event EventHandler<CancellationToken>? OnSchedulerShutdown
        {
            add { }
            remove { }
        }
        public event EventHandler<CancellationToken>? OnSchedulerShuttingdown
        {
            add { }
            remove { }
        }
        public event EventHandler<CancellationToken>? OnSchedulerStarted
        {
            add { }
            remove { }
        }
        public event EventHandler<CancellationToken>? OnSchedulerStarting
        {
            add { }
            remove { }
        }
        public event EventHandler<CancellationToken>? OnSchedulingDataCleared
        {
            add { }
            remove { }
        }
        public event EventHandler<EventArgs<ITrigger>>? OnTriggerFinalized
        {
            add { }
            remove { }
        }
        public event EventHandler<EventArgs<ITrigger>>? OnTriggerMisfired
        {
            add { }
            remove { }
        }
        public event EventHandler<EventArgs<TriggerKey>>? OnTriggerPaused
        {
            add { }
            remove { }
        }
        public event EventHandler<EventArgs<TriggerKey>>? OnTriggerResumed
        {
            add { }
            remove { }
        }
        public event EventHandler<EventArgs<TriggerKey>>? OnTriggerInError
        {
            add { }
            remove { }
        }
        public event EventHandler<EventArgs<JobKey>>? OnTriggersInError
        {
            add { }
            remove { }
        }
        public event EventHandler<EventArgs<string?>>? OnTriggerGroupPaused
        {
            add { }
            remove { }
        }
        public event EventHandler<EventArgs<string?>>? OnTriggerGroupResumed
        {
            add { }
            remove { }
        }
        public event EventHandler<BlazingQuartz.Core.Events.TriggerEventArgs>? OnTriggerComplete
        {
            add { }
            remove { }
        }
        public event EventHandler<BlazingQuartz.Core.Events.TriggerEventArgs>? OnTriggerFired
        {
            add { }
            remove { }
        }
    }
}
