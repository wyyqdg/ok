using Bunit;
using System.Reflection;
using BlazingQuartz.Core.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Quartz;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Web.Components.Pages.Configs;
using Xunit;

namespace Ray.BiliBiliTool.Web.ComponentTests;

public class EnhancementSettingsDraftTests : ComponentTestBase
{
    public EnhancementSettingsDraftTests()
    {
        Services.AddLogging();
        Services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        Services.AddSingleton(DispatchProxy.Create<ISchedulerService, UnusedScheduler>());
        Services.AddSingleton(DispatchProxy.Create<ISchedulerFactory, UnusedScheduler>());
    }

    [Fact]
    public async Task UnsavedEnhancementSwitches_CannotMutateTheRunningOptions()
    {
        var active = new DailyTaskOptions();
        var monitor = new Monitor(active);
        var panel = Render<Probe>(parameters => parameters.Add(component => component.Monitor, monitor));
        Assert.NotSame(active, panel.Instance.Draft);
        panel.Instance.Draft.IsUpFriendlyMode = true;
        panel.Instance.Draft.SelectFavorite = true;
        panel.Instance.Draft.AccountIntervalMaxSeconds = 90;
        Assert.False(active.IsUpFriendlyMode);
        Assert.False(active.SelectFavorite);
        Assert.Equal(0, active.AccountIntervalMaxSeconds);
        await panel.InvokeAsync(panel.Instance.ReloadAsync);
        Assert.False(panel.Instance.Draft.IsUpFriendlyMode);
        Assert.False(panel.Instance.Draft.SelectFavorite);
    }

    public sealed class Probe : BaseConfigComponent<DailyTaskOptions>
    {
        [Parameter] public IOptionsMonitor<DailyTaskOptions> Monitor { get; set; } = null!;
        public DailyTaskOptions Draft => _config;
        protected override IOptionsMonitor<DailyTaskOptions> OptionsMonitor => Monitor;
        public Task ReloadAsync() => LoadConfigAsync();
    }

    public class UnusedScheduler : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) => throw new NotSupportedException(method!.Name);
    }

    private sealed class Monitor(DailyTaskOptions options) : IOptionsMonitor<DailyTaskOptions>
    {
        public DailyTaskOptions CurrentValue => options;
        public DailyTaskOptions Get(string? name) => options;
        public IDisposable? OnChange(Action<DailyTaskOptions, string?> listener) => null;
    }
}
