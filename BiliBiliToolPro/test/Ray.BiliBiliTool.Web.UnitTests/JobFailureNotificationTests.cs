using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using BlazingQuartz.Jobs.Abstractions;
using Quartz;
using Ray.BiliBiliTool.Application.Contracts;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Web.Jobs;
using Ray.BiliBiliTool.Web.Services;

namespace Ray.BiliBiliTool.Web.UnitTests;

public class JobFailureNotificationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task JobExceptions_NotifyOnlyForCronExecutions(bool scheduled)
    {
        var monitor = new CaptureMonitor();
        var service = new FailingDailyTask();
        var job = new DailyJob(NullLogger<DailyJob>.Instance, service, monitor);
        var context = DispatchProxy.Create<IJobExecutionContext, ContextProxy>();
        ((ContextProxy)(object)context).Trigger = scheduled
            ? TriggerBuilder.Create().WithCronSchedule("0 0 8 * * ?").Build()
            : TriggerBuilder.Create().WithSimpleSchedule(s => s.WithRepeatCount(0)).Build();
        await job.Execute(context, default);
        Assert.False(context.GetIsSuccess());
        Assert.Equal(!scheduled, service.Suppressed);
        Assert.Equal(scheduled ? 1 : 0, monitor.Batches);
        Assert.Equal(scheduled ? 1 : 0, monitor.Failures);
        Assert.Equal(0, monitor.ActiveBatches);
        Assert.False(TaskFailureNotificationScope.IsSuppressed);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public async Task RecoveryCountsActualFailuresButNotPausedWork(bool skipped, int expected)
    {
        using var provider = new ServiceCollection().AddOptions().BuildServiceProvider();
        var options = provider.GetRequiredService<IOptionsMonitor<AutoRecoverOptions>>();
        var today = DispatchProxy.Create<ITodayTaskService, TodayProxy>();
        var probe = (TodayProxy)(object)today;
        probe.Skipped = skipped;
        var context = DispatchProxy.Create<IJobExecutionContext, ContextProxy>();
        ((ContextProxy)(object)context).Trigger = TriggerBuilder.Create().Build();
        var job = new AutoRecoverJob(NullLogger<AutoRecoverJob>.Instance, options, today);

        await job.Execute(context, default);
        Assert.Equal(1, probe.Calls);
        Assert.Equal(skipped, context.GetIsSuccess());
        Assert.Equal($"自动补做 {expected} 项，执行失败 {expected} 项", context.Result);
    }

    public class TodayProxy : DispatchProxy
    {
        public bool Skipped { get; set; }
        public int Calls { get; private set; }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method!.Name)
            {
                case nameof(ITodayTaskService.CleanupExpiredRecordsAsync):
                    return Task.CompletedTask;
                case nameof(ITodayTaskService.GetTodayStatusAsync):
                    var item = new TodayTaskItemDto { DisplayName = "漫画", State = TodayTaskItemState.NotDone,
                        StateText = "未执行", CanAutoRedo = true };
                    var group = new TodayTaskGroupDto { TaskKey = "MangaTaskAppService", DisplayName = "漫画", Items = [item] };
                    return Task.FromResult<List<AccountTodayTasksDto>>([new() { UserId = 1001, UserName = "Test",
                        Index = 0, IsCookieValid = true, Groups = [group] }]);
                case nameof(ITodayTaskService.RedoAsync):
                    Calls++;
                    return Task.FromResult(new TaskRedoResultDto(false, "synthetic result") { Skipped = Skipped });
                default:
                    throw new NotSupportedException(method.Name);
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task BatchOutcomeReachesQuartzWithoutDuplicateNotifications(int failed)
    {
        var monitor = new CaptureMonitor();
        var service = new BatchDailyTask(failed);
        var job = new DailyJob(NullLogger<DailyJob>.Instance, service, monitor);
        var context = DispatchProxy.Create<IJobExecutionContext, ContextProxy>();
        ((ContextProxy)(object)context).Trigger = TriggerBuilder.Create().WithCronSchedule("0 0 8 * * ?").Build();
        using var cancellation = new CancellationTokenSource();
        await job.Execute(context, cancellation.Token);
        Assert.Equal(cancellation.Token, service.Token);
        Assert.Equal(failed == 0, context.GetIsSuccess());
        Assert.Contains($"失败 {failed}", context.Result?.ToString());
        Assert.Equal(0, monitor.Failures);
    }

    private sealed class BatchDailyTask(int failed) : IDailyTaskAppService, IAccountBatchAppService
    {
        public CancellationToken Token { get; private set; }
        public Task DoTaskAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AccountBatchResult> RunBatchAsync(CancellationToken cancellationToken = default)
        {
            Token = cancellationToken;
            return Task.FromResult(new AccountBatchResult(2, failed));
        }
    }

    private sealed class FailingDailyTask : IDailyTaskAppService
    {
        public bool Suppressed { get; private set; }

        public async Task DoTaskAsync(CancellationToken token = default)
        {
            await Task.Yield();
            Suppressed = TaskFailureNotificationScope.IsSuppressed;
            throw new InvalidOperationException("synthetic scheduled failure");
        }
    }

    private sealed class CaptureMonitor : ITaskFailureBatchMonitor
    {
        public int Batches { get; private set; }
        public int ActiveBatches { get; private set; }
        public int Failures { get; private set; }

        public IDisposable BeginBatch()
        {
            Batches++;
            ActiveBatches++;
            return new Lease(this);
        }

        public Task RecordFailureAsync(
            long? userId,
            string taskKey,
            CancellationToken token = default
        )
        {
            Assert.Equal("DailyTaskAppService", taskKey);
            Failures++;
            return Task.CompletedTask;
        }

        public Task FlushReadyAsync(CancellationToken token = default) => Task.CompletedTask;

        private sealed class Lease(CaptureMonitor owner) : IDisposable
        {
            public void Dispose() => owner.ActiveBatches--;
        }
    }

    public class ContextProxy : DispatchProxy
    {
        private readonly JobDataMap _data = new();
        private object? _result;
        public ITrigger Trigger { get; set; } = null!;

        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            method!.Name switch
            {
                "get_Trigger" => Trigger,
                "get_MergedJobDataMap" => _data,
                "get_Result" => _result,
                "set_Result" => _result = args![0],
                "get_FireInstanceId" => "synthetic-" + Guid.NewGuid().ToString("N"),
                _ => throw new NotSupportedException(method.Name),
            };
    }
}
