using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.DomainService;

namespace Ray.BiliBiliTool.DomainService.UnitTests;

public sealed class ArticleDonationConfigurationTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("-1")]
    public async Task MissingSupportedUps_RequestsVideoFallback(string? supportUpIds)
    {
        var logger = new RecordingLogger<ArticleDomainService>();
        var service = CreateService(logger, supportUpIds, donatedCoins: 0);

        var completed = await service.AddCoinForArticles(CreateCookie());

        Assert.False(completed);
        Assert.Contains(logger.Messages, message => message.Contains("未配置支持的UP主"));
        Assert.DoesNotContain(logger.Messages, message => message.Contains("投币尝试超过"));
    }

    [Fact]
    public async Task DailyTargetAlreadyMet_DoesNotRequestVideoFallback()
    {
        var logger = new RecordingLogger<ArticleDomainService>();
        var service = CreateService(logger, supportUpIds: null, donatedCoins: 5);

        var completed = await service.AddCoinForArticles(CreateCookie());

        Assert.True(completed);
        Assert.DoesNotContain(logger.Messages, message => message.Contains("未配置支持的UP主"));
    }

    private static ArticleDomainService CreateService(
        ILogger<ArticleDomainService> logger,
        string? supportUpIds,
        int donatedCoins
    ) =>
        new(
            apiApi: null!,
            logger,
            new StaticOptionsMonitor<DailyTaskOptions>(
                new DailyTaskOptions { NumberOfCoins = 5, SupportUpIds = supportUpIds }
            ),
            new StubCoinDomainService(donatedCoins),
            accountApi: null!
        );

    private static BiliCookie CreateCookie() =>
        new(
            new Dictionary<string, string>
            {
                ["DedeUserID"] = "123",
                ["SESSDATA"] = "synthetic",
                ["bili_jct"] = "synthetic",
            }
        );

    private sealed class StubCoinDomainService(int donatedCoins) : ICoinDomainService
    {
        public Task<decimal> GetCoinBalance(BiliCookie ck) => Task.FromResult(10m);

        public Task<int> GetDonatedCoins(BiliCookie ck) => Task.FromResult(donatedCoins);
    }

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;

        public T Get(string? name) => value;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        ) => Messages.Add(formatter(state, exception));
    }
}
