using Quartz;
using Ray.BiliBiliTool.Application.Contracts;
using Ray.BiliBiliTool.Web.Services;

namespace Ray.BiliBiliTool.Web.Jobs;

[DisallowConcurrentExecution]
public class UnfollowBatchedJob(
    ILogger<UnfollowBatchedJob> logger,
    IUnfollowBatchedTaskAppService appService,
    ITaskFailureBatchMonitor? failureMonitor = null
) : BaseJob<UnfollowBatchedJob>(logger, failureMonitor, appService)
{
    public static readonly JobKey Key = new(nameof(UnfollowBatchedJob), Constants.BiliJobGroup);
}
