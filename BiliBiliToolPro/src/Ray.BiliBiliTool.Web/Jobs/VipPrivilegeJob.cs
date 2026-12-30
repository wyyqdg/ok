using Quartz;
using Ray.BiliBiliTool.Application.Contracts;
using Ray.BiliBiliTool.Web.Services;

namespace Ray.BiliBiliTool.Web.Jobs;

public class VipPrivilegeJob(
    ILogger<VipPrivilegeJob> logger,
    IVipPrivilegeTaskAppService appService,
    ITaskFailureBatchMonitor? failureMonitor = null
) : BaseJob<VipPrivilegeJob>(logger, failureMonitor, appService)
{
    public static readonly JobKey Key = new(nameof(VipPrivilegeJob), Constants.BiliJobGroup);
}
