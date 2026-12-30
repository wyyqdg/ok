using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Quartz;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Application;
using Ray.BiliBiliTool.Application.Contracts;
using Ray.BiliBiliTool.Application.Contracts.Cookies;
using Ray.BiliBiliTool.Domain;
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
        public Task DoTaskAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public async Task DoTaskForAccountAsync(long userId, CancellationToken cancellationToken = default)
        {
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
            null!,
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
