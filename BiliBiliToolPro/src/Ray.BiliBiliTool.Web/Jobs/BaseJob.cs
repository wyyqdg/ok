using System.Reflection;
using BlazingQuartz.Jobs.Abstractions;
using Quartz;
using Ray.BiliBiliTool.Application.Contracts;
using Ray.BiliBiliTool.Web.Services;
using Ray.Serilog.Sinks.Batched;
using Serilog.Context;

namespace Ray.BiliBiliTool.Web.Jobs;

public abstract class BaseJob<TJob>(
    ILogger<TJob> logger,
    ITaskFailureBatchMonitor? failureMonitor = null,
    IAppService? appService = null
) : IJob
    where TJob : BaseJob<TJob>
{
    protected ILogger<TJob> Logger { get; } = logger;

    public async ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        // Quartz creates a one-off simple trigger for the panel's run-now action.
        using var notificationScope = new TaskFailureNotificationScope(
            suppress: context.Trigger is not ICronTrigger
        );
        using var failureBatch = TaskFailureNotificationScope.IsSuppressed
            ? null
            : failureMonitor?.BeginBatch();
        var fireInstanceId = context.FireInstanceId;

        using (LogContext.PushProperty("FireInstanceId", fireInstanceId))
        using (
            LogContext.PushProperty(
                Ray.Serilog.Sinks.Batched.Constants.GroupPropertyKey,
                fireInstanceId
            )
        )
        {
            try
            {
                logger.LogInformation($"{typeof(TJob).Name} started.");
                cancellationToken.ThrowIfCancellationRequested();
                await DoExecuteAsync(context, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                context.SetIsSuccess(false);
                throw;
            }
            catch (Exception e)
            {
                context.SetIsSuccess(false);
                context.Result = "执行异常，请查看任务日志";
                logger.LogError(e, e.Message);
                var taskKey = TaskFailureNotificationCatalog.TaskKeyForJob(typeof(TJob).Name);
                if (
                    !TaskFailureNotificationScope.IsSuppressed
                    && failureMonitor is not null
                    && taskKey is not null
                )
                {
                    try
                    {
                        await failureMonitor.RecordFailureAsync(null, taskKey, cancellationToken);
                    }
                    catch (Exception)
                    {
                        logger.LogWarning("任务失败汇总记录暂时无法保存");
                    }
                }
            }
            finally
            {
                logger.LogInformation("---");
                logger.LogInformation(
                    "{version} 开源 by {url}",
                    Config.AppVersion.DisplayOf(typeof(Program).Assembly),
                    Config.Constants.SourceCodeUrl + Environment.NewLine
                );
            }
        }

        try
        {
            await BatchSinkManager.FlushAsync(fireInstanceId);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Fail to push logs");
        }
    }

    protected virtual async Task DoExecuteAsync(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        if (appService is IAccountBatchAppService batch)
        {
            var result = await batch.RunBatchAsync(cancellationToken);
            context.SetIsSuccess(result.Failed == 0);
            context.Result = result.Summary;
            return;
        }
        if (appService is null) throw new InvalidOperationException("未配置任务执行服务");
        await appService.DoTaskAsync(cancellationToken);
        context.SetIsSuccess(true);
    }
}
