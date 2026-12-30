using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Application.Contracts.Cookies;
using Ray.BiliBiliTool.Infrastructure.Cookie;
using Xunit;

namespace Ray.BiliBiliTool.Application.UnitTests;

public class AccountIntervalEnhancementTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(90)]
    [InlineData(900)]
    public async Task Interval_IsOptionalBoundedAndOnlyBetweenAccounts(int maximum)
    {
        var activity = Create(maximum);
        await activity.DoTaskAsync();
        Assert.Equal(new[] { "123", "456" }, activity.Accounts);
        if (maximum == 0) Assert.Empty(activity.Waits);
        else Assert.InRange(Assert.Single(activity.Waits).TotalSeconds, Math.Min(15, maximum), Math.Min(300, maximum));
    }

    [Fact]
    public async Task OneAccountFailure_DoesNotBypassTheDelayOrAbortTheRemainingAccounts()
    {
        var activity = Create(90);
        activity.FailFirst = true;
        var result = await activity.RunBatchAsync();
        Assert.Equal(2, result.Total);
        Assert.Equal(1, result.Failed);
        Assert.Equal(new[] { "123", "456" }, activity.Accounts);
        Assert.Single(activity.Waits);
    }

    [Fact]
    public async Task CancellationBetweenAccounts_StopsBeforeNextAccount()
    {
        var activity = Create(90);
        using var cancellation = new CancellationTokenSource();
        activity.OnWait = cancellation.Cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => activity.DoTaskAsync(cancellation.Token));
        Assert.Equal(new[] { "123" }, activity.Accounts);
    }

    [Fact]
    public async Task SingleAccountRecovery_DoesNotWaitForOtherAccounts()
    {
        var activity = Create(90);
        await activity.DoTaskForAccountAsync(456);
        Assert.Equal(new[] { "456" }, activity.Accounts);
        Assert.Empty(activity.Waits);
    }

    private static Activity Create(int maximum)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["BiliBiliCookies:0"] = "DedeUserID=123; SESSDATA=synthetic-session",
            ["BiliBiliCookies:1"] = "DedeUserID=456; SESSDATA=synthetic-other-session",
            ["DailyTaskConfig:AccountIntervalMaxSeconds"] = maximum.ToString(),
        }).Build();
        return new(configuration);
    }

    private sealed class Activity(IConfiguration configuration) : BaseMultiAccountsAppService(NullLogger.Instance,
        new CookieStrFactory<BiliCookie>(configuration), null!, configuration, new Guard())
    {
        public List<string> Accounts { get; } = [];
        public List<TimeSpan> Waits { get; } = [];
        public bool FailFirst { get; set; }
        public Action? OnWait { get; set; }
        protected override Task DoTaskAccountAsync(BiliCookie cookie, CancellationToken cancellationToken = default)
        {
            Accounts.Add(cookie.UserId);
            if (FailFirst && cookie.UserId == "123") throw new InvalidOperationException("synthetic failure");
            return Task.CompletedTask;
        }
        protected override Task WaitBetweenAccountsAsync(TimeSpan duration, CancellationToken cancellationToken)
        {
            Waits.Add(duration);
            OnWait?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }

    private sealed class Guard : ICookieTaskGuard
    {
        public Task EnsureValidAsync(string userId, string cookie, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
