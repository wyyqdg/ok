using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Ray.BiliBiliTool.Application;
using Ray.BiliBiliTool.Application.Contracts.Tieba;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.DomainService.Dtos.Tieba;
using Ray.BiliBiliTool.DomainService.Interfaces;

namespace Ray.BiliBiliTool.Application.UnitTests;

public class TiebaTaskAppServiceTests
{
    private const string SyntheticCookie = "BDUSS=synthetic";
    private const string BusyMessage =
        "\u5df2\u6709\u8d34\u5427\u7b7e\u5230\u4efb\u52a1\u6b63\u5728\u8fd0\u884c";

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task RunAsync_AlreadyRunningWithEmptyOrDisabledConfig_PreservesOwnerAndReturnsBusy(
        bool enabled,
        bool hasCookie
    )
    {
        var runState = new TiebaRunState();
        Assert.True(runState.TryBegin());
        var startedAt = runState.StartedAt;
        var domain = new FakeTiebaDomainService();
        var service = CreateService(enabled, hasCookie, runState, domain);

        var summary = await service.RunAsync();

        Assert.False(summary.Success);
        Assert.Empty(summary.Accounts);
        Assert.Equal(BusyMessage, summary.Message);
        Assert.True(runState.IsRunning);
        Assert.Equal(startedAt, runState.StartedAt);
        Assert.Null(runState.FinishedAt);
        Assert.Null(runState.Summary);
        Assert.Null(runState.Message);
        Assert.False(runState.TryBegin());
        Assert.Equal(0, domain.Calls);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task RunAsync_IdleWithEmptyOrDisabledConfig_CompletesOwnedRun(
        bool enabled,
        bool hasCookie
    )
    {
        var runState = new TiebaRunState();
        var domain = new FakeTiebaDomainService();
        var service = CreateService(enabled, hasCookie, runState, domain);

        var summary = await service.RunAsync();

        Assert.False(summary.Success);
        Assert.Empty(summary.Accounts);
        Assert.NotEmpty(summary.Message);
        Assert.False(runState.IsRunning);
        Assert.NotNull(runState.StartedAt);
        Assert.NotNull(runState.FinishedAt);
        Assert.Same(summary, runState.Summary);
        Assert.Equal(summary.Message, runState.Message);
        Assert.Equal(0, domain.Calls);
        Assert.True(runState.TryBegin());
    }

    [Fact]
    public async Task RunAsync_DomainException_CompletesOwnedRunWithAccountFailure()
    {
        var runState = new TiebaRunState();
        var domain = new FakeTiebaDomainService();
        var service = CreateService(true, true, runState, domain);

        var summary = await service.RunAsync();

        Assert.False(summary.Success);
        var account = Assert.Single(summary.Accounts);
        Assert.False(account.LoggedIn);
        Assert.Contains("Synthetic check-in failure", account.Message);
        Assert.Equal(1, domain.Calls);
        Assert.False(runState.IsRunning);
        Assert.NotNull(runState.StartedAt);
        Assert.NotNull(runState.FinishedAt);
        Assert.Same(summary, runState.Summary);
        Assert.Equal(summary.Message, runState.Message);
        Assert.True(runState.TryBegin());
    }

    [Fact]
    public async Task RunAsync_DomainCancellation_PropagatesAndReleasesOwnedRun()
    {
        using var cancellation = new CancellationTokenSource();
        var runState = new TiebaRunState();
        var domain = new FakeTiebaDomainService { OnCheckIn = cancellation.Cancel };
        var service = CreateService(true, true, runState, domain);

        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.RunAsync(cancellation.Token)
        );

        Assert.Equal(cancellation.Token, exception.CancellationToken);
        Assert.Equal(1, domain.Calls);
        Assert.False(runState.IsRunning);
        Assert.NotNull(runState.StartedAt);
        Assert.NotNull(runState.FinishedAt);
        var summary = Assert.IsType<TiebaRunSummary>(runState.Summary);
        Assert.False(summary.Success);
        Assert.Equal(summary.Message, runState.Message);
        Assert.True(runState.TryBegin());
    }

    [Theory]
    [InlineData(2, 0, 0, true)]
    [InlineData(1, 1, 0, false)]
    [InlineData(1, 0, 1, false)]
    [InlineData(0, 0, 0, false)]
    public async Task RunAsync_OnlyMarksSuccessWhenEveryForumIsComplete(int success, int failed, int blocked, bool expected)
    {
        var state = new TiebaRunState();
        var domain = new FakeTiebaDomainService
        {
            ResultFactory = index => new TiebaAccountCheckInResult(index, "fixture", true, "fixture", 2, success, 0, blocked, failed, []),
        };

        var result = await CreateService(true, true, state, domain).RunAsync();

        Assert.Equal(expected, result.Success);
        Assert.Same(result, state.Summary);
    }

    [Fact]
    public async Task RunAsync_AccountFailureCannotBeHiddenByAnotherAccountsSuccess()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["TiebaCookies:0"] = SyntheticCookie,
            ["TiebaCookies:1"] = SyntheticCookie,
        }).Build();
        var domain = new FakeTiebaDomainService
        {
            ResultFactory = index => new TiebaAccountCheckInResult(index, "fixture", index == 0, "fixture", index == 0 ? 1 : 0, index == 0 ? 1 : 0, 0, 0, 0, []),
        };
        var service = new TiebaTaskAppService(domain, new StaticOptionsMonitor(new TiebaTaskOptions { IsEnable = true }), configuration, new TiebaRunState(), NullLogger<TiebaTaskAppService>.Instance);

        var result = await service.RunAsync();

        Assert.False(result.Success);
        Assert.Equal(2, result.Accounts.Count);
    }

    [Fact]
    public async Task Cancellation_PreservesCompletedAccountsAndMarksTheReportInterrupted()
    {
        using var cancellation = new CancellationTokenSource();
        var state = new TiebaRunState();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["TiebaCookies:0"] = SyntheticCookie,
            ["TiebaCookies:1"] = SyntheticCookie,
        }).Build();
        var domain = new FakeTiebaDomainService
        {
            ResultFactory = index =>
            {
                if (index == 1)
                {
                    cancellation.Cancel();
                    cancellation.Token.ThrowIfCancellationRequested();
                }
                return new(index, "fixture", true, "fixture", 1, 1, 0, 0, 0, []);
            },
        };
        var service = new TiebaTaskAppService(domain,
            new StaticOptionsMonitor(new TiebaTaskOptions { IsEnable = true }), configuration, state,
            NullLogger<TiebaTaskAppService>.Instance);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.RunAsync(cancellation.Token));

        Assert.True(state.LastReport!.Interrupted);
        Assert.Single(state.LastReport.Summary.Accounts);
        Assert.Equal(1, state.LastReport.GetTotals().Signed);
        Assert.False(state.LastReport.IsComplete());
        Assert.False(state.IsPending);
    }

    private static TiebaTaskAppService CreateService(
        bool enabled,
        bool hasCookie,
        TiebaRunState runState,
        FakeTiebaDomainService domain
    )
    {
        var values = new Dictionary<string, string?>();
        if (hasCookie)
            values[$"{TiebaTaskAppService.CookieSectionName}:0"] = SyntheticCookie;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();

        return new TiebaTaskAppService(
            domain,
            new StaticOptionsMonitor(new TiebaTaskOptions { IsEnable = enabled }),
            configuration,
            runState,
            NullLogger<TiebaTaskAppService>.Instance
        );
    }

    private sealed class StaticOptionsMonitor(TiebaTaskOptions value)
        : IOptionsMonitor<TiebaTaskOptions>
    {
        public TiebaTaskOptions CurrentValue => value;

        public TiebaTaskOptions Get(string? name) => value;

        public IDisposable? OnChange(Action<TiebaTaskOptions, string?> listener) => null;
    }

    private sealed class FakeTiebaDomainService : ITiebaDomainService
    {
        public int Calls { get; private set; }
        public Action? OnCheckIn { get; init; }
        public Func<int, TiebaAccountCheckInResult>? ResultFactory { get; init; }

        public Task<TiebaAccountProbe> ProbeAsync(
            string cookie,
            CancellationToken cancellationToken
        ) => throw new NotSupportedException();

        public Task<TiebaAccountCheckInResult> CheckInAsync(
            int accountIndex,
            string accountName,
            string cookie,
            TiebaCheckInOptions options,
            CancellationToken cancellationToken
        )
        {
            Calls++;
            Assert.Equal(SyntheticCookie, cookie);
            OnCheckIn?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            if (ResultFactory is not null)
                return Task.FromResult(ResultFactory(accountIndex));
            throw new InvalidOperationException("Synthetic check-in failure");
        }
    }
}
