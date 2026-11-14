using Microsoft.Extensions.DependencyInjection;
using Ray.BiliBiliTool.Agent.GitHub;

namespace Ray.BiliBiliTool.Agent.GitHub;

/// <summary>GitHub 客户端注册扩展</summary>
public static class GitHubClientExtensions
{
    public const string HttpClientName = "github";

    /// <summary>注册 GitHub 公开信息客户端（atom feed，避开 API 限流）。</summary>
    public static IServiceCollection AddGitHubClients(this IServiceCollection services)
    {
        services.AddHttpClient(HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(30));
        services.AddScoped<IGitHubClient, GitHubClient>();
        return services;
    }
}
