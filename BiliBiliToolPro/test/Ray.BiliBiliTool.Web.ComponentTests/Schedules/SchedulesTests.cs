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
    public void EmptySchedule_HasAnAccessibleTableWithoutAnotherPageHeading()
    {
        Services.AddSingleton<ISchedulerPageWorkflow>(new FakeSchedulerPageWorkflow());

        var panel = Render<SchedulesPage>();

        panel.FindAll("h1").Should().BeEmpty();
        panel.Find("table[aria-label='计划任务']").TextContent.Should().Contain("暂无计划任务");
    }

    [Theory]
    [InlineData(false, "每日任务", "贴吧签到")]
    [InlineData(true, "贴吧签到", "每日任务")]
    public void Schedule_ShowsOnlyJobsOfTheCurrentPlatform(bool isTieba, string expected, string hidden)
    {
        Services.AddSingleton<ISchedulerPageWorkflow>(
            new FakeSchedulerPageWorkflow(
                new ScheduleModel { JobName = "DailyJob", TriggerName = "daily" },
                new ScheduleModel { JobName = "TiebaJob", TriggerName = "tieba" }
            )
        );
        Render<MudBlazor.MudPopoverProvider>();

        var panel = Render<SchedulesPage>(parameters => parameters.Add(page => page.IsTieba, isTieba));

        var row = panel.FindAll("tbody tr").Single();
        row.TextContent.Should().Contain(expected).And.NotContain(hidden);
        row.TextContent.Should().Contain("运行").And.Contain("日志");
        panel.Find("[aria-label='更多任务操作']").HasAttribute("disabled").Should().BeFalse();
    }

    private sealed class FakeSchedulerPageWorkflow(params ScheduleModel[] jobs) : ISchedulerPageWorkflow
    {
        public async IAsyncEnumerable<ScheduleModel> GetAllJobsAsync(ScheduleJobFilter? filter = null)
        {
            foreach (var job in jobs)
                yield return job;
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
