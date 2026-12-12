using System.Reflection;
using Microsoft.Extensions.Logging;
using Ray.BiliBiliTool.Agent.GitHub;
using Ray.BiliBiliTool.DomainService.Dtos;
using Ray.BiliBiliTool.DomainService.Interfaces;

namespace Ray.BiliBiliTool.DomainService;

/// <summary>
/// 面板源码上游更新检查：比对本地构建提交与上游 main 最新提交、最新 Release。
/// 本地提交号由发布命令注入 InformationalVersion（如 0.0.0-dev+401698e8）。
/// </summary>
public class PanelUpstreamDomainService(
    IGitHubClient gitHubClient,
    ILogger<PanelUpstreamDomainService> logger
) : IPanelUpstreamDomainService
{
    public const string Repo = "RayWangQvQ/BiliBiliToolPro";
    public const string Branch = "main";

    public Task<PanelUpstreamState> CheckAsync(CancellationToken cancellationToken = default)
    {
        var (localVersion, localCommit) = ReadLocalVersion();
        return CheckAsync(localVersion, localCommit, cancellationToken);
    }

    internal async Task<PanelUpstreamState> CheckAsync(
        string localVersion,
        string localCommit,
        CancellationToken cancellationToken = default
    )
    {
        var localCommitSha = ReadCommitSha(localCommit);

        var commit = await gitHubClient.GetLatestCommitAsync(Repo, Branch, cancellationToken);
        var release = await gitHubClient.GetLatestReleaseAsync(Repo, cancellationToken);

        bool hasUpdate;
        string message;
        if (commit is null)
        {
            hasUpdate = false;
            message = "读取上游提交信息失败，请稍后重试";
        }
        else if (string.IsNullOrEmpty(localCommitSha))
        {
            hasUpdate = false;
            message = "本地构建未注入有效提交号，无法比对（发布时请传 InformationalVersion）";
        }
        else
        {
            hasUpdate = !commit.Sha.StartsWith(localCommitSha, StringComparison.OrdinalIgnoreCase);
            message = hasUpdate ? "上游有更新" : "已是最新";
        }

        logger.LogInformation(
            "面板上游检查完成：local={localCommit} upstream={upstreamCommit} hasUpdate={hasUpdate}",
            localCommit,
            commit?.Sha,
            hasUpdate
        );

        return new PanelUpstreamState(
            localVersion,
            localCommit,
            Repo,
            Branch,
            commit?.Sha ?? "",
            commit?.Title ?? "",
            commit?.UpdatedAt ?? "",
            release?.Tag ?? "",
            release?.Title ?? "",
            release?.UpdatedAt ?? "",
            hasUpdate,
            message
        );
    }

    internal static string ReadCommitSha(string? commit)
    {
        var sha = commit?.Split('.', 2)[0].Trim();
        return sha is { Length: >= 7 and <= 40 } && sha.All(Uri.IsHexDigit) ? sha : "";
    }

    private static (string Version, string Commit) ReadLocalVersion()
    {
        var informational = Assembly
            .GetEntryAssembly()
            ?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(informational))
            return ("", "");

        // 形如 "0.0.0-dev+401698e8"；若 MSBuild 又追加了 SourceRevision，则为
        // "0.0.0-dev+401698e8+401698e8"，此时取最后一段作为提交号。
        var segments = informational.Split('+', StringSplitOptions.RemoveEmptyEntries);
        var version = segments.Length > 0 ? segments[0] : "";
        var commit = segments.Length > 1 ? segments[^1].Trim() : "";
        return (version, commit);
    }
}
