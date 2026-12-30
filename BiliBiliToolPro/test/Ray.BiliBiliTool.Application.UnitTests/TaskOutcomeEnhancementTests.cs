using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Daily;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.NavApi;
using Ray.BiliBiliTool.Application.Contracts.Cookies;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.DomainService.Interfaces;
using Ray.BiliBiliTool.Infrastructure;
using Ray.BiliBiliTool.Infrastructure.Cookie;

namespace Ray.BiliBiliTool.Application.UnitTests;

public class TaskOutcomeEnhancementTests
{
    private static readonly IServiceProvider LoggingServices = new ServiceCollection().AddLogging().BuildServiceProvider();

    public TaskOutcomeEnhancementTests() => Global.ServiceProviderRoot = LoggingServices;

    [Fact]
    public async Task Cancellation_InANonRethrowingStepStopsLaterAccountActions()
    {
        var configuration = Configuration();
        var calls = new List<string>();
        using var cancellation = new CancellationTokenSource();
        var domain = Api<ILiveDomainService>((method, _) =>
        {
            calls.Add(method);
            if (method == nameof(ILiveDomainService.SendDanmakuToFansMedalLive))
            {
                cancellation.Cancel();
                return Task.FromCanceled(cancellation.Token);
            }
            return Task.CompletedTask;
        });
        var service = new LiveFansMedalAppService(NullLogger<LiveFansMedalAppService>.Instance,
            Monitor(new LiveFansMedalTaskOptions { IsEnable = true }), domain, null!, configuration,
            new CookieStrFactory<BiliCookie>(configuration), new Guard());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.DoTaskForAccountAsync(123, cancellation.Token));
        Assert.Equal(new[] { nameof(ILiveDomainService.SendDanmakuToFansMedalLive) }, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IndependentDailyStepsContinueButAnEarlierFailureIsNotReportedAsSuccess(bool articleFailure)
    {
        var calls = new List<string>();
        var configuration = Configuration();
        var account = Api<IAccountDomainService>((method, _) => method switch
        {
            nameof(IAccountDomainService.LoginByCookie) => Task.FromResult(User()),
            nameof(IAccountDomainService.GetDailyTaskStatus) => articleFailure
                ? Task.FromResult(new DailyTaskInfo { Watch = true, Share = true })
                : Task.FromException<DailyTaskInfo>(new InvalidOperationException("synthetic status failure")),
            _ => throw new InvalidOperationException(method),
        });
        var video = Api<IVideoDomainService>((_, _) => Task.CompletedTask);
        var article = Api<IArticleDomainService>((_, _) => Task.FromException<bool>(new InvalidOperationException("synthetic article failure")));
        var coins = Api<IDonateCoinDomainService>((_, _) => { calls.Add("coins"); return Task.CompletedTask; });
        var vip = Api<IVipPrivilegeDomainService>((_, _) => { calls.Add("vip"); return Task.FromResult(false); });
        var service = new DailyTaskAppService(NullLogger<DailyTaskAppService>.Instance, account, video, article, coins,
            vip, Monitor(new DailyTaskOptions { IsEnable = true, IsDonateCoinForArticle = articleFailure }), null!,
            configuration, new CookieStrFactory<BiliCookie>(configuration), new Guard());
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => service.DoTaskForAccountAsync(123));
        Assert.Contains(articleFailure ? "专栏投币" : "查询每日任务状态", failure.Message);
        Assert.Contains("步骤：", failure.Message);
        Assert.Equal(new[] { "coins", "vip" }, calls);
    }

    [Theory]
    [InlineData("buvid3")]
    [InlineData("buvid4")]
    [InlineData("b_nut")]
    [InlineData("_uuid")]
    public async Task MissingDeviceFields_DoNotBypassPreparationAndTheUpdatedCookieIsUsed(string key)
    {
        var cookie = Cookie();
        cookie.CookieItemDictionary.Remove(key);
        var calls = 0;
        var login = Api<ILoginDomainService>((method, arguments) =>
        {
            Assert.Equal(nameof(ILoginDomainService.SetCookieAsync), method);
            calls++;
            var updated = new BiliCookie(new Dictionary<string, string>(((BiliCookie)arguments[0]!).CookieItemDictionary));
            updated.CookieItemDictionary[key] = "synthetic-refreshed";
            return Task.FromResult(updated);
        });
        var activity = new CookieActivity(Configuration(), login);
        await activity.PrepareAsync(cookie);
        Assert.Equal(1, calls);
        Assert.Equal("synthetic-refreshed", cookie.CookieItemDictionary[key]);
        Assert.Equal(cookie.CookieStr, Assert.Single(activity.Saved));
    }

    [Fact]
    public async Task CompleteDevices_RemainStableAndAreNotNeedlesslyRewritten()
    {
        var activity = new CookieActivity(Configuration(), Api<ILoginDomainService>((_, _) => throw new InvalidOperationException()));
        await activity.PrepareAsync(Cookie());
        Assert.Empty(activity.Saved);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefreshingAnotherUid_IsRejectedAndTheOriginalAccountIsPreserved(bool mutatesOriginal)
    {
        var cookie = Cookie();
        cookie.CookieItemDictionary.Remove("_uuid");
        var before = cookie.CookieStr;
        var login = Api<ILoginDomainService>((_, arguments) =>
        {
            var updated = mutatesOriginal ? (BiliCookie)arguments[0]! : Cookie();
            updated.CookieItemDictionary["DedeUserID"] = "456";
            return Task.FromResult(updated);
        });
        var activity = new CookieActivity(Configuration(), login);
        await Assert.ThrowsAsync<InvalidOperationException>(() => activity.PrepareAsync(cookie));
        Assert.Equal(before, cookie.CookieStr);
        Assert.Empty(activity.Saved);
    }

    private static IConfiguration Configuration() => new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?> { ["BiliBiliCookies:0"] = Cookie().CookieStr }).Build();

    private static BiliCookie Cookie() => new(new()
    {
        ["DedeUserID"] = "123", ["SESSDATA"] = "synthetic-session", ["bili_jct"] = "synthetic-csrf",
        ["buvid3"] = "synthetic-device", ["buvid4"] = "synthetic-four", ["b_nut"] = "synthetic-nut", ["_uuid"] = "synthetic-uuid",
    });

    private static UserInfo User() => new()
    {
        Mid = 123, Level_info = new() { Current_level = 1 },
        Wbi_img = new() { img_url = "synthetic", sub_url = "synthetic" },
    };

    private static IOptionsMonitor<T> Monitor<T>(T value) => new TestMonitor<T>(value);
    private sealed class TestMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private static T Api<T>(Func<string, object?[], object?> handler) where T : class
    {
        var service = DispatchProxy.Create<T, RegressionProxy>();
        ((RegressionProxy)(object)service).Handler = handler;
        return service;
    }

    public class RegressionProxy : DispatchProxy
    {
        public Func<string, object?[], object?> Handler { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? arguments) => Handler(method!.Name, arguments ?? []);
    }

    private sealed class Guard : ICookieTaskGuard
    {
        public Task EnsureValidAsync(string userId, string cookie, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class CookieActivity(IConfiguration configuration, ILoginDomainService login)
        : BaseMultiAccountsAppService(NullLogger.Instance, new CookieStrFactory<BiliCookie>(configuration), login, configuration, new Guard())
    {
        public List<string> Saved { get; } = [];
        public Task PrepareAsync(BiliCookie cookie) => SetCookiesAsync(cookie, default);
        protected override Task SaveCookieAsync(BiliCookie cookie, CancellationToken cancellationToken)
        {
            Saved.Add(cookie.CookieStr);
            return Task.CompletedTask;
        }
        protected override Task DoTaskAccountAsync(BiliCookie cookie, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
