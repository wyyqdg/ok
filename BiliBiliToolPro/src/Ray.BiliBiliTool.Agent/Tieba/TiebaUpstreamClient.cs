using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Ray.BiliBiliTool.Agent.GitHub;
using Ray.BiliBiliTool.Agent.Tieba.Dtos;

namespace Ray.BiliBiliTool.Agent.Tieba;

/// <summary>
/// 贴吧脚本上游仓库客户端：拉取上游脚本内容并读取最新提交，用于跟踪上游更新。
/// </summary>
public interface ITiebaUpstreamClient
{
    /// <summary>拉取上游脚本内容及其 SHA256</summary>
    Task<TiebaUpstreamScript> GetScriptAsync(
        string repo,
        string branch,
        string file,
        CancellationToken cancellationToken
    );

    /// <summary>读取上游最新提交信息</summary>
    Task<TiebaUpstreamCommit?> GetLatestCommitAsync(
        string repo,
        string branch,
        CancellationToken cancellationToken
    );
}

/// <inheritdoc cref="ITiebaUpstreamClient" />
public class TiebaUpstreamClient(
    IGitHubClient gitHubClient,
    IHttpClientFactory httpClientFactory,
    ILogger<TiebaUpstreamClient> logger
) : ITiebaUpstreamClient
{
    public async Task<TiebaUpstreamScript> GetScriptAsync(
        string repo,
        string branch,
        string file,
        CancellationToken cancellationToken
    )
    {
        var url = $"https://raw.githubusercontent.com/{repo}/{branch}/{file.Replace(" ", "%20")}";
        var client = httpClientFactory.CreateClient(TiebaClientExtensions.HttpClientName);
        using var response = await client.GetAsync(url, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"拉取上游脚本失败：HTTP {(int)response.StatusCode} {url}"
            );
        }

        var content = await response.Content.ReadAsStringAsync(cancellationToken);
        var bytes = Encoding.UTF8.GetBytes(content);
        var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        logger.LogInformation("已拉取上游脚本 {url}，SHA256={sha}", url, sha);
        return new TiebaUpstreamScript(content, sha);
    }

    public async Task<TiebaUpstreamCommit?> GetLatestCommitAsync(
        string repo,
        string branch,
        CancellationToken cancellationToken
    )
    {
        var commit = await gitHubClient.GetLatestCommitAsync(repo, branch, cancellationToken);
        if (commit is null)
            logger.LogWarning("读取上游提交信息失败：{repo}/{branch}", repo, branch);

        return commit is null
            ? null
            : new TiebaUpstreamCommit(commit.Sha, commit.Title, commit.UpdatedAt);
    }
}
