using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Ray.BiliBiliTool.Domain;
using Ray.BiliBiliTool.Infrastructure.EF;
using Xunit;

namespace Ray.BiliBiliTool.Web.IntegrationTests;

public class EpisodeReceiptMigrationTests
{
    [Fact]
    public async Task UpgradingVersion44PreservesLegacyRecordsWithoutAttributingAFlow()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Sqlite"] = "Data Source=:memory:",
        }).Build();
        await using var database = new BiliDbContext(config);
        await database.Database.OpenConnectionAsync();
        await database.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS bili_logs (id INTEGER PRIMARY KEY)");
        await database.Database.MigrateAsync("20260925090601_SyncModelAfterQuartz322");
        await database.Database.ExecuteSqlRawAsync("""
            INSERT INTO bili_task_records (UserId, TaskKey, TaskItemKey, RecordDate, Status, Message, "Trigger", CreatedAtUtc)
            VALUES (1001, 'VipBigPointAppService', 'ogvwatchnew', '2026-12-31', 'Success', '步骤：旧版执行记录', 'Manual', 0)
            """);
        await database.Database.MigrateAsync();
        await database.Database.MigrateAsync();
        var previous = await database.TaskRecords.AsNoTracking().SingleAsync();
        Assert.Equal(1001, previous.UserId);
        Assert.Equal("步骤：旧版执行记录", previous.Message);
        Assert.Null(previous.ExecutionMethod);
        database.TaskRecords.Add(new TaskRecord
        {
            UserId = 1002, TaskKey = previous.TaskKey, TaskItemKey = previous.TaskItemKey,
            RecordDate = previous.RecordDate, Status = TaskRecordStatus.Success,
            ExecutionMethod = TaskExecutionMethod.Tv, Trigger = TaskRecordTrigger.Scheduled,
        });
        await database.SaveChangesAsync();
        database.ChangeTracker.Clear();
        Assert.Equal(TaskExecutionMethod.Tv,
            (await database.TaskRecords.SingleAsync(record => record.UserId == 1002)).ExecutionMethod);
        Assert.Equal(2, await database.TaskRecords.CountAsync());
    }
}
