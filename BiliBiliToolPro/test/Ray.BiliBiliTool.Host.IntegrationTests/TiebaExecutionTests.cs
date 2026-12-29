using BlazingQuartz.Core.Services;
using BlazingQuartz.Jobs.Abstractions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Quartz;
using Ray.BiliBiliTool.Application.Contracts.Tieba;
using Ray.BiliBiliTool.Config.SQLite;
using Ray.BiliBiliTool.DomainService.Dtos.Tieba;
using Ray.BiliBiliTool.DomainService.Interfaces;
using Ray.BiliBiliTool.Host.IntegrationTests.Support;
using Ray.BiliBiliTool.Infrastructure.EF;
using Ray.BiliBiliTool.Web.Jobs;
using Ray.BiliBiliTool.Web.Services.Pages.Tieba;

namespace Ray.BiliBiliTool.Host.IntegrationTests;

[Collection("Host boot")]
public class TiebaExecutionTests
{
    [Fact]
    public void SignReport_SurvivesConfigurationReloadAndARecreatedRunState()
    {
        using var factory = new WebHostFactory();
        using var scope = factory.Services.CreateScope();
        var configuration = (IConfigurationRoot)scope.ServiceProvider.GetRequiredService<IConfiguration>();
        using var settings = new TemporaryQrSettings(configuration);
        var provider = configuration.Providers.OfType<SqliteConfigurationProvider>().Single();
        provider.TryGet(TiebaRunReportStore.ReportKey, out var original);
        try
        {
            var state = scope.ServiceProvider.GetRequiredService<TiebaRunState>();
            Assert.True(state.TryBegin());
            var details = new List<TiebaForumRunResult>
            {
                new("成功吧", "success", "成功"), new("失败吧", "failed", "网络失败"),
            };
            state.Complete(new([new(0, "fixture", true, "fixture", 2, 1, 0, 0, 1, details)], false, "fixture"));
            Assert.True(state.IsReportPersisted);
            Assert.DoesNotContain("BDUSS", configuration[TiebaRunReportStore.ReportKey]!);
            configuration.Reload();

            var restored = new TiebaRunState(scope.ServiceProvider.GetRequiredService<ITiebaRunReportStore>());

            Assert.False(restored.IsPending);
            Assert.True(restored.IsReportPersisted);
            Assert.Equal(state.FinishedAt, restored.FinishedAt);
            Assert.Equal(1, restored.LastReport!.GetTotals().Signed);
            Assert.Equal(1, restored.LastReport.GetTotals().Failed);
            Assert.Equal("网络失败", restored.LastReport.Summary.Accounts[0].Details[1].Message);
        }
        finally
        {
            if (original is null)
                provider.BatchSet(new(), [TiebaRunReportStore.ReportKey]);
            else
                provider.Set(TiebaRunReportStore.ReportKey, original);
            configuration.Reload();
        }
    }

    [Fact]
    public async Task QrLogin_PersistsCredentialsAndUpdatesOnlyTheSameBduss()
    {
        using var factory = new WebHostFactory();
        using var scope = factory.Services.CreateScope();
        var configuration = (IConfigurationRoot)scope.ServiceProvider.GetRequiredService<IConfiguration>();
        using var settings = new TemporaryQrSettings(configuration);
        var workflow = scope.ServiceProvider.GetRequiredService<ITiebaAccountPageWorkflow>();

        await workflow.AddOrUpdateQrLoginAsync("BDUSS=synthetic-first; STOKEN=old-token");
        await workflow.AddOrUpdateQrLoginAsync("BDUSS=synthetic-first; STOKEN=renewed-token");
        await workflow.AddOrUpdateQrLoginAsync("BDUSS=synthetic-second; PTOKEN=second-token");
        configuration.Reload();
        var accounts = await workflow.GetAllAccountsAsync();

        Assert.Equal(2, accounts.Count);
        Assert.Equal("BDUSS=synthetic-first; STOKEN=renewed-token", accounts[0].CookieStr);
        Assert.Equal("BDUSS=synthetic-second; PTOKEN=second-token", accounts[1].CookieStr);
        Assert.False(scope.ServiceProvider.GetRequiredService<TiebaRunState>().IsPending);
        using var session = scope.ServiceProvider
            .GetRequiredService<Ray.BiliBiliTool.Agent.Tieba.ITiebaQrLoginSessionFactory>().Create();
    }

    [Theory]
    [InlineData("")]
    [InlineData("BDUSS=; PTOKEN=synthetic")]
    [InlineData("temporary-ticket=must-not-save")]
    public async Task QrLogin_RejectsMissingPersistentCredentials(string cookie)
    {
        using var factory = new WebHostFactory();
        using var scope = factory.Services.CreateScope();
        var configuration = (IConfigurationRoot)scope.ServiceProvider.GetRequiredService<IConfiguration>();
        using var settings = new TemporaryQrSettings(configuration);
        var workflow = scope.ServiceProvider.GetRequiredService<ITiebaAccountPageWorkflow>();

        await Assert.ThrowsAsync<InvalidOperationException>(() => workflow.AddOrUpdateQrLoginAsync(cookie));

        Assert.Empty(await workflow.GetAllAccountsAsync());
    }

    [Fact]
    public async Task QrLogin_DoesNotModifyAccountsWhileSigninIsPending()
    {
        using var factory = new WebHostFactory();
        using var scope = factory.Services.CreateScope();
        var configuration = (IConfigurationRoot)scope.ServiceProvider.GetRequiredService<IConfiguration>();
        using var settings = new TemporaryQrSettings(configuration);
        var workflow = scope.ServiceProvider.GetRequiredService<ITiebaAccountPageWorkflow>();
        var state = scope.ServiceProvider.GetRequiredService<TiebaRunState>();
        Assert.True(state.TryQueue());
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => workflow.AddOrUpdateQrLoginAsync("BDUSS=must-not-save"));
            Assert.Empty(await workflow.GetAllAccountsAsync());
        }
        finally
        {
            state.CancelQueue();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ManualRun_UsesQuartzRejectsDuplicatesAndPersistsExecutionHistory(bool succeeds)
    {
        var domain = new ControlledDomain { Succeeds = succeeds };
        using var factory = new WebHostFactory().WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<ITiebaDomainService>();
            services.AddSingleton<ITiebaDomainService>(domain);
        }));
        using var scope = factory.Services.CreateScope();
        var configuration = (IConfigurationRoot)scope.ServiceProvider.GetRequiredService<IConfiguration>();
        using var settings = new TemporarySettings(configuration);
        var state = scope.ServiceProvider.GetRequiredService<TiebaRunState>();
        var workflow = scope.ServiceProvider.GetRequiredService<ITiebaAccountPageWorkflow>();
        var completed = new TaskCompletionSource<(string InstanceId, bool? Success)>(TaskCreationOptions.RunContinuationsAsynchronously);
        scope.ServiceProvider.GetRequiredService<ISchedulerListenerService>().OnJobWasExecuted += (_, executed) =>
        {
            var context = executed.JobExecutionContext;
            if (context.JobDetail.Key == TiebaJob.Key)
                completed.TrySetResult((context.FireInstanceId, context.GetIsSuccess()));
        };

        try
        {
            Assert.True(await workflow.RunNowAsync());
            Assert.False(await workflow.RunNowAsync());
            await domain.Started.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.True(state.IsRunning);
            domain.Release.TrySetResult();
            await WaitForAsync(() => !state.IsPending && state.Summary is not null);
            Assert.Equal(succeeds, state.Summary!.Success);
            Assert.Equal(1, domain.Calls);

            var execution = await completed.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(succeeds, execution.Success);
            try
            {
                await WaitForAsync(async () =>
                {
                    await using var database = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<BiliDbContext>>().CreateDbContextAsync();
                    return await database.ExecutionLogs.AnyAsync(log =>
                        log.RunInstanceId == execution.InstanceId && log.IsSuccess == succeeds && log.Result == state.Summary.Message);
                });
            }
            catch (OperationCanceledException)
            {
                await using var database = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<BiliDbContext>>().CreateDbContextAsync();
                var records = await database.ExecutionLogs.Where(log => log.JobName == TiebaJob.Key.Name)
                    .Select(log => new { log.RunInstanceId, log.IsSuccess, log.Result, log.ErrorMessage }).ToListAsync();
                Assert.Fail($"Expected instance {execution.InstanceId}, success {succeeds}; actual history: {System.Text.Json.JsonSerializer.Serialize(records)}");
            }
        }
        finally
        {
            domain.Release.TrySetResult();
            await WaitForAsync(() => !state.IsRunning);
        }
    }

    [Fact]
    public async Task UnavailableScheduler_ReleasesQueueAndAllowsRetry()
    {
        using var factory = new WebHostFactory();
        using var scope = factory.Services.CreateScope();
        var configuration = (IConfigurationRoot)scope.ServiceProvider.GetRequiredService<IConfiguration>();
        using var settings = new TemporarySettings(configuration);
        var scheduler = await scope.ServiceProvider.GetRequiredService<ISchedulerFactory>().GetScheduler();
        var state = scope.ServiceProvider.GetRequiredService<TiebaRunState>();
        var workflow = scope.ServiceProvider.GetRequiredService<ITiebaAccountPageWorkflow>();
        await scheduler.Standby();
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => workflow.RunNowAsync());
            Assert.False(state.IsPending);
            Assert.True(state.TryQueue());
            state.CancelQueue();
        }
        finally
        {
            await scheduler.Start();
        }
    }

    private static Task WaitForAsync(Func<bool> condition) => WaitForAsync(() => Task.FromResult(condition()));

    private static async Task WaitForAsync(Func<Task<bool>> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!await condition())
            await Task.Delay(100, timeout.Token);
    }

    private sealed class TemporaryQrSettings : IDisposable
    {
        private readonly IConfigurationRoot _configuration;
        private readonly SqliteConfigurationProvider _provider;
        private readonly Dictionary<string, string?> _original;

        public TemporaryQrSettings(IConfigurationRoot configuration)
        {
            _configuration = configuration;
            _provider = configuration.Providers.OfType<SqliteConfigurationProvider>().Single();
            var cookieKeys = CookieKeys();
            _original = cookieKeys.Append("TiebaTaskConfig:IsEnable")
                .ToDictionary(key => key, key => _provider.TryGet(key, out var value) ? value : null);
            _provider.BatchSet(new() { ["TiebaTaskConfig:IsEnable"] = "false" }, cookieKeys);
            configuration.Reload();
        }

        private List<string> CookieKeys() => _provider.GetChildKeys([], "TiebaCookies")
            .Distinct().Select(key => $"TiebaCookies:{key}").ToList();

        public void Dispose()
        {
            var remove = CookieKeys().Where(key => !_original.ContainsKey(key))
                .Concat(_original.Where(item => item.Value is null).Select(item => item.Key)).ToList();
            _provider.BatchSet(
                _original.Where(item => item.Value is not null).ToDictionary(item => item.Key, item => item.Value!), remove);
            _configuration.Reload();
        }
    }

    private sealed class TemporarySettings : IDisposable
    {
        private readonly IConfigurationRoot _configuration;
        private readonly SqliteConfigurationProvider _provider;
        private readonly Dictionary<string, string?> _original;

        public TemporarySettings(IConfigurationRoot configuration)
        {
            _configuration = configuration;
            _provider = configuration.Providers.OfType<SqliteConfigurationProvider>().Single();
            var values = new Dictionary<string, string>
            {
                ["TiebaTaskConfig:IsEnable"] = "true",
                ["TiebaCookies:0"] = "BDUSS=synthetic",
            };
            _original = values.Keys.ToDictionary(key => key, key => _provider.TryGet(key, out var value) ? value : null);
            _provider.BatchSet(values);
            configuration.Reload();
        }

        public void Dispose()
        {
            _provider.BatchSet(
                _original.Where(item => item.Value is not null).ToDictionary(item => item.Key, item => item.Value!),
                _original.Where(item => item.Value is null).Select(item => item.Key).ToList());
            _configuration.Reload();
        }
    }

    private sealed class ControlledDomain : ITiebaDomainService
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Calls { get; private set; }
        public bool Succeeds { get; init; }

        public Task<TiebaAccountProbe> ProbeAsync(string cookie, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public async Task<TiebaAccountCheckInResult> CheckInAsync(int accountIndex, string accountName, string cookie, TiebaCheckInOptions options, CancellationToken cancellationToken)
        {
            Assert.Equal("BDUSS=synthetic", cookie);
            Calls++;
            Started.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return new TiebaAccountCheckInResult(accountIndex, accountName, true, "fixture", 1, Succeeds ? 1 : 0, 0, 0, Succeeds ? 0 : 1, []);
        }
    }
}
