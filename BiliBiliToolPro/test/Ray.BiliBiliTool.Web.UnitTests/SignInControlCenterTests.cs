using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Ray.BiliBiliTool.Application.Contracts;
using Ray.BiliBiliTool.Application.Contracts.Tieba;
using Ray.BiliBiliTool.Domain;
using Ray.BiliBiliTool.Infrastructure.EF;
using Ray.BiliBiliTool.Web.Services.ControlCenter;

namespace Ray.BiliBiliTool.Web.UnitTests;

public class SignInControlCenterTests
{
    private const string DailyTaskKey = "DailyTaskAppService";

    [Fact]
    public async Task RunAsync_SubitemSuccessAndWholeTaskFailures_RunsDailyAndReportsOneFailedAccount()
    {
        using var fixture = new Fixture(
            Record(1, 1, TaskRecordStatus.Success, "DonateCoin"),
            Record(3, 1, TaskRecordStatus.Failed),
            Record(2, 1, TaskRecordStatus.Failed)
        );

        var report = await fixture.Center.RunAsync();

        var daily = Assert.Single(report.Tasks, task => task.TaskKey == DailyTaskKey);
        Assert.Equal(1, fixture.Daily.Calls);
        Assert.Equal(0, fixture.DisabledTasks.Calls);
        Assert.Equal(ControlCenterTaskStatus.Failed, daily.Status);
        Assert.Equal(1, daily.TotalAccounts);
        Assert.Equal(0, daily.SuccessAccounts);
        Assert.Equal(1, daily.FailedAccounts);
        Assert.Equal("failure-3", daily.Message);
        Assert.False(report.Success);
    }

    [Fact]
    public async Task RunAsync_WholeTaskSuccessBeforeLaterFailures_SkipsDailyAndCountsDistinctAccounts()
    {
        using var fixture = new Fixture(
            Record(1, 1, TaskRecordStatus.Failed),
            Record(2, 1, TaskRecordStatus.Success),
            Record(3, 1, TaskRecordStatus.Failed),
            Record(4, 1, TaskRecordStatus.Failed),
            Record(5, 2, TaskRecordStatus.Failed)
        );

        var report = await fixture.Center.RunAsync();

        var daily = Assert.Single(report.Tasks, task => task.TaskKey == DailyTaskKey);
        Assert.Equal(0, fixture.Daily.Calls);
        Assert.Equal(0, fixture.DisabledTasks.Calls);
        Assert.Equal(ControlCenterTaskStatus.AlreadyDone, daily.Status);
        Assert.Equal(2, daily.TotalAccounts);
        Assert.Equal(1, daily.SuccessAccounts);
        Assert.Equal(1, daily.FailedAccounts);
        Assert.True(report.Success);
    }

    private static TaskRecord Record(
        long id,
        long userId,
        TaskRecordStatus status,
        string? taskItemKey = null
    ) =>
        new()
        {
            Id = id,
            UserId = userId,
            TaskKey = DailyTaskKey,
            TaskItemKey = taskItemKey,
            Status = status,
            Message = status == TaskRecordStatus.Failed ? $"failure-{id}" : null,
        };

    private sealed class Fixture : IDbContextFactory<BiliDbContext>, IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly IConfiguration _configuration;

        public FakeTaskAppService Daily { get; } = new();
        public FakeTaskAppService DisabledTasks { get; } = new();
        public SignInControlCenter Center { get; }

        public Fixture(params TaskRecord[] records)
        {
            var connectionString =
                $"Data Source=control-center-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False";
            // Keep the isolated in-memory database alive across contexts.
            _connection = new SqliteConnection(connectionString);
            _connection.Open();
            _configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:Sqlite"] = connectionString,
                        ["DailyTaskConfig:IsEnable"] = "true",
                        ["VipPrivilegeConfig:IsEnable"] = "false",
                        ["MangaTaskConfig:IsEnable"] = "false",
                        ["MangaPrivilegeTaskConfig:IsEnable"] = "false",
                        ["Silver2CoinTaskConfig:IsEnable"] = "false",
                        ["LiveLotteryTaskConfig:IsEnable"] = "false",
                        ["ChargeTaskConfig:IsEnable"] = "false",
                        ["VipBigPointConfig:IsEnable"] = "false",
                        ["LiveFansMedalTaskConfig:IsEnable"] = "false",
                        ["UnfollowBatchedTaskConfig:IsEnable"] = "false",
                        ["TiebaTaskConfig:IsEnable"] = "false",
                    }
                )
                .Build();

            using var db = CreateDbContext();
            db.Database.EnsureCreated();
            var dateKey = DateTimeOffset.Now.ToString("yyyy-MM-dd");
            foreach (var record in records)
                record.RecordDate = dateKey;
            db.TaskRecords.AddRange(records);
            db.SaveChanges();

            Center = new SignInControlCenter(
                Daily,
                DisabledTasks,
                DisabledTasks,
                DisabledTasks,
                DisabledTasks,
                DisabledTasks,
                DisabledTasks,
                DisabledTasks,
                DisabledTasks,
                DisabledTasks,
                DisabledTasks,
                _configuration,
                this,
                NullLogger<SignInControlCenter>.Instance
            );
        }

        public BiliDbContext CreateDbContext() => new(_configuration);

        public void Dispose() => _connection.Dispose();
    }

    private sealed class FakeTaskAppService
        : IDailyTaskAppService,
            IVipPrivilegeTaskAppService,
            IMangaTaskAppService,
            IMangaPrivilegeTaskAppService,
            ISilver2CoinTaskAppService,
            ILiveLotteryTaskAppService,
            IChargeTaskAppService,
            IVipBigPointAppService,
            ILiveFansMedalAppService,
            IUnfollowBatchedTaskAppService,
            ITiebaTaskAppService
    {
        public int Calls { get; private set; }

        public Task DoTaskAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.CompletedTask;
        }

        public Task<TiebaRunSummary> RunAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new TiebaRunSummary([], false, "Synthetic Tieba result"));
        }
    }
}
