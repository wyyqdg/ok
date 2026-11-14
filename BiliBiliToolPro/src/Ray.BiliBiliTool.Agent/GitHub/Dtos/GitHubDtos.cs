namespace Ray.BiliBiliTool.Agent.GitHub.Dtos;

/// <summary>GitHub 仓库最新提交（来自 atom feed）</summary>
public sealed class GitHubCommit(string sha, string title, string updatedAt)
{
    public string Sha { get; } = sha;

    public string Title { get; } = title;

    public string UpdatedAt { get; } = updatedAt;
}

/// <summary>GitHub 仓库最新 Release（来自 atom feed）</summary>
public sealed class GitHubRelease(string tag, string title, string updatedAt)
{
    /// <summary>Release 标签（如 4.2.3）</summary>
    public string Tag { get; } = tag;

    public string Title { get; } = title;

    public string UpdatedAt { get; } = updatedAt;
}
