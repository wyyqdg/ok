using System.Xml.Linq;
using Microsoft.Extensions.Logging;
using Ray.BiliBiliTool.Agent.GitHub.Dtos;

namespace Ray.BiliBiliTool.Agent.GitHub;

/// <summary>
/// GitHub 公开信息客户端：通过 atom feed 读取仓库最新提交与最新 Release。
/// </summary>
public interface IGitHubClient
{
    /// <summary>读取仓库分支的最新提交</summary>
    Task<GitHubCommit?> GetLatestCommitAsync(
        string repo,
        string branch,
        CancellationToken cancellationToken
    );

    /// <summary>读取仓库的最新 Release</summary>
    Task<GitHubRelease?> GetLatestReleaseAsync(string repo, CancellationToken cancellationToken);
}

/// <inheritdoc cref="IGitHubClient" />
public class GitHubClient(IHttpClientFactory httpClientFactory, ILogger<GitHubClient> logger)
    : IGitHubClient
{
    private static readonly XNamespace Atom = "http://www.w3.org/2005/Atom";

    public async Task<GitHubCommit?> GetLatestCommitAsync(
        string repo,
        string branch,
        CancellationToken cancellationToken
    )
    {
        var entry = await ReadFirstEntryAsync(
            $"https://github.com/{repo}/commits/{branch}.atom",
            cancellationToken
        );
        if (entry is null)
            return null;

        return new GitHubCommit(
            LastSegment(EntryId(entry)),
            entry.Element(Atom + "title")?.Value?.Trim() ?? string.Empty,
            entry.Element(Atom + "updated")?.Value ?? string.Empty
        );
    }

    public async Task<GitHubRelease?> GetLatestReleaseAsync(
        string repo,
        CancellationToken cancellationToken
    )
    {
        var entry = await ReadFirstEntryAsync(
            $"https://github.com/{repo}/releases.atom",
            cancellationToken
        );
        if (entry is null)
            return null;

        return new GitHubRelease(
            LastSegment(EntryId(entry)),
            entry.Element(Atom + "title")?.Value?.Trim() ?? string.Empty,
            entry.Element(Atom + "updated")?.Value ?? string.Empty
        );
    }

    private async Task<XElement?> ReadFirstEntryAsync(
        string url,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var client = httpClientFactory.CreateClient(GitHubClientExtensions.HttpClientName);
            using var response = await client.GetAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "读取 GitHub 信息失败：HTTP {status} {url}",
                    (int)response.StatusCode,
                    url
                );
                return null;
            }

            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            var document = XDocument.Parse(content);
            return document.Root?.Element(Atom + "entry");
        }
        catch (System.Xml.XmlException e)
        {
            logger.LogWarning(e, "解析 GitHub atom 失败：{url}", url);
            return null;
        }
    }

    private static string EntryId(XElement entry) =>
        entry.Element(Atom + "id")?.Value ?? string.Empty;

    private static string LastSegment(string value) =>
        value.Contains('/') ? value[(value.LastIndexOf('/') + 1)..] : value;
}
