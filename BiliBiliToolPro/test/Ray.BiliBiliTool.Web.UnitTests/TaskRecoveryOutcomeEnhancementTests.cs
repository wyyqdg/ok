using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Application.Contracts.Cookies;
using Ray.BiliBiliTool.Domain.Exceptions;
using Ray.BiliBiliTool.DomainService.Dtos;
using Ray.BiliBiliTool.DomainService.Interfaces;
using Ray.BiliBiliTool.Infrastructure.Cookie;

namespace Ray.BiliBiliTool.Web.UnitTests;

public class TaskRecoveryOutcomeEnhancementTests
{
    [Fact]
    public async Task FailedOpenPreventsTheShareWrite()
    {
        var calls = new List<string>();
        var executor = Executor((method, arguments) =>
        {
            calls.Add(method);
            return method switch
            {
                nameof(IVideoDomainService.GetRandomVideoForWatchAndShare) => Task.FromResult(Video()),
                nameof(IVideoDomainService.OpenVideo) => Task.FromResult(false),
                _ => throw new InvalidOperationException("Share must not be attempted"),
            };
        });
        await Assert.ThrowsAsync<BiliBusinessException>(() => ExecuteShareAsync(executor));
        Assert.Equal(new[] { nameof(IVideoDomainService.GetRandomVideoForWatchAndShare), nameof(IVideoDomainService.OpenVideo) }, calls);
    }

    [Fact]
    public async Task CancelledOpenPreventsSharingAndPropagatesTheCancellation()
    {
        var executor = Executor((method, arguments) => method switch
        {
            nameof(IVideoDomainService.GetRandomVideoForWatchAndShare) => Task.FromResult(Video()),
            nameof(IVideoDomainService.OpenVideo) => Task.FromException<bool>(new OperationCanceledException()),
            _ => throw new InvalidOperationException("Share must not be attempted"),
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ExecuteShareAsync(executor));
    }

    private static Task ExecuteShareAsync(TaskRecoveryExecutor executor)
    {
        var task = TaskCatalog.All.Single(definition => definition.TaskKey == "DailyTaskAppService");
        return executor.ExecuteAsync(1001, task, task.Items.Single(item => item.ItemKey == TaskCatalog.ShareItemKey));
    }

    private static TaskRecoveryExecutor Executor(Func<string, object?[], object?> handler)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["BiliBiliCookies:0"] = "DedeUserID=1001;bili_jct=synthetic;SESSDATA=synthetic" }).Build();
        var video = DispatchProxy.Create<IVideoDomainService, ApiProxy>();
        ((ApiProxy)(object)video).Handler = handler;
        return new(new CookieStrFactory<BiliCookie>(config), config, null!, video, null!, null!,
            new ServiceCollection().BuildServiceProvider(), NullLogger<TaskRecoveryExecutor>.Instance, new Guard());
    }

    private static VideoInfoDto Video() => new() { Aid = "123", Bvid = "BVsynthetic", Title = "synthetic" };

    public class ApiProxy : DispatchProxy
    {
        public Func<string, object?[], object?> Handler { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? arguments) => Handler(method!.Name, arguments ?? []);
    }

    private sealed class Guard : ICookieTaskGuard
    {
        public Task EnsureValidAsync(string userId, string cookie, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
