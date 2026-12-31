using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Quartz;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.VipBigPoint;
using Ray.BiliBiliTool.Application;
using Ray.BiliBiliTool.Application.Contracts;
using Ray.BiliBiliTool.Application.Contracts.Cookies;
using Ray.BiliBiliTool.Config.SQLite;
using Ray.BiliBiliTool.Domain;
using Ray.BiliBiliTool.Domain.Tasks;
using Ray.BiliBiliTool.DomainService.Enhancements;
using Ray.BiliBiliTool.DomainService.Interfaces;
using Ray.BiliBiliTool.Infrastructure;
using Ray.BiliBiliTool.Infrastructure.Cookie;
using Ray.BiliBiliTool.Infrastructure.EF;
using Ray.BiliBiliTool.Web.Jobs;
using Ray.BiliBiliTool.Web.Services;
using Ray.BiliBiliTool.Web.Services.Pages.BiliAccount;
using Xunit;

namespace Ray.BiliBiliTool.Web.IntegrationTests;

public class TaskRecordWriterTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(
        AppContext.BaseDirectory,
        $"bilitool-test-{Guid.NewGuid():N}.db"
    );
    private readonly ServiceProvider _provider;
    private readonly IDbContextFactory<BiliDbContext> _factory;

    public TaskRecordWriterTests()
    {
        // BiliDbContext 的构造函数需要 IConfiguration，且连接串在 OnConfiguring 里从配置取，
        // 因此直接用 DI 构造工厂，而不是手搓 DbContextOptions。
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Sqlite"] = $"Data Source={_dbPath};Cache=Shared",
                }
            )
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddDbContextFactory<BiliDbContext>();
        _provider = services.BuildServiceProvider();
        _factory = _provider.GetRequiredService<IDbContextFactory<BiliDbContext>>();

        using var db = _factory.CreateDbContext();
        // 用 EnsureCreated 而不是 Migrate()：既有的 AddBiliLogs 迁移里有不带 ifExists 的
        // DropTable("bili_logs")，全新库从零 Migrate 会报 "no such table: bili_logs"（历史遗留问题，
        // 与本次改动无关，线上库已应用过全部迁移所以不受影响）。
        // 迁移本身是否能正确升级线上库，由「真实库副本」的验证步骤单独覆盖。
        db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _provider.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (File.Exists(_dbPath))
        {
            File.Delete(_dbPath);
        }
    }

    [Fact]
    public async Task RepeatedUidIsQueriedOnceWithoutChangingStoredAccountsOrTheirOrder()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["BiliBiliCookies:0"] = "DedeUserID=1001",
            ["BiliBiliCookies:1"] = "DedeUserID=1001",
            ["BiliBiliCookies:2"] = "DedeUserID=1002",
        }).Build();
        await using var schedule = new TestSchedule(config);
        var probe = new CaptureProbe();
        var today = CreateStatusService(config, schedule.Factory, probe);

        var local = await today.GetTodayStatusAsync(includeBili: false);
        var refreshed = await today.GetTodayStatusAsync(includeBili: true, forceRefresh: true);
        Assert.Equal(new[] { 0, 2 }, local.Select(account => account.Index));
        Assert.Equal(new long[] { 1001, 1002 }, refreshed.Select(account => account.UserId));
        Assert.Equal(new long[] { 1001, 1002 }, probe.Requested);
        var stored = await new BiliAccountPageWorkflow(config, null!).GetAllAccountsAsync();
        Assert.Equal(new[] { "1001", "1001", "1002" }, stored.Select(account => account.UserId));
    }

    [Fact]
    public async Task PausedScheduleBlocksAutomaticAndBatchRecoveryEvenAfterAnEarlierSnapshot()
    {
        const string key = "MangaTaskAppService";
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["BiliBiliCookies:0"] = "DedeUserID=1001",
            ["MangaTaskConfig:IsEnable"] = "true",
        }).Build();
        await using var schedule = new TestSchedule(config);
        var trigger = await schedule.AddDueAsync<MangaJob>(MangaJob.Key);
        var scheduler = await schedule.Factory.GetScheduler();
        var today = CreateStatusService(config, schedule.Factory, new CaptureProbe());
        async Task<TodayTaskItemDto> ReadAsync()
        {
            var account = Assert.Single(await today.GetTodayStatusAsync(includeBili: false));
            return Assert.Single(account.Groups.Single(group => group.TaskKey == key).Items);
        }

        Assert.True((await ReadAsync()).CanAutoRedo);
        await scheduler.PauseTrigger(trigger);
        var paused = await ReadAsync();
        Assert.Equal("计划已暂停", paused.StateText);
        Assert.False(paused.CanAutoRedo);
        Assert.False(paused.CanRedoInBatch(key));
        Assert.Equal(0, await today.RedoAllMissingAsync());
        var stale = await today.RedoAsync(1001, key, null, TaskRecordTrigger.Auto);
        Assert.False(stale.Success);
        Assert.True(stale.Skipped);
        Assert.Contains("计划", stale.Message);
        await using var db = await _factory.CreateDbContextAsync();
        Assert.Empty(db.TaskRecords);
        await scheduler.ResumeTrigger(trigger);
        Assert.True((await ReadAsync()).CanAutoRedo);

        var pauseDuringRefresh = new CaptureProbe(async () => await scheduler.PauseTrigger(trigger));
        var queued = CreateStatusService(config, schedule.Factory, pauseDuringRefresh);
        Assert.Equal(0, await queued.RedoAllForAccountAsync(1001));
        Assert.Equal(TriggerState.Paused, await scheduler.GetTriggerState(trigger));
        Assert.Empty(db.TaskRecords);
    }

    [Fact]
    public async Task RecordingFailureDoesNotExecuteTheSameActionTwiceInOneRecovery()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["BiliBiliCookies:0"] = "DedeUserID=1001;bili_jct=synthetic;SESSDATA=synthetic",
        }).Build();
        var activity = new ReportingRecoveryTask(false);
        using var services = new ServiceCollection().AddSingleton<IAccountTaskAppService>(activity).BuildServiceProvider();
        var cookies = new CookieStrFactory<BiliCookie>(config);
        var executor = new TaskRecoveryExecutor(cookies, config, null!, null!, null!, null!, services,
            NullLogger<TaskRecoveryExecutor>.Instance, new AllowGuard());
        var failingStore = new UnavailableStore();
        var writer = new TaskRecordWriter(failingStore, NullLogger<TaskRecordWriter>.Instance);
        var today = new TodayTaskService(cookies, config, _factory, null!, null!, null!, null!, null!, executor,
            writer, NullLogger<TodayTaskService>.Instance);

        await today.RedoAsync(1001, activity.TaskKey, null);
        Assert.Equal(1, activity.Calls);
        Assert.Equal(1, failingStore.Attempts);
        await using var db = await _factory.CreateDbContextAsync();
        Assert.Empty(db.TaskRecords);
    }

    private sealed class UnavailableStore : IDbContextFactory<BiliDbContext>
    {
        public int Attempts { get; private set; }

        public BiliDbContext CreateDbContext()
        {
            Attempts++;
            throw new InvalidOperationException("synthetic record storage outage");
        }
    }

    [Theory]
    [InlineData("ChargeTaskAppService")]
    [InlineData("UnfollowBatchedTaskAppService")]
    public async Task ActiveQuartzWriteIsNotPickedUpByAutomaticRecovery(string taskKey)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["BiliBiliCookies:0"] = "DedeUserID=1001",
            ["ChargeTaskConfig:IsEnable"] = "true",
            ["UnfollowBatchedTaskConfig:IsEnable"] = "true",
        }).Build();
        var activity = new HeldActivity();
        await using var schedule = new TestSchedule(config, activity);
        var scheduler = await schedule.Factory.GetScheduler();
        var charge = taskKey == "ChargeTaskAppService";
        var job = charge ? ChargeJob.Key : UnfollowBatchedJob.Key;
        var trigger = charge ? await schedule.AddDueAsync<ChargeJob>(job)
            : await schedule.AddDueAsync<UnfollowBatchedJob>(job);
        var today = CreateStatusService(config, schedule.Factory, new CaptureProbe());
        async Task<TodayTaskItemDto> ReadAsync()
        {
            var account = Assert.Single(await today.GetTodayStatusAsync(includeBili: false));
            return Assert.Single(account.Groups.Single(group => group.TaskKey == taskKey).Items);
        }

        Assert.True((await ReadAsync()).CanAutoRedo);
        try
        {
            await scheduler.Start();
            await scheduler.TriggerJob(job);
            await activity.Started.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal(TriggerState.Blocked, await scheduler.GetTriggerState(trigger));
            var active = await ReadAsync();
            Assert.False(active.CanAutoRedo);
            Assert.False(active.CanRedoInBatch(taskKey));
            var pending = await today.RedoAsync(1001, taskKey, null, TaskRecordTrigger.Auto);
            Assert.False(pending.Success);
            Assert.Contains("计划", pending.Message);
            await using var db = await _factory.CreateDbContextAsync();
            Assert.Empty(db.TaskRecords);
        }
        finally
        {
            activity.Release.TrySetResult();
        }
    }

    private sealed class HeldActivity : IChargeTaskAppService, IUnfollowBatchedTaskAppService
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task DoTaskAsync(CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            return Release.Task.WaitAsync(cancellationToken);
        }
    }

    [Fact]
    public async Task MissingIntervalTriggerReportsPartialSaveAndRetryUpdatesTheRealSchedule()
    {
        var config = new ConfigurationBuilder().AddSqlite($"Data Source={_dbPath}").Build();
        await using var schedule = new TestSchedule(config);
        var today = CreateStatusService(config, schedule.Factory, new CaptureProbe());
        var exception = await Assert.ThrowsAsync<AutoRecoverScheduleException>(() =>
            today.SaveAutoRecoverSettingsAsync(true, 7, 21));
        Assert.Contains("已保存", exception.Message);
        config.Reload();
        Assert.Equal(7, config.GetValue<int>("AutoRecoverConfig:IntervalHours"));
        Assert.Equal(21, config.GetValue<int>("AutoRecoverConfig:RecordRetentionDays"));

        var scheduler = await schedule.Factory.GetScheduler();
        var trigger = AutoRecoverJob.TriggerKeyValue;
        await scheduler.ScheduleJob(JobBuilder.Create<AutoRecoverJob>().WithIdentity(AutoRecoverJob.Key).Build(),
            TriggerBuilder.Create().WithIdentity(trigger).ForJob(AutoRecoverJob.Key)
                .WithSimpleSchedule(plan => plan.WithInterval(TimeSpan.FromHours(2)).RepeatForever()).Build());
        await today.SaveAutoRecoverSettingsAsync(true, 7, 21);
        var updated = Assert.IsAssignableFrom<ISimpleTrigger>(await scheduler.GetTrigger(trigger));
        Assert.Equal(TimeSpan.FromHours(7), updated.RepeatInterval);
        Assert.Equal(AutoRecoverJob.Key, updated.JobKey);
    }

    private TodayTaskService CreateStatusService(IConfiguration config, ISchedulerFactory scheduler, IBiliAccountProbe probe) =>
        new(new CookieStrFactory<BiliCookie>(new ConfigurationBuilder().Build()), config, _factory,
            scheduler, null!, null!, new BiliAccountPageWorkflow(config, null!), probe, null!,
            new TaskRecordWriter(_factory, NullLogger<TaskRecordWriter>.Instance), NullLogger<TodayTaskService>.Instance);

    [Fact]
    public async Task EnablingTvAfterSuccessfulGroupShowsOnlyTheMissingEpisodeAndRoutesItIndependently()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["BiliBiliCookies:0"] = "DedeUserID=1001",
            ["VipBigPointConfig:IsEnable"] = "true",
        }).Build();
        await using var schedule = new TestSchedule(config);
        var trigger = await schedule.AddDueAsync<VipBigPointJob>(VipBigPointJob.Key);
        var writer = new TaskRecordWriter(_factory, NullLogger<TaskRecordWriter>.Instance);
        const string points = TaskCatalog.VipPointTaskKey;
        const string episode = TaskCatalog.VipEpisodeItemKey;
        await writer.WriteAsync(1001, points, null, TaskRecordStatus.Success, "步骤：旧版整组成功", TaskRecordTrigger.Scheduled);
        var activity = new EpisodeFixture();
        using var services = new ServiceCollection().AddSingleton<IVipBigPointAppService>(activity).BuildServiceProvider();
        var cookies = new CookieStrFactory<BiliCookie>(config);
        var executor = new TaskRecoveryExecutor(cookies, config, null!, null!, null!, null!, services,
            NullLogger<TaskRecoveryExecutor>.Instance, new AllowGuard());
        var probe = new CaptureProbe { IsVip = true };
        var today = new TodayTaskService(cookies, config, _factory, schedule.Factory, null!, null!,
            new BiliAccountPageWorkflow(config, null!), probe, executor, writer, NullLogger<TodayTaskService>.Instance, activity);
        async Task<TodayTaskItemDto> ReadAsync(bool remote = true)
        {
            var account = Assert.Single(await today.GetTodayStatusAsync(remote));
            var group = account.Groups.Single(group => group.TaskKey == points);
            Assert.Equal(2, group.Items.Count);
            return group.Items.Single(item => item.ItemKey == episode);
        }

        var pending = await ReadAsync(false);
        Assert.True(pending.IsBiliPending);
        Assert.False(pending.CanRedo);
        Assert.Equal(0, activity.Queries);
        Assert.Equal("普通流程", (await ReadAsync()).Detail);
        config["VipBigPointConfig:EnableEnhancedOgvWatch"] = "true";
        var incomplete = await ReadAsync();
        Assert.Equal("TV 授权流程", incomplete.Detail);
        Assert.Equal(TodayTaskItemState.NotDone, incomplete.State);
        Assert.Null(incomplete.CompletedAt);
        Assert.Null(incomplete.ExecutionSummary);
        Assert.True(incomplete.CanRedo);
        Assert.True(incomplete.CanAutoRedo);
        Assert.Equal(1, await today.RedoAllForAccountAsync(1001));
        Assert.Equal(VipPointPart.Episode, Assert.Single(activity.Retries));
        Assert.Equal(TodayTaskItemState.NotDone, (await ReadAsync()).State);
        activity.Progress = (3, 1);
        var completed = await ReadAsync();
        Assert.Equal(TodayTaskItemState.Completed, completed.State);
        Assert.Null(completed.Receipt);
        Assert.Null(completed.CompletedAt);
        Assert.False(completed.CanRedo);
        Assert.Equal(0, await today.RedoAllMissingAsync());
        activity.Progress = (3, 0);
        Assert.Equal(TodayTaskItemState.Unknown, (await ReadAsync()).State);
        activity.Progress = null;
        var notIssued = await ReadAsync();
        Assert.Equal("未确认", notIssued.StateText);
        Assert.False(notIssued.CanRedo);
        Assert.False(notIssued.CanAutoRedo);
        activity.Fail = true;
        var unavailable = await ReadAsync();
        Assert.Equal(TodayTaskItemState.Unknown, unavailable.State);
        Assert.False(unavailable.CanRedo);
        Assert.DoesNotContain("synthetic failure", unavailable.Detail);
        activity.Fail = false;
        activity.Progress = (1, 0);
        probe.IsVip = false;
        var queries = activity.Queries;
        Assert.Equal("非大会员", (await ReadAsync()).StateText);
        probe.IsVip = true;
        await (await schedule.Factory.GetScheduler()).PauseTrigger(trigger);
        Assert.Equal("计划已暂停", (await ReadAsync()).StateText);
        Assert.True((await today.RedoAsync(1001, points, episode)).Skipped);
        Assert.Equal(queries, activity.Queries);
        Assert.Single(activity.Retries);
        await using var db = await _factory.CreateDbContextAsync();
        Assert.Equal(1, await db.TaskRecords.CountAsync(record => record.TaskItemKey == episode));
        Assert.Equal(1, await db.TaskRecords.CountAsync(record => record.TaskItemKey == null));
    }

    [Theory]
    [InlineData(TaskRecordTrigger.Manual, TaskExecutionMethod.Standard)]
    [InlineData(TaskRecordTrigger.Auto, TaskExecutionMethod.Tv)]
    public async Task EpisodeHistorySurvivesSettingChangesAndSkippedRechecks(
        TaskRecordTrigger trigger, TaskExecutionMethod method)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["BiliBiliCookies:0"] = "DedeUserID=1001",
            ["BiliBiliCookies:1"] = "DedeUserID=1002",
            ["VipBigPointConfig:IsEnable"] = "true",
            ["VipBigPointConfig:EnableEnhancedOgvWatch"] = (method == TaskExecutionMethod.Tv).ToString(),
        }).Build();
        await using var schedule = new TestSchedule(config);
        await schedule.AddDueAsync<VipBigPointJob>(VipBigPointJob.Key);
        const string points = TaskCatalog.VipPointTaskKey;
        const string episode = TaskCatalog.VipEpisodeItemKey;
        var receipt = new TaskExecutionReceipt(method, DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        var activity = new EpisodeFixture { Confirmation = receipt };
        using var services = new ServiceCollection().AddSingleton<IVipBigPointAppService>(activity).BuildServiceProvider();
        var writer = new TaskRecordWriter(_factory, NullLogger<TaskRecordWriter>.Instance);
        TodayTaskService CreatePanel()
        {
            var cookies = new CookieStrFactory<BiliCookie>(config);
            var executor = new TaskRecoveryExecutor(cookies, config, null!, null!, null!, null!, services,
                NullLogger<TaskRecoveryExecutor>.Instance, new AllowGuard());
            return new TodayTaskService(cookies, config, _factory, schedule.Factory, null!, null!,
                new BiliAccountPageWorkflow(config, null!), new CaptureProbe { IsVip = true }, executor, writer,
                NullLogger<TodayTaskService>.Instance, activity);
        }

        var first = await CreatePanel().RedoAsync(1001, points, episode, trigger);
        Assert.True(first.Success);
        Assert.Contains(receipt.MethodLabel, first.Message);
        activity.Progress = (3, 1);
        activity.Skip = true;
        config["VipBigPointConfig:EnableEnhancedOgvWatch"] = (method != TaskExecutionMethod.Tv).ToString();
        var panel = CreatePanel();
        var recheck = await panel.RedoAsync(1001, points, episode, TaskRecordTrigger.Auto);
        Assert.True(recheck.Skipped);
        await writer.WriteAsync(1002, points, episode, TaskRecordStatus.Success, "旧记录：TV 授权", TaskRecordTrigger.Scheduled);
        await writer.WriteAsync(1002, points, episode, TaskRecordStatus.Failed, "失败", TaskRecordTrigger.Auto, receipt: receipt);
        await writer.WriteAsync(1002, points, episode, TaskRecordStatus.Success, "昨天", TaskRecordTrigger.Scheduled,
            receipt: receipt with { ConfirmedAtUtc = receipt.ConfirmedAtUtc.AddDays(-1) });
        var accounts = await panel.GetTodayStatusAsync(true, true);
        TodayTaskItemDto Watch(long userId) => accounts.Single(account => account.UserId == userId)
            .Groups.Single(group => group.TaskKey == points).Items.Single(item => item.ItemKey == episode);
        var confirmed = Watch(1001);
        Assert.Equal(TodayTaskItemState.Completed, confirmed.State);
        Assert.Equal(receipt, confirmed.Receipt);
        Assert.Equal(receipt.ConfirmedAtUtc, confirmed.CompletedAt);
        Assert.Equal(trigger == TaskRecordTrigger.Auto ? 1 : 0, confirmed.AutoAttempts);
        Assert.Equal(method == TaskExecutionMethod.Tv ? "普通流程" : "TV 授权流程", confirmed.Detail);
        Assert.Null(Watch(1002).Receipt);
        Assert.Null(Watch(1002).CompletedAt);
        await using var db = await _factory.CreateDbContextAsync();
        var stored = await db.TaskRecords.SingleAsync(row => row.UserId == 1001);
        Assert.Equal(method, stored.ExecutionMethod);
        Assert.Equal(trigger, stored.Trigger);
        Assert.Equal(receipt.ConfirmedAtUtc, stored.CreatedAtUtc);
        Assert.Null((await db.TaskRecords.SingleAsync(row => row.Status == TaskRecordStatus.Failed)).ExecutionMethod);
    }

    private sealed class EpisodeFixture : IVipBigPointDomainService, IVipBigPointAppService
    {
        public TaskExecutionReceipt? Confirmation { get; init; }
        public bool Skip { get; set; }
        public int Queries { get; private set; }
        public bool Fail { get; set; }
        public (int State, int Count)? Progress { get; set; } = (1, 0);
        public List<VipPointPart> Retries { get; } = [];

        public Task<VipBigPointCombine> GetCombineAsync(BiliCookie cookie)
        {
            Queries++;
            if (Fail) throw new InvalidOperationException("synthetic failure");
            var module = new ModuleItem { module_title = "日常任务" };
            if (Progress is { } current) module.common_task_item.Add(new CommonTaskItem
            {
                title = "观看剧集", task_code = "ogvwatchnew", state = current.State, complete_times = current.Count,
            });
            return Task.FromResult(new VipBigPointCombine
            {
                point_info = new(0, 0, 0, 0), Task_info = new() { Modules = [module] },
            });
        }

        public Task RetryPartAsync(long userId, VipPointPart part, CancellationToken token)
        {
            Assert.Equal(1001, userId);
            Retries.Add(part);
            if (Skip)
                TaskStepAccumulator.Record(VipEpisodeMission.StepName, TaskStepStatus.Skipped);
            else if (Confirmation is not null)
                TaskStepAccumulator.Record(VipEpisodeMission.StepName, TaskStepStatus.Succeeded, receipt: Confirmation);
            return Task.CompletedTask;
        }

        public Task DoTaskAsync(CancellationToken token = default) => throw new NotSupportedException();
        public Task VipExpressAsync(BiliCookie cookie) => throw new NotSupportedException();
        public Task SignAsync(BiliCookie cookie) => throw new NotSupportedException();
        public Task ReceiveDailyMissionsAsync(VipBigPointCombine info, BiliCookie cookie) => throw new NotSupportedException();
        public Task ReceiveAndCompleteAsync(VipBigPointCombine info, string module, string code, BiliCookie cookie,
            Func<string, BiliCookie, Task<bool>> complete) => throw new NotSupportedException();
        public Task<bool> CompleteAsync(string code, BiliCookie cookie) => throw new NotSupportedException();
        public Task<bool> CompleteViewAsync(string code, BiliCookie cookie) => throw new NotSupportedException();
        public Task<bool> CompleteViewVipMallAsync(string code, BiliCookie cookie) => throw new NotSupportedException();
        public Task<bool> CompleteV2Async(string code, BiliCookie cookie) => throw new NotSupportedException();
    }

    private sealed class CaptureProbe(Func<Task>? onProbe = null) : IBiliAccountProbe
    {
        public bool? IsVip { get; set; }
        public List<long> Requested { get; } = [];

        public Task<BiliAccountProbeResult> ProbeAsync(long userId, bool force = false,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public async Task<Dictionary<long, BiliAccountProbeResult>> ProbeManyAsync(IEnumerable<long> userIds,
            bool force = false, CancellationToken cancellationToken = default)
        {
            Requested.AddRange(userIds);
            if (onProbe is not null) await onProbe();
            return Requested.Distinct().ToDictionary(id => id,
                id => new BiliAccountProbeResult(true, $"Test {id}", 3, null, DateTimeOffset.UtcNow) { IsVip = IsVip });
        }
    }

    private sealed class TestSchedule : IAsyncDisposable
    {
        private readonly ServiceProvider _services;
        public ISchedulerFactory Factory { get; }

        public TestSchedule(IConfiguration configuration, HeldActivity? activity = null)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton(configuration);
            if (activity is not null)
            {
                services.AddSingleton<IChargeTaskAppService>(activity);
                services.AddSingleton<IUnfollowBatchedTaskAppService>(activity);
            }
            services.AddQuartz();
            _services = services.BuildServiceProvider();
            Factory = _services.GetRequiredService<ISchedulerFactory>();
        }

        public async Task<TriggerKey> AddDueAsync<TJob>(JobKey key) where TJob : IJob
        {
            var scheduler = await Factory.GetScheduler();
            var offset = TimeSpan.FromHours(12 - DateTimeOffset.UtcNow.Hour);
            var zone = TimeZoneInfo.CreateCustomTimeZone("due-test", offset, "due-test", "due-test");
            var trigger = TriggerBuilder.Create().ForJob(key)
                .WithCronSchedule("0 0 1 * * ?", plan => plan.InTimeZone(zone)).Build();
            await scheduler.ScheduleJob(JobBuilder.Create<TJob>().WithIdentity(key).Build(), trigger);
            return trigger.Key;
        }

        public async ValueTask DisposeAsync()
        {
            var scheduler = await Factory.GetScheduler();
            await scheduler.Shutdown();
            await _services.DisposeAsync();
        }
    }

    [Fact]
    public async Task ChargeRecoveryUsesTriggerDayAndRechecksWritesAfterTheStatusSnapshot()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["BiliBiliCookies:0"] = "DedeUserID=1001",
            ["ChargeTaskConfig:IsEnable"] = "true",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(config);
        services.AddQuartz();
        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<ISchedulerFactory>();
        var scheduler = await factory.GetScheduler();
        try
        {
            const string key = "ChargeTaskAppService";
            var now = DateTimeOffset.UtcNow;
            var offset = TimeSpan.FromHours(12 - now.Hour);
            var zone = TimeZoneInfo.CreateCustomTimeZone("charge-test", offset, "charge-test", "charge-test");
            var start = new DateTimeOffset(now.ToOffset(offset).Date, offset).ToUniversalTime();
            await scheduler.ScheduleJob(
                JobBuilder.Create<ChargeJob>().WithIdentity(ChargeJob.Key).Build(),
                TriggerBuilder.Create().ForJob(ChargeJob.Key)
                    .WithCronSchedule("0 0 1 * * ?", schedule => schedule.InTimeZone(zone)).Build());
            var today = new TodayTaskService(new CookieStrFactory<BiliCookie>(config), config, _factory,
                factory, null!, null!, new BiliAccountPageWorkflow(config, null!), null!, null!, null!,
                NullLogger<TodayTaskService>.Instance);
            async Task<TodayTaskItemDto> ReadAsync()
            {
                var account = Assert.Single(await today.GetTodayStatusAsync(includeBili: false));
                return Assert.Single(account.Groups.Single(group => group.TaskKey == key).Items);
            }

            await using var db = await _factory.CreateDbContextAsync();
            db.TaskRecords.Add(new TaskRecord
            {
                UserId = 1001, TaskKey = key, Status = TaskRecordStatus.Success,
                RecordDate = DateTimeOffset.Now.ToString("yyyy-MM-dd"), CreatedAtUtc = start.AddSeconds(-1),
            });
            await db.SaveChangesAsync();
            var missed = await ReadAsync();
            Assert.True(missed.CanAutoRedo);
            Assert.True(missed.CanRedoInBatch(key));

            db.TaskRecords.Add(new TaskRecord
            {
                UserId = 1001, TaskKey = key, Status = TaskRecordStatus.Failed,
                RecordDate = DateTimeOffset.Now.AddDays(-1).ToString("yyyy-MM-dd"), CreatedAtUtc = start,
            });
            await db.SaveChangesAsync();
            var retry = await today.RedoAsync(1001, key, null, TaskRecordTrigger.Auto);
            Assert.False(retry.Success);
            Assert.Contains("已有执行记录", retry.Message);
            var attempted = await ReadAsync();
            Assert.Equal(TodayTaskItemState.Failed, attempted.State);
            Assert.True(attempted.CanRedo);
            Assert.False(attempted.CanAutoRedo);
            Assert.False(attempted.CanRedoInBatch(key));
            Assert.Equal(2, await db.TaskRecords.CountAsync());
        }
        finally
        {
            await scheduler.Shutdown();
        }
    }

    [Fact]
    public async Task WriteAsync_SuccessfulTask_PersistsAccountAndDate()
    {
        var writer = new TaskRecordWriter(_factory, NullLogger<TaskRecordWriter>.Instance);

        await writer.WriteAsync(
            1001,
            "DailyTaskAppService",
            "DonateCoin",
            TaskRecordStatus.Success,
            null,
            TaskRecordTrigger.Manual
        );

        await using var db = await _factory.CreateDbContextAsync();
        var record = Assert.Single(db.TaskRecords.Where(r => r.UserId == 1001));
        Assert.Equal("DailyTaskAppService", record.TaskKey);
        Assert.Equal("DonateCoin", record.TaskItemKey);
        Assert.Equal(TaskRecordStatus.Success, record.Status);
        Assert.Equal(TaskRecordTrigger.Manual, record.Trigger);
        Assert.Equal(DateTimeOffset.Now.ToString("yyyy-MM-dd"), record.RecordDate);
    }

    [Fact]
    public async Task WriteAsync_MessageOver512Characters_TruncatesTo512Characters()
    {
        var writer = new TaskRecordWriter(_factory, NullLogger<TaskRecordWriter>.Instance);
        var longMessage = new string('错', 600);

        await writer.WriteAsync(
            1002,
            "DailyTaskAppService",
            null,
            TaskRecordStatus.Failed,
            longMessage,
            TaskRecordTrigger.Scheduled
        );

        await using var db = await _factory.CreateDbContextAsync();
        var record = Assert.Single(db.TaskRecords.Where(r => r.UserId == 1002));
        Assert.Equal(512, record.Message!.Length);
        Assert.Equal(longMessage[..512], record.Message);
    }

    [Theory]
    [InlineData(511)]
    [InlineData(512)]
    public async Task WriteAsync_MessageAtOrBelowLimit_PreservesAllCharacters(int length)
    {
        var writer = new TaskRecordWriter(_factory, NullLogger<TaskRecordWriter>.Instance);
        var message = new string('a', length);

        await writer.WriteAsync(
            1003,
            "DailyTaskAppService",
            null,
            TaskRecordStatus.Failed,
            message,
            TaskRecordTrigger.Manual
        );

        await using var db = await _factory.CreateDbContextAsync();
        Assert.Equal(message, Assert.Single(db.TaskRecords).Message);
    }

    [Fact]
    public async Task WriteAsync_RedactsCredentialsAndKeepsTheStepSummary()
    {
        var writer = new TaskRecordWriter(_factory, NullLogger<TaskRecordWriter>.Instance);
        await writer.WriteAsync(1001, "MangaTaskAppService", null, TaskRecordStatus.Failed,
            "步骤：成功 1 / 跳过 0 / 失败 1；请求：失败（access_key=synthetic-private-token）",
            TaskRecordTrigger.Manual);
        await using var db = await _factory.CreateDbContextAsync();
        var message = Assert.Single(db.TaskRecords).Message;
        Assert.StartsWith("步骤：", message);
        Assert.DoesNotContain("-private-token", message);
        Assert.Contains("***", message);
    }

    [Fact]
    public async Task ScheduledCookieExpiryRemainsASeparateGuardRejectionWithoutDuplicateTaskReminders()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["BiliBiliCookies:0"] = "DedeUserID=1001;bili_jct=synthetic;SESSDATA=synthetic",
        }).Build();
        var monitor = new CaptureMonitor();
        var writer = new TaskRecordWriter(_factory, NullLogger<TaskRecordWriter>.Instance, monitor);
        using var services = new ServiceCollection().AddSingleton<ITaskRecordWriter>(writer).BuildServiceProvider();
        var previous = Global.ServiceProviderRoot;
        try
        {
            Global.ServiceProviderRoot = services;
            var activity = new GuardedScheduledTask(configuration);
            await activity.DoTaskAsync();
            await activity.DoTaskAsync();
            Assert.Empty(monitor.TaskKeys);
            await using var db = await _factory.CreateDbContextAsync();
            var records = await db.TaskRecords.ToListAsync();
            Assert.Equal(2, records.Count);
            Assert.All(records, record =>
            {
                Assert.Equal(TaskRecordStatus.Failed, record.Status);
                Assert.Equal("Cookie 已过期，本次活动已跳过，请在账号管理中重新登录", record.Message);
            });
        }
        finally
        {
            Global.ServiceProviderRoot = previous;
        }
    }

    private sealed class GuardedScheduledTask(IConfiguration configuration) : BaseMultiAccountsAppService(
        NullLogger.Instance, new CookieStrFactory<BiliCookie>(configuration), null!, configuration, new ExpiredGuard())
    {
        protected override Task DoTaskAccountAsync(BiliCookie cookie, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Expired credentials must prevent account activities");
    }

    private sealed class ExpiredGuard : ICookieTaskGuard
    {
        public Task EnsureValidAsync(string userId, string cookie, CancellationToken cancellationToken = default) =>
            Task.FromException(new InvalidOperationException("Cookie 已过期，本次活动已跳过，请在账号管理中重新登录"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RedoAsync_PersistsAllStepResultsIncludingSuppressedFailures(bool failed)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["BiliBiliCookies:0"] = "DedeUserID=1001;bili_jct=synthetic;SESSDATA=synthetic",
        }).Build();
        using var services = new ServiceCollection().AddSingleton<IAccountTaskAppService>(new ReportingRecoveryTask(failed)).BuildServiceProvider();
        var cookies = new CookieStrFactory<BiliCookie>(config);
        var executor = new TaskRecoveryExecutor(cookies, config, null!, null!, null!, null!, services,
            NullLogger<TaskRecoveryExecutor>.Instance, new AllowGuard());
        var writer = new TaskRecordWriter(_factory, NullLogger<TaskRecordWriter>.Instance);
        var today = new TodayTaskService(cookies, config, _factory, null!, null!, null!, null!, null!, executor, writer,
            NullLogger<TodayTaskService>.Instance);
        var result = await today.RedoAsync(1001, "MangaTaskAppService", null);
        Assert.Equal(!failed, result.Success);
        await using var db = await _factory.CreateDbContextAsync();
        var record = Assert.Single(db.TaskRecords);
        Assert.Equal(failed ? TaskRecordStatus.Failed : TaskRecordStatus.Success, record.Status);
        Assert.Contains("漫画签到：成功", record.Message);
        Assert.Contains("漫画阅读：跳过", record.Message);
        Assert.Equal(failed, record.Message!.Contains("读取权益：失败"));
    }

    private sealed class ReportingRecoveryTask(bool failed) : IAccountTaskAppService
    {
        public string TaskKey => "MangaTaskAppService";
        public int Calls { get; private set; }
        public Task DoTaskAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public async Task DoTaskForAccountAsync(long userId, CancellationToken cancellationToken = default)
        {
            Calls++;
            using var account = new TaskExecutionFailureScope();
            await Task.Yield();
            Ray.BiliBiliTool.Domain.Tasks.TaskStepAccumulator.Record("漫画签到", Ray.BiliBiliTool.Domain.Tasks.TaskStepStatus.Succeeded);
            Ray.BiliBiliTool.Domain.Tasks.TaskStepAccumulator.Record("漫画阅读", Ray.BiliBiliTool.Domain.Tasks.TaskStepStatus.Skipped, "未配置目标");
            if (failed)
                Ray.BiliBiliTool.Domain.Tasks.TaskStepAccumulator.Record("读取权益", Ray.BiliBiliTool.Domain.Tasks.TaskStepStatus.Failed, "服务端未确认");
        }
    }

    [Fact]
    public async Task FailedRecordsEnterSummary_SuccessAndCookieExpiryDoNot()
    {
        var monitor = new CaptureMonitor();
        var writer = new TaskRecordWriter(_factory, NullLogger<TaskRecordWriter>.Instance, monitor);
        await writer.WriteAsync(
            1001,
            "DailyTaskAppService",
            null,
            TaskRecordStatus.Success,
            null,
            TaskRecordTrigger.Scheduled
        );
        await writer.WriteAsync(
            1001,
            "DailyTaskAppService",
            null,
            TaskRecordStatus.Failed,
            "Cookie 已过期，本次活动已跳过，请在账号管理中重新登录",
            TaskRecordTrigger.Scheduled
        );
        await writer.WriteAsync(
            1001,
            "MangaTaskAppService",
            null,
            TaskRecordStatus.Failed,
            "synthetic error containing private details",
            TaskRecordTrigger.Scheduled
        );
        Assert.Equal("MangaTaskAppService", Assert.Single(monitor.TaskKeys));
    }

    [Theory]
    [InlineData(TaskRecordTrigger.Manual)]
    [InlineData(TaskRecordTrigger.Auto)]
    public async Task RecoveryFailures_KeepExecutionRecordsWithoutQueuingReminders(
        TaskRecordTrigger trigger
    )
    {
        var monitor = new CaptureMonitor();
        var writer = new TaskRecordWriter(_factory, NullLogger<TaskRecordWriter>.Instance, monitor);
        await writer.WriteAsync(
            1001,
            "MangaTaskAppService",
            null,
            TaskRecordStatus.Failed,
            "synthetic recovery failure",
            trigger
        );
        Assert.Empty(monitor.TaskKeys);
        await using var db = await _factory.CreateDbContextAsync();
        var record = Assert.Single(db.TaskRecords);
        Assert.Equal(trigger, record.Trigger);
        Assert.Equal(TaskRecordStatus.Failed, record.Status);
        Assert.Equal("synthetic recovery failure", record.Message);
    }

    [Fact]
    public async Task ManualExecutionScope_AlsoExcludesNestedScheduledRecords()
    {
        var monitor = new CaptureMonitor();
        var writer = new TaskRecordWriter(_factory, NullLogger<TaskRecordWriter>.Instance, monitor);
        using (new TaskFailureNotificationScope(suppress: true))
            await writer.WriteAsync(
                1001,
                "MangaTaskAppService",
                null,
                TaskRecordStatus.Failed,
                "synthetic failure",
                TaskRecordTrigger.Scheduled
            );
        Assert.Empty(monitor.TaskKeys);
        await writer.WriteAsync(
            1001,
            "DailyTaskAppService",
            null,
            TaskRecordStatus.Failed,
            "synthetic failure",
            TaskRecordTrigger.Scheduled
        );
        Assert.Equal("DailyTaskAppService", Assert.Single(monitor.TaskKeys));
        await using var db = await _factory.CreateDbContextAsync();
        Assert.Equal(2, await db.TaskRecords.CountAsync());
    }

    [Theory]
    [InlineData(TaskRecordTrigger.Manual)]
    [InlineData(TaskRecordTrigger.Auto)]
    public async Task RedoAsync_SuppressesNestedRemindersAndPreservesFailureResult(
        TaskRecordTrigger trigger
    )
    {
        var monitor = new CaptureMonitor();
        var writer = new TaskRecordWriter(_factory, NullLogger<TaskRecordWriter>.Instance, monitor);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["BiliBiliCookies:0"] =
                        "DedeUserID=1001; bili_jct=synthetic; SESSDATA=synthetic",
                }
            )
            .Build();
        using var services = new ServiceCollection()
            .AddSingleton<IAccountTaskAppService>(new FailingRecoveryTask())
            .BuildServiceProvider();
        await using var schedule = new TestSchedule(config);
        await schedule.AddDueAsync<MangaJob>(MangaJob.Key);
        var cookies = new CookieStrFactory<BiliCookie>(config);
        var executor = new TaskRecoveryExecutor(
            cookies,
            config,
            null!,
            null!,
            null!,
            null!,
            services,
            NullLogger<TaskRecoveryExecutor>.Instance,
            new AllowGuard()
        );
        var today = new TodayTaskService(
            cookies,
            config,
            _factory,
            schedule.Factory,
            null!,
            null!,
            null!,
            null!,
            executor,
            writer,
            NullLogger<TodayTaskService>.Instance
        );
        var result = await today.RedoAsync(1001, "MangaTaskAppService", null, trigger);
        Assert.False(result.Success);
        Assert.Empty(monitor.TaskKeys);
        Assert.False(TaskFailureNotificationScope.IsSuppressed);
        await using var db = await _factory.CreateDbContextAsync();
        var record = Assert.Single(db.TaskRecords);
        Assert.Equal(trigger, record.Trigger);
        Assert.Equal(TaskRecordStatus.Failed, record.Status);
        Assert.Contains("synthetic recovery failure", result.Message);
    }

    private sealed class FailingRecoveryTask : IAccountTaskAppService
    {
        public string TaskKey => "MangaTaskAppService";

        public Task DoTaskAsync(CancellationToken token = default) =>
            throw new NotSupportedException();

        public async Task DoTaskForAccountAsync(long userId, CancellationToken token = default)
        {
            await Task.Yield();
            Assert.True(TaskFailureNotificationScope.IsSuppressed);
            throw new InvalidOperationException("synthetic recovery failure");
        }
    }

    private sealed class AllowGuard : ICookieTaskGuard
    {
        public Task EnsureValidAsync(
            string userId,
            string cookie,
            CancellationToken token = default
        ) => Task.CompletedTask;
    }

    private sealed class CaptureMonitor : ITaskFailureBatchMonitor
    {
        public List<string> TaskKeys { get; } = [];

        public IDisposable BeginBatch() => throw new NotSupportedException();

        public Task RecordFailureAsync(
            long? userId,
            string taskKey,
            CancellationToken token = default
        )
        {
            TaskKeys.Add(taskKey);
            return Task.CompletedTask;
        }

        public Task FlushReadyAsync(CancellationToken token = default) => Task.CompletedTask;
    }
}
