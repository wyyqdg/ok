using BlazingQuartz.Jobs.Abstractions;
using Quartz;
using Ray.BiliBiliTool.Application.Contracts;
using Ray.BiliBiliTool.Web.Services;

namespace Ray.BiliBiliTool.Web.Jobs;

[DisallowConcurrentExecution]
public class TiebaJob(
    ILogger<TiebaJob> logger,
    ITiebaTaskAppService appService,
    ITaskFailureBatchMonitor? failureMonitor = null
) : BaseJob<TiebaJob>(logger, failureMonitor)
{
    public static readonly JobKey Key = new(nameof(TiebaJob), Constants.BiliJobGroup);

    protected override async Task DoExecuteAsync(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        context.SetIsSuccess(false);
        var summary = await appService.RunAsync(cancellationToken);
        context.SetIsSuccess(summary.Success);
        context.Result = summary.Message;
    }
}
