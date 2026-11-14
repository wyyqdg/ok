using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Ray.BiliBiliTool.DomainService.Interfaces;

namespace Ray.BiliBiliTool.Web.Controllers;

/// <summary>面板上游更新检查接口。</summary>
[ApiController]
[Route("api/panel")]
[Authorize]
public class PanelUpstreamController(IPanelUpstreamDomainService panelUpstreamDomainService)
    : ControllerBase
{
    /// <summary>检查面板源码上游（RayWangQvQ/BiliBiliToolPro）是否有更新。</summary>
    [HttpGet("upstream")]
    public async Task<IActionResult> Upstream(CancellationToken cancellationToken)
    {
        var state = await panelUpstreamDomainService.CheckAsync(cancellationToken);
        return Ok(
            new
            {
                ok = true,
                localVersion = state.LocalVersion,
                localCommit = state.LocalCommit,
                repo = state.Repo,
                branch = state.Branch,
                upstreamCommitSha = state.UpstreamCommitSha,
                upstreamCommitTitle = state.UpstreamCommitTitle,
                upstreamCommitDate = state.UpstreamCommitDate,
                latestReleaseTag = state.LatestReleaseTag,
                latestReleaseTitle = state.LatestReleaseTitle,
                latestReleaseDate = state.LatestReleaseDate,
                hasUpdate = state.HasUpdate,
                message = state.Message,
            }
        );
    }
}
