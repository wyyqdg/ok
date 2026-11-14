using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Quartz;
using Ray.BiliBiliTool.Web.Jobs;

namespace Ray.BiliBiliTool.Web.UnitTests;

public class SchedulerConfigurationStartupTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartingAsync_AppliesGlobalAndPerTaskSchedulingPolicies(bool enableCronJobs)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["SchedulerConfig:EnableCronJobs"] = "false",
                    ["DailyTaskConfig:IsEnable"] = "true",
                    ["ChargeTaskConfig:IsEnable"] = "false",
                }
            )
            .Build();
        var services = new ServiceCollection();
        services.AddQuartz(options =>
        {
            options.ConfigureScheduler(schedulerOptions =>
                schedulerOptions.InstanceName = $"scheduler-policy-{Guid.NewGuid():N}"
            );
            options.UseInMemoryStore();
            options.UseDefaultThreadPool(1);
        });
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<ISchedulerFactory>();
        var scheduler = await factory.GetScheduler();

        try
        {
            foreach (var jobKey in new[] { DailyJob.Key, ChargeJob.Key })
            {
                await scheduler.ScheduleJob(
                    JobBuilder.Create<NoOpJob>().WithIdentity(jobKey).Build(),
                    TriggerBuilder
                        .Create()
                        .ForJob(jobKey)
                        .WithIdentity($"{jobKey}.Cron.Trigger", Constants.BiliJobGroup)
                        .WithCronSchedule("0 0 0 1 1 ?")
                        .Build()
                );
            }
            await scheduler.ScheduleJob(
                JobBuilder.Create<NoOpJob>().WithIdentity(AutoRecoverJob.Key).Build(),
                TriggerBuilder
                    .Create()
                    .ForJob(AutoRecoverJob.Key)
                    .WithIdentity(AutoRecoverJob.TriggerKeyValue)
                    .StartAt(DateTimeOffset.UtcNow.AddYears(1))
                    .WithSimpleSchedule(options =>
                        options.WithInterval(TimeSpan.FromHours(2)).RepeatForever()
                    )
                    .Build()
            );
            var defaultTriggerKey = new TriggerKey("default-group-interval");
            await scheduler.ScheduleJob(
                TriggerBuilder
                    .Create()
                    .ForJob(AutoRecoverJob.Key)
                    .WithIdentity(defaultTriggerKey)
                    .StartAt(DateTimeOffset.UtcNow.AddYears(1))
                    .WithSimpleSchedule(options =>
                        options.WithInterval(TimeSpan.FromHours(2)).RepeatForever()
                    )
                    .Build()
            );
            await scheduler.PauseAll();
            var startup = new SchedulerConfigurationStartup(factory, configuration);
            await startup.StartingAsync(CancellationToken.None);
            Assert.Equal(
                TriggerState.Paused,
                await scheduler.GetTriggerState(AutoRecoverJob.TriggerKeyValue)
            );

            configuration["SchedulerConfig:EnableCronJobs"] = enableCronJobs.ToString();
            await startup.StartingAsync(CancellationToken.None);

            var expectedState = enableCronJobs ? TriggerState.Normal : TriggerState.Paused;
            Assert.Equal(
                expectedState,
                await scheduler.GetTriggerState(
                    new TriggerKey($"{DailyJob.Key}.Cron.Trigger", Constants.BiliJobGroup)
                )
            );
            Assert.Equal(
                TriggerState.Paused,
                await scheduler.GetTriggerState(
                    new TriggerKey($"{ChargeJob.Key}.Cron.Trigger", Constants.BiliJobGroup)
                )
            );
            Assert.Equal(
                expectedState,
                await scheduler.GetTriggerState(AutoRecoverJob.TriggerKeyValue)
            );
            Assert.Equal(expectedState, await scheduler.GetTriggerState(defaultTriggerKey));

            var newTriggerKey = new TriggerKey("after-toggle", Constants.BiliJobGroup);
            await scheduler.ScheduleJob(
                TriggerBuilder
                    .Create()
                    .ForJob(DailyJob.Key)
                    .WithIdentity(newTriggerKey)
                    .StartAt(DateTimeOffset.UtcNow.AddYears(1))
                    .Build()
            );
            Assert.Equal(expectedState, await scheduler.GetTriggerState(newTriggerKey));

            await scheduler.TriggerJob(DailyJob.Key);
            var manualTrigger = Assert.Single(
                await scheduler.GetTriggersOfJob(DailyJob.Key),
                trigger => trigger.Key.Group == TriggerKey.DefaultGroup
            );
            Assert.Equal(TriggerState.Normal, await scheduler.GetTriggerState(manualTrigger.Key));
        }
        finally
        {
            await scheduler.Shutdown();
        }
    }

    private sealed class NoOpJob : IJob
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken
        ) => ValueTask.CompletedTask;
    }
}
