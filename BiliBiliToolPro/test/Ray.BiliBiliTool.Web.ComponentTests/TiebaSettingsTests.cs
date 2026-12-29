using BlazingQuartz.Core.Services;
using Bunit;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MudBlazor.Services;
using Quartz;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Config.SQLite;
using Ray.BiliBiliTool.Web.Components.Pages.Configs;
using Ray.BiliBiliTool.Web.Jobs;
using Xunit;

namespace Ray.BiliBiliTool.Web.ComponentTests;

public class TiebaSettingsTests : ComponentTestBase
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("tieba-settings-");
    private readonly IConfigurationRoot _configuration;

    public TiebaSettingsTests()
    {
        _configuration = new ConfigurationBuilder()
            .AddSqlite($"Data Source={Path.Combine(_directory.FullName, "settings.db")}")
            .Build();
        var provider = _configuration.Providers.OfType<SqliteConfigurationProvider>().Single();
        provider.BatchSet(new Dictionary<string, string>
        {
            ["TiebaTaskConfig:IsEnable"] = "true",
            ["TiebaTaskConfig:Cron"] = "0 30 7 * * ?",
        });
        _configuration.Reload();
        Services.AddLogging();
        Services.AddMudServices();
        Services.AddSingleton<IConfiguration>(_configuration);
        Services.AddQuartz();
        Services.AddSingleton<ISchedulerService, SchedulerService>();
        Services.Configure<TiebaTaskOptions>(_configuration.GetSection("TiebaTaskConfig"));
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [Fact]
    public void UnsavedChanges_AreIsolatedAndReloadDiscardsThem()
    {
        var monitor = ((IServiceProvider)Services).GetRequiredService<IOptionsMonitor<TiebaTaskOptions>>();
        var page = Render<TiebaTaskConfig>();
        page.Find("input[type=checkbox]").Change(false);

        Assert.True(monitor.CurrentValue.IsEnable);
        Assert.Equal("true", _configuration["TiebaTaskConfig:IsEnable"]);

        page.FindAll("button").Single(button => button.TextContent.Contains("重新加载")).Click();

        page.WaitForAssertion(() => Assert.True(page.Find("input[type=checkbox]").HasAttribute("checked")));
        page.Find("input[type=checkbox]").Change(false);
        Assert.True(monitor.CurrentValue.IsEnable);
        page.Dispose();
        var reopened = Render<TiebaTaskConfig>();
        Assert.True(reopened.Find("input[type=checkbox]").HasAttribute("checked"));
    }

    [Fact]
    public async Task SavedChanges_UpdateRuntimeDatabaseAndSchedulerWithoutLeakingTheNextDraft()
    {
        var scheduler = await ((IServiceProvider)Services).GetRequiredService<ISchedulerFactory>().GetScheduler();
        var triggerKey = new TriggerKey($"{TiebaJob.Key}.Cron.Trigger", Web.Constants.BiliJobGroup);
        await scheduler.ScheduleJob(
            JobBuilder.Create<TiebaJob>().WithIdentity(TiebaJob.Key).Build(),
            TriggerBuilder.Create().WithIdentity(triggerKey).ForJob(TiebaJob.Key).WithCronSchedule("0 30 7 * * ?").Build());
        try
        {
            var monitor = ((IServiceProvider)Services).GetRequiredService<IOptionsMonitor<TiebaTaskOptions>>();
            var page = Render<TiebaTaskConfig>();
            page.Find("select[aria-label=小时]").Change("9");
            page.Find("select[aria-label=分钟]").Change("20");
            page.Find("input[type=checkbox]").Change(false);
            page.Find("form").Submit();

            page.WaitForAssertion(() =>
            {
                Assert.Equal("false", _configuration["TiebaTaskConfig:IsEnable"]);
                Assert.Equal("0 20 9 * * ?", monitor.CurrentValue.Cron);
                Assert.False(monitor.CurrentValue.IsEnable);
            });
            Assert.Equal(TriggerState.Paused, await scheduler.GetTriggerState(triggerKey));
            Assert.Equal("0 20 9 * * ?", Assert.IsAssignableFrom<ICronTrigger>(await scheduler.GetTrigger(triggerKey)).CronExpressionString);
            page.Find("input[type=checkbox]").Change(true);
            Assert.False(monitor.CurrentValue.IsEnable);
        }
        finally
        {
            await scheduler.Shutdown();
        }
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        (_configuration as IDisposable)?.Dispose();
        SqliteConnection.ClearAllPools();
        _directory.Delete(recursive: true);
    }
}
