using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Ray.BiliBiliTool.Agent.Tieba;

namespace Ray.BiliBiliTool.Agent.Tieba;

/// <summary>贴吧相关客户端的注册扩展</summary>
public static class TiebaClientExtensions
{
    public const string HttpClientName = "tieba";

    /// <summary>
    /// 注册贴吧接口客户端与上游脚本客户端。
    /// </summary>
    public static IServiceCollection AddTiebaClients(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services
            .AddHttpClient(
                HttpClientName,
                client =>
                {
                    client.Timeout = TimeSpan.FromSeconds(30);
                    client.DefaultRequestHeaders.TryAddWithoutValidation(
                        "User-Agent",
                        "Mozilla/5.0 (Windows NT 6.1; WOW64) AppleWebKit/537.36 "
                            + "(KHTML, like Gecko) Chrome/39.0.2171.71 Safari/537.36"
                    );
                    client.DefaultRequestHeaders.TryAddWithoutValidation(
                        "Cache-Control",
                        "no-cache"
                    );
                }
            )
            .ConfigurePrimaryHttpMessageHandler(() =>
                new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }
            );

        services.AddScoped<ITiebaApi, TiebaApi>();
        services.AddScoped<ITiebaUpstreamClient, TiebaUpstreamClient>();
        return services;
    }
}
