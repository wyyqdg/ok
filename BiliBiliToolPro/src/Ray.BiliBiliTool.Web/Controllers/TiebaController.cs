using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Ray.BiliBiliTool.Application.Contracts.Tieba;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Web.Jobs;
using Ray.BiliBiliTool.Web.Services.Pages.Tieba;

namespace Ray.BiliBiliTool.Web.Controllers;

/// <summary>
/// 贴吧签到触发接口：立即执行一次贴吧签到任务（结果写入面板日志与执行记录）。
/// </summary>
[ApiController]
[Route("api/tieba")]
[Authorize]
public class TiebaController(
    IOptionsMonitor<TiebaTaskOptions> tiebaTaskOptions,
    TiebaRunState runState,
    ITiebaAccountPageWorkflow accountPageWorkflow
) : ControllerBase
{
    [HttpPost("run")]
    public async Task<IActionResult> Run()
    {
        try
        {
            if (!await accountPageWorkflow.RunNowAsync(HttpContext.RequestAborted))
                return Conflict(new { ok = false, message = "已有贴吧签到任务正在排队或运行，请稍后再试" });
            return Accepted(new { ok = true, message = "已加入签到队列，执行过程请查看面板日志" });
        }
        catch (InvalidOperationException error)
        {
            return BadRequest(new { ok = false, message = error.Message });
        }
    }

    /// <summary>同步上游脚本：拉取仓库最新脚本并记录版本信息。</summary>
    [HttpPost("sync-upstream")]
    public async Task<IActionResult> SyncUpstream()
    {
        var state = await accountPageWorkflow.SyncUpstreamAsync();
        return Ok(ToUpstreamResponse(state));
    }

    /// <summary>检查上游脚本更新，只记录远端状态，不覆盖本地参考副本。</summary>
    [HttpPost("check-upstream")]
    public async Task<IActionResult> CheckUpstream()
    {
        var state = await accountPageWorkflow.CheckUpstreamAsync();
        return Ok(ToUpstreamResponse(state));
    }

    /// <summary>返回贴吧签到的当前配置，供网关总控页读取真实配置。</summary>
    [HttpGet("status")]
    public async Task<IActionResult> Status()
    {
        var options = tiebaTaskOptions.CurrentValue;
        var accounts = await accountPageWorkflow.GetAllAccountsAsync();
        var upstream = await accountPageWorkflow.GetUpstreamStateAsync();
        var report = runState.LastReport;
        var now = DateTimeOffset.UtcNow;
        return Ok(
            new
            {
                ok = true,
                cron = options.Cron,
                isEnable = options.IsEnable,
                upstreamRepo = options.UpstreamRepo,
                upstreamBranch = options.UpstreamBranch,
                upstreamFile = options.UpstreamFile,
                jobName = TiebaJob.Key.Name,
                jobGroup = TiebaJob.Key.Group,
                isRunning = runState.IsRunning,
                isQueued = runState.IsQueued,
                startedAt = runState.StartedAt,
                finishedAt = runState.FinishedAt,
                message = runState.Message,
                accountCount = accounts.Count,
                todayDate = TiebaRunReport.GetBeijingDate(now).ToString("yyyy-MM-dd"),
                hasTodayRecord = report?.IsToday(now) == true,
                isTodayComplete = report?.IsToday(now) == true && report.IsComplete(),
                todayTotals = report?.IsToday(now) == true ? report.GetTotals() : null,
                lastReport = report,
                isReportPersisted = runState.IsReportPersisted,
                upstreamCommitSha = upstream.CommitSha,
                upstreamCommitTitle = upstream.CommitTitle,
                upstreamCommitDate = upstream.CommitDate,
                upstreamLocalSha = upstream.LocalSha256,
                upstreamLastCheckedAt = upstream.LastCheckedAt,
                hasLocalVersion = upstream.HasLocalVersion,
                hasUpdate = upstream.HasUpdate,
                needsSync = upstream.NeedsSync,
            }
        );
    }

    private static object ToUpstreamResponse(TiebaUpstreamState state) =>
        new
        {
            ok = true,
            repo = state.Repo,
            branch = state.Branch,
            file = state.File,
            upstreamSha256 = state.UpstreamSha256,
            localSha256 = state.LocalSha256,
            commitSha = state.CommitSha,
            commitTitle = state.CommitTitle,
            commitDate = state.CommitDate,
            lastCheckedAt = state.LastCheckedAt,
            localScriptPath = state.LocalScriptPath,
            hasLocalVersion = state.HasLocalVersion,
            hasCheckedUpstream = state.HasCheckedUpstream,
            needsSync = state.NeedsSync,
            hasUpdate = state.HasUpdate,
        };
}
