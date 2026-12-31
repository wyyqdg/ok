using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Daily;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.NavApi;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.VipBigPoint;
using Ray.BiliBiliTool.Application.Contracts;
using Ray.BiliBiliTool.Application.Contracts.Cookies;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain;
using Ray.BiliBiliTool.Domain.Tasks;
using Ray.BiliBiliTool.DomainService.Enhancements;
using Ray.BiliBiliTool.DomainService.Interfaces;
using Ray.BiliBiliTool.Infrastructure;
using Ray.BiliBiliTool.Infrastructure.Cookie;

namespace Ray.BiliBiliTool.Application.UnitTests;

[CollectionDefinition("Task outcome services", DisableParallelization = true)]
public sealed class TaskOutcomeServiceCollection { }

[Collection("Task outcome services")]
public class TaskOutcomeEnhancementTests : IDisposable
{
    private static readonly IServiceProvider LoggingServices = new ServiceCollection().AddLogging().BuildServiceProvider();
    private readonly IServiceProvider? _previousRoot = Global.ServiceProviderRoot;

    public TaskOutcomeEnhancementTests() => Global.ServiceProviderRoot = LoggingServices;

    public void Dispose() => Global.ServiceProviderRoot = _previousRoot;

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

    [Theory]
    [InlineData(false, 0, 0, "ogvwatchnew")]
    [InlineData(true, 1, 0, "TV")]
    [InlineData(true, 3, 1, null)]
    [InlineData(false, 3, 1, null)]
    public async Task EpisodeRetryChecksProgressAndNeverInvokesRegularMissions(
        bool enhanced, int state, int count, string? expected)
    {
        var calls = new List<string>();
        var service = CreatePoints(calls, enhanced, state, count);
        using var steps = new TaskStepAccumulator();
        var started = DateTimeOffset.UtcNow;
        await service.RetryPartAsync(123, VipPointPart.Episode, CancellationToken.None);
        Assert.Equal(expected is null ? new[] { "query" } : new[] { "query", expected }, calls);
        var episode = steps.Results.Single(step => step.Name == VipEpisodeMission.StepName);
        if (expected is null)
        {
            Assert.Equal(TaskStepStatus.Skipped, episode.Status);
            Assert.Null(episode.Receipt);
            return;
        }
        var receipt = Assert.IsType<TaskExecutionReceipt>(episode.Receipt);
        Assert.Equal(enhanced ? TaskExecutionMethod.Tv : TaskExecutionMethod.Standard, receipt.Method);
        Assert.InRange(receipt.ConfirmedAtUtc, started, DateTimeOffset.UtcNow);
        Assert.Contains(receipt.MethodLabel, episode.Reason);
    }

    [Fact]
    public async Task TvRecheckThatFindsAnExistingCompletionDoesNotTakeCredit()
    {
        var calls = new List<string>();
        var service = CreatePoints(calls, true, 1, 0, VipEpisodeWatchResult.AlreadyCompleted);
        using var steps = new TaskStepAccumulator();
        await service.RetryPartAsync(123, VipPointPart.Episode, CancellationToken.None);
        Assert.Equal(new[] { "query", "TV" }, calls);
        var episode = steps.Results.Single(step => step.Name == VipEpisodeMission.StepName);
        Assert.Equal(TaskStepStatus.Skipped, episode.Status);
        Assert.Null(episode.Receipt);
    }

    [Fact]
    public async Task StandardFlowMustActuallySubmitBeforeReceivingCredit()
    {
        var service = CreatePoints([], false, 1, 0, submitStandard: false);
        using var steps = new TaskStepAccumulator();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RetryPartAsync(123, VipPointPart.Episode, CancellationToken.None));
        Assert.True(steps.HasFailures);
        Assert.All(steps.Results, step => Assert.Null(step.Receipt));
    }

    [Theory]
    [InlineData(false, 3, 0)]
    [InlineData(true, 1, 1)]
    [InlineData(false, -1, 0)]
    [InlineData(true, 0, -1)]
    [InlineData(true, 42, 0)]
    public async Task AmbiguousProgressDoesNotStartEitherEpisodeFlow(bool enhanced, int state, int count)
    {
        var calls = new List<string>();
        var service = CreatePoints(calls, enhanced, state, count);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RetryPartAsync(123, VipPointPart.Episode, CancellationToken.None));
        Assert.Equal(new[] { "query" }, calls);
    }

    [Fact]
    public async Task RegularRetryNeverReceivesOrStartsEpisode()
    {
        var calls = new List<string>();
        var service = CreatePoints(calls, true, 0, 0);
        await service.RetryPartAsync(123, VipPointPart.Regular, CancellationToken.None);
        Assert.Contains(nameof(IVipBigPointDomainService.SignAsync), calls);
        Assert.Contains("dress-view", calls);
        Assert.DoesNotContain(nameof(IVipBigPointDomainService.ReceiveDailyMissionsAsync), calls);
        Assert.DoesNotContain(VipEpisodeMission.Code, calls);
        Assert.DoesNotContain("TV", calls);
    }

    [Theory]
    [InlineData(true, VipEpisodeWatchResult.Unconfirmed, null)]
    [InlineData(true, VipEpisodeWatchResult.Confirmed, TaskExecutionMethod.Tv)]
    [InlineData(false, VipEpisodeWatchResult.Confirmed, TaskExecutionMethod.Standard)]
    [InlineData(true, VipEpisodeWatchResult.AlreadyCompleted, null)]
    public async Task ScheduledEpisodeKeepsItsOwnOutcomeAndDoesNotRepeatSignIn(
        bool enhanced, VipEpisodeWatchResult outcome, TaskExecutionMethod? method)
    {
        var calls = new List<string>();
        var service = CreatePoints(calls, enhanced, 1, 0, outcome);
        var records = new List<(string? Key, TaskRecordStatus Status, string? Summary, TaskExecutionReceipt? Receipt)>();
        var writer = Api<ITaskRecordWriter>((_, arguments) =>
        {
            Assert.Equal(123L, (long)arguments[0]!);
            Assert.Equal(nameof(VipBigPointAppService), (string)arguments[1]!);
            records.Add(((string?)arguments[2], (TaskRecordStatus)arguments[3]!, (string?)arguments[4],
                (TaskExecutionReceipt?)arguments[7]));
            return Task.CompletedTask;
        });
        using var provider = new ServiceCollection().AddLogging().AddSingleton(writer).BuildServiceProvider();
        var previous = Global.ServiceProviderRoot;
        try
        {
            Global.ServiceProviderRoot = provider;
            Assert.Equal(outcome == VipEpisodeWatchResult.Unconfirmed ? 1 : 0, (await service.RunBatchAsync()).Failed);
        }
        finally
        {
            Global.ServiceProviderRoot = previous;
        }
        var regular = records.Single(record => record.Key == nameof(VipPointPart.Regular));
        Assert.Equal(TaskRecordStatus.Success, regular.Status);
        Assert.Null(regular.Receipt);
        Assert.DoesNotContain("观看剧集", regular.Summary);
        if (outcome == VipEpisodeWatchResult.AlreadyCompleted)
        {
            Assert.Single(records);
            return;
        }
        Assert.Equal(2, records.Count);
        var episode = records.Single(record => record.Key == VipEpisodeMission.Code);
        Assert.Equal(method.HasValue ? TaskRecordStatus.Success : TaskRecordStatus.Failed, episode.Status);
        Assert.Equal(method, episode.Receipt?.Method);
        Assert.Contains("观看剧集", episode.Summary);
        Assert.DoesNotContain("签到任务", episode.Summary);
    }

    private static VipBigPointAppService CreatePoints(List<string> calls, bool enhanced, int state, int count,
        VipEpisodeWatchResult tvResult = VipEpisodeWatchResult.Confirmed, bool submitStandard = true)
    {
        var configuration = Configuration();
        var user = User();
        user.VipStatus = VipStatus.Enable;
        user.VipType = VipType.Annual;
        var account = Api<IAccountDomainService>((method, _) => method == nameof(IAccountDomainService.LoginByCookie)
            ? Task.FromResult(user) : throw new InvalidOperationException(method));
        var snapshot = new VipBigPointCombine
        {
            point_info = new(0, 0, 0, 0),
            Task_info = new() { Modules = [new() { module_title = "日常任务", common_task_item =
                [new() { title = "观看剧集", task_code = "ogvwatchnew", state = state, complete_times = count }] }] },
        };
        var points = Api<IVipBigPointDomainService>((method, arguments) =>
        {
            if (method == nameof(IVipBigPointDomainService.GetCombineAsync))
            {
                calls.Add("query");
                return Task.FromResult(snapshot);
            }
            if (method == nameof(IVipBigPointDomainService.CompleteV2Async)) return Task.FromResult(true);
            if (method == nameof(IVipBigPointDomainService.ReceiveAndCompleteAsync))
            {
                var code = (string)arguments[2]!;
                calls.Add(code);
                if (code == VipEpisodeMission.Code && submitStandard)
                    return ((Func<string, BiliCookie, Task<bool>>)arguments[4]!)(code, (BiliCookie)arguments[3]!);
                return Task.CompletedTask;
            }
            calls.Add(method);
            return Task.CompletedTask;
        });
        var tv = Api<IVipEpisodeWatchService>((_, _) => { calls.Add("TV"); return Task.FromResult(tvResult); });
        return new VipBigPointAppService(NullLogger<VipBigPointAppService>.Instance,
            Monitor(new VipBigPointOptions { IsEnable = true, EnableEnhancedOgvWatch = enhanced }),
            account, points, null!, configuration, new CookieStrFactory<BiliCookie>(configuration), new Guard(), tv);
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
