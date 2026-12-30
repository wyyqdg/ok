using BlazingQuartz.Core.History;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Ray.BiliBiliTool.Domain;
using Ray.BiliBiliTool.Infrastructure.EF;
using Xunit;

namespace Ray.BiliBiliTool.Web.IntegrationTests;

public sealed class ExecutionLogCompatibilityTests : IAsyncLifetime
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bili-log-compat-" + Guid.NewGuid().ToString("N"));
    private BiliDbContext _database = null!;
    private ExecutionLogStore _store = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_directory);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Sqlite"] = "Data Source=" + Path.Combine(_directory, "history.db") + ";Pooling=False",
        }).Build();
        _database = new BiliDbContext(configuration);
        await _database.Database.ExecuteSqlRawAsync("CREATE TABLE IF NOT EXISTS bili_logs (id INTEGER PRIMARY KEY)");
        await _database.Database.MigrateAsync();
        _store = new ExecutionLogStore(NullLogger<ExecutionLogStore>.Instance, _database, new BaseExecutionLogRawSqlProvider());
    }

    [Fact]
    public async Task CleanupUsesTheMigratedTimestampMappingAndKeepsRecentRecordsAndDetails()
    {
        var cutoff = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(-4));
        _database.ExecutionLogs.AddRange(
            Entry("expired", cutoff.AddDays(-2)),
            Entry("boundary", cutoff),
            Entry("recent", DateTimeOffset.UtcNow));
        await _database.SaveChangesAsync();
        _database.ChangeTracker.Clear();

        Assert.Equal(1, await _store.DeleteLogsByDays(3));
        var remaining = await _database.ExecutionLogs.Include(log => log.ExecutionLogDetail)
            .OrderBy(log => log.RunInstanceId).ToListAsync();
        Assert.Equal(new[] { "boundary", "recent" }, remaining.Select(log => log.RunInstanceId));
        Assert.All(remaining, log => Assert.Equal(log.RunInstanceId, log.ExecutionLogDetail?.ExecutionDetails));
        await using var command = _database.Database.GetDbConnection().CreateCommand();
        await _database.Database.OpenConnectionAsync();
        command.CommandText = "SELECT COUNT(*) FROM bili_execution_log_details";
        Assert.Equal(2L, (long)(await command.ExecuteScalarAsync())!);
        Assert.Equal(0, await _store.DeleteLogsByDays(3));
    }

    [Fact]
    public async Task InvalidRetentionOrCancellationDoesNotRemoveAnyHistory()
    {
        _database.ExecutionLogs.Add(Entry("keep", DateTimeOffset.UtcNow.AddDays(-30)));
        await _database.SaveChangesAsync();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _store.DeleteLogsByDays(-1));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _store.DeleteLogsByDays(3, cancellation.Token));
        Assert.Equal(1, await _database.ExecutionLogs.CountAsync());
    }

    private static ExecutionLog Entry(string name, DateTimeOffset timestamp) => new()
    {
        RunInstanceId = name,
        LogType = LogType.ScheduleJob,
        DateAddedUtc = timestamp,
        ExecutionLogDetail = new() { ExecutionDetails = name },
    };

    public async Task DisposeAsync()
    {
        if (_database is not null) await _database.DisposeAsync();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }
}
