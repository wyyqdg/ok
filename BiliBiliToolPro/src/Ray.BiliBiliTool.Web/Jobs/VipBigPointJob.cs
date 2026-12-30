using Quartz;
using Ray.BiliBiliTool.Application.Contracts;
using Ray.BiliBiliTool.Web.Services;

namespace Ray.BiliBiliTool.Web.Jobs;

public class VipBigPointJob(
    ILogger<VipBigPointJob> logger,
    IVipBigPointAppService appService,
    ITaskFailureBatchMonitor? failureMonitor = null
) : BaseJob<VipBigPointJob>(logger, failureMonitor, appService)
{
    public static readonly JobKey Key = new(nameof(VipBigPointJob), Constants.BiliJobGroup);
}
