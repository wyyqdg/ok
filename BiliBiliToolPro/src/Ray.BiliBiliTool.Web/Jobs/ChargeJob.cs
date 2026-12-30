using Quartz;
using Ray.BiliBiliTool.Application.Contracts;
using Ray.BiliBiliTool.Web.Services;

namespace Ray.BiliBiliTool.Web.Jobs;

[DisallowConcurrentExecution]
public class ChargeJob(
    ILogger<ChargeJob> logger,
    IChargeTaskAppService appService,
    ITaskFailureBatchMonitor? failureMonitor = null
) : BaseJob<ChargeJob>(logger, failureMonitor, appService)
{
    public static readonly JobKey Key = new(nameof(ChargeJob), Constants.BiliJobGroup);
}
