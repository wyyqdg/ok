namespace Ray.BiliBiliTool.DomainService.Dtos;

/// <summary>面板源码上游更新状态</summary>
public sealed class PanelUpstreamState(
    string localVersion,
    string localCommit,
    string repo,
    string branch,
    string upstreamCommitSha,
    string upstreamCommitTitle,
    string upstreamCommitDate,
    string latestReleaseTag,
    string latestReleaseTitle,
    string latestReleaseDate,
    bool hasUpdate,
    string message
)
{
    /// <summary>本地展示版本（非 CI 产物为空，界面显示「开发版」）</summary>
    public string LocalVersion { get; } = localVersion;

    /// <summary>本地构建提交号（发布命令注入，可能为空）</summary>
    public string LocalCommit { get; } = localCommit;

    public string Repo { get; } = repo;

    public string Branch { get; } = branch;

    public string UpstreamCommitSha { get; } = upstreamCommitSha;

    public string UpstreamCommitTitle { get; } = upstreamCommitTitle;

    public string UpstreamCommitDate { get; } = upstreamCommitDate;

    public string LatestReleaseTag { get; } = latestReleaseTag;

    public string LatestReleaseTitle { get; } = latestReleaseTitle;

    public string LatestReleaseDate { get; } = latestReleaseDate;

    public bool HasUpdate { get; } = hasUpdate;

    public string Message { get; } = message;
}
