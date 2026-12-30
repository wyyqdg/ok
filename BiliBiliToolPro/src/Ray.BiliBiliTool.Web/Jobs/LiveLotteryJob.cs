using Quartz;
using Ray.BiliBiliTool.Application.Contracts;
using Ray.BiliBiliTool.Web.Services;

namespace Ray.BiliBiliTool.Web.Jobs;

public class LiveLotteryJob(
    ILogger<LiveLotteryJob> logger,
    ILiveLotteryTaskAppService appService,
    ITaskFailureBatchMonitor? failureMonitor = null
) : BaseJob<LiveLotteryJob>(logger, failureMonitor, appService)
{
    public static readonly JobKey Key = new(nameof(LiveLotteryJob), Constants.BiliJobGroup);
}
