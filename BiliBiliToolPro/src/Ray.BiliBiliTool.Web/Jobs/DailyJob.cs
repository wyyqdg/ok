using Quartz;
using Ray.BiliBiliTool.Application.Contracts;
using Ray.BiliBiliTool.Web.Services;

namespace Ray.BiliBiliTool.Web.Jobs;

[DisallowConcurrentExecution]
public class DailyJob(
    ILogger<DailyJob> logger,
    IDailyTaskAppService appService,
    ITaskFailureBatchMonitor? failureMonitor = null
) : BaseJob<DailyJob>(logger, failureMonitor, appService)
{
    public static readonly JobKey Key = new(nameof(DailyJob), Constants.BiliJobGroup);
}
