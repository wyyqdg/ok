using Quartz;
using Ray.BiliBiliTool.Application.Contracts;
using Ray.BiliBiliTool.Web.Services;

namespace Ray.BiliBiliTool.Web.Jobs;

public class MangaJob(
    ILogger<MangaJob> logger,
    IMangaTaskAppService appService,
    ITaskFailureBatchMonitor? failureMonitor = null
) : BaseJob<MangaJob>(logger, failureMonitor, appService)
{
    public static readonly JobKey Key = new(nameof(MangaJob), Constants.BiliJobGroup);
}
