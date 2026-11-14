using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Ray.BiliBiliTool.Web.Services.ControlCenter;

namespace Ray.BiliBiliTool.Web.Controllers;

/// <summary>
/// 签到总控接口：用户手动触发时，一次性执行所有「已开启」的签到任务（忽略各自定时）。
/// 执行时间较长，POST 只负责启动，进度与结果通过 GET 轮询。
/// </summary>
[ApiController]
[Route("api/control-center")]
[Authorize]
public class ControlCenterController(ControlCenterService controlCenterService) : ControllerBase
{
    /// <summary>启动一次签到总控。已在运行时返回 409。force=true 时忽略「今日已完成」判定，强制重跑当天到期的任务。</summary>
    [HttpPost("run-all")]
    public IActionResult RunAll([FromQuery] bool force = false)
    {
        if (!controlCenterService.TryStart(force))
        {
            return Conflict(
                new
                {
                    ok = false,
                    isRunning = true,
                    message = "签到总控正在运行中，请稍后再试",
                }
            );
        }

        return Ok(
            new
            {
                ok = true,
                isRunning = true,
                message = force
                    ? "已启动签到总控（强制模式），正在执行"
                    : "已启动签到总控，正在执行",
            }
        );
    }

    /// <summary>查询签到总控的运行状态与最近一次报告。</summary>
    [HttpGet("status")]
    public IActionResult Status()
    {
        var state = controlCenterService.State;
        return Ok(
            new
            {
                ok = true,
                isRunning = state.IsRunning,
                startedAt = state.StartedAt,
                finishedAt = state.FinishedAt,
                error = state.Error,
                report = state.Report,
            }
        );
    }
}
