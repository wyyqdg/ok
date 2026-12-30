using Quartz;
using Ray.BiliBiliTool.Application.Contracts;
using Ray.BiliBiliTool.Web.Services;

namespace Ray.BiliBiliTool.Web.Jobs;

public class WatchLaterCleanupJob(
    ILogger<WatchLaterCleanupJob> logger,
    IWatchLaterCleanupAppService appService,
    ITaskFailureBatchMonitor? failureMonitor = null
) : BaseJob<WatchLaterCleanupJob>(logger, failureMonitor, appService)
{
    public static readonly JobKey Key = new(nameof(WatchLaterCleanupJob), Constants.BiliJobGroup);
}
