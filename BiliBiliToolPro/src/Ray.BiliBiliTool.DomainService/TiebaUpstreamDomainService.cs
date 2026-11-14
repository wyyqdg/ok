using Microsoft.Extensions.Logging;
using Ray.BiliBiliTool.Agent.Tieba;
using Ray.BiliBiliTool.DomainService.Dtos.Tieba;
using Ray.BiliBiliTool.DomainService.Interfaces;

namespace Ray.BiliBiliTool.DomainService;

/// <summary>
/// 贴吧脚本上游版本查询：拉取上游脚本内容与最新提交，供面板跟踪上游更新。
/// </summary>
public class TiebaUpstreamDomainService(
    ITiebaUpstreamClient upstreamClient,
    ILogger<TiebaUpstreamDomainService> logger
) : ITiebaUpstreamDomainService
{
    public async Task<TiebaUpstreamSnapshot> FetchAsync(
        string repo,
        string branch,
        string file,
        CancellationToken cancellationToken
    )
    {
        if (string.IsNullOrWhiteSpace(repo) || string.IsNullOrWhiteSpace(file))
            throw new InvalidOperationException("上游仓库与脚本文件不能为空");

        var script = await upstreamClient.GetScriptAsync(repo, branch, file, cancellationToken);
        var commit = await upstreamClient.GetLatestCommitAsync(repo, branch, cancellationToken);
        if (commit is null)
            logger.LogWarning("未能读取上游仓库 {repo} 的最新提交信息", repo);

        return new TiebaUpstreamSnapshot(
            repo,
            branch,
            file,
            script.Sha256,
            commit?.Sha,
            commit?.Title,
            commit?.UpdatedAt,
            script.Content,
            DateTimeOffset.UtcNow
        );
    }
}
