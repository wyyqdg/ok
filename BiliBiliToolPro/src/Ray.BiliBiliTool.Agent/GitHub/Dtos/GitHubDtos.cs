namespace Ray.BiliBiliTool.Agent.GitHub.Dtos;

/// <summary>GitHub 仓库最新提交（来自 atom feed）</summary>
public sealed class GitHubCommit(string sha, string title, string updatedAt)
{
    public string Sha { get; } = sha;

    public string Title { get; } = title;

    public string UpdatedAt { get; } = updatedAt;
}
