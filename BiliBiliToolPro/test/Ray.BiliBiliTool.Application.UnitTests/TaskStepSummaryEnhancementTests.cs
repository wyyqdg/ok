using Ray.BiliBiliTool.Application.Contracts;
using Ray.BiliBiliTool.Domain.Tasks;

namespace Ray.BiliBiliTool.Application.UnitTests;

public class TaskStepSummaryEnhancementTests
{
    [Fact]
    public void Summary_SeparatesSuccessfulSkippedAndFailedStepsAndPrioritizesFailures()
    {
        using var steps = new TaskStepAccumulator();
        TaskStepAccumulator.Record("签到", TaskStepStatus.Succeeded);
        TaskStepAccumulator.Record("分享", TaskStepStatus.Skipped, "接口返回 -403，未确认完成");
        TaskStepAccumulator.Record("投币", TaskStepStatus.Failed, "余额查询失败");
        Assert.True(steps.HasFailures);
        Assert.StartsWith("步骤：成功 1 / 跳过 1 / 失败 1；投币：失败（余额查询失败）", steps.Summary);
        Assert.Contains("分享：跳过", steps.Summary);
        Assert.Contains("签到：成功", steps.Summary);
    }

    [Theory]
    [InlineData(TaskStepStatus.Skipped)]
    [InlineData(TaskStepStatus.Succeeded)]
    public void LaterSuccessCannotOverwriteAnEarlierFailure(TaskStepStatus later)
    {
        using var steps = new TaskStepAccumulator();
        TaskStepAccumulator.Record("投币", TaskStepStatus.Failed, "未获服务端确认");
        TaskStepAccumulator.Record("投币", later);
        Assert.Equal(TaskStepStatus.Failed, Assert.Single(steps.Results).Status);
        Assert.Contains("未获服务端确认", steps.Summary);
    }

    [Fact]
    public void ExplicitSkipCannotBeOverwrittenByTheInterceptorSuccessCallback()
    {
        using var failure = new TaskExecutionFailureScope();
        TaskStepAccumulator.Record("漫画阅读", TaskStepStatus.Skipped, "未配置目标");
        TaskStepAccumulator.Record("漫画阅读", TaskStepStatus.Succeeded);
        Assert.False(failure.HasFailures);
        Assert.Contains("跳过 1 / 失败 0", failure.Summary);
        Assert.DoesNotContain("漫画阅读：成功", failure.Summary);
    }

    [Fact]
    public void NestedAccountResultsAreMergedIntoTheManualExecutionSummary()
    {
        using var manual = new TaskStepAccumulator();
        using (var account = new TaskExecutionFailureScope())
        {
            TaskStepAccumulator.Record("漫画签到", TaskStepStatus.Succeeded);
            TaskStepAccumulator.Record("漫画阅读", TaskStepStatus.Skipped, "未配置目标");
            Assert.Contains("成功 1 / 跳过 1", account.Summary);
        }
        Assert.Equal(2, manual.Results.Count);
        Assert.Contains("漫画签到：成功", manual.Summary);
    }

    [Fact]
    public async Task ParallelAccountScopesKeepTheirOwnResultsIsolated()
    {
        async Task<string?> RunAsync(string name)
        {
            using var account = new TaskExecutionFailureScope();
            await Task.Yield();
            TaskStepAccumulator.Record(name, TaskStepStatus.Succeeded);
            await Task.Yield();
            return account.Summary;
        }
        var results = await Task.WhenAll(RunAsync("账号一"), RunAsync("账号二"));
        Assert.Contains("账号一", results[0]);
        Assert.DoesNotContain("账号二", results[0]);
        Assert.Contains("账号二", results[1]);
        Assert.DoesNotContain("账号一", results[1]);
    }

    [Theory]
    [InlineData("SESSDATA=synthetic-secret; code=-101")]
    [InlineData("bili_jct=synthetic-secret&aid=123")]
    [InlineData("{\"access_key\":\"synthetic-secret\",\"code\":-101}")]
    [InlineData("{\"refresh_token\": \"synthetic-secret\"}")]
    [InlineData("Bearer synthetic-secret")]
    public void SummaryRedactsCredentialsBeforeRetainingOrPersistingThem(string reason)
    {
        using var steps = new TaskStepAccumulator();
        TaskStepAccumulator.Record("请求", TaskStepStatus.Failed, reason);
        Assert.DoesNotContain("synthetic-secret", Assert.Single(steps.Results).Reason);
        Assert.DoesNotContain("synthetic-secret", steps.Summary);
        Assert.Contains("***", steps.Summary);
    }

    [Fact]
    public void SummaryIsBoundedAndDoesNotLoseAFailureAfterTheStepLimit()
    {
        using var steps = new TaskStepAccumulator();
        for (int position = 0; position < 100; position++)
            TaskStepAccumulator.Record("步骤" + position, TaskStepStatus.Succeeded, new string('长', 200));
        TaskStepAccumulator.Record("最终请求", TaskStepStatus.Failed, "最终请求未确认\r\n禁止重试");
        Assert.Equal(64, steps.Results.Count);
        Assert.True(steps.HasFailures);
        Assert.True(steps.Summary!.Length <= 512);
        Assert.Contains("最终请求：失败", steps.Summary);
        Assert.DoesNotContain('\n', steps.Summary);
    }

    [Fact]
    public void TransportExceptionsDoNotExposeTheirRawRequestDetails()
    {
        var reason = TaskStepAccumulator.DescribeException(new HttpRequestException("synthetic-private-request"));
        Assert.DoesNotContain("synthetic-private-request", reason);
        Assert.Contains("网络请求失败", reason);
    }

    [Fact]
    public void DisposedScopesDoNotLeakIntoTheNextExecution()
    {
        using (var first = new TaskStepAccumulator())
            TaskStepAccumulator.Record("旧任务", TaskStepStatus.Failed, "失败");
        using var next = new TaskStepAccumulator();
        Assert.Empty(next.Results);
        Assert.Null(next.Summary);
    }
}
