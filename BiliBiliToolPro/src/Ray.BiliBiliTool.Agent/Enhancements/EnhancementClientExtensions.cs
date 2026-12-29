using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Ray.BiliBiliTool.Config.Options;
using Refit;

namespace Ray.BiliBiliTool.Agent.Enhancements;

public static class EnhancementClientExtensions
{
    public static IServiceCollection AddBiliEnhancementClients(this IServiceCollection services)
    {
        services.AddRefitClient<ITvPassportApi>()
            .ConfigureHttpClient(client =>
            {
                client.BaseAddress = new Uri("https://passport.bilibili.com");
                client.Timeout = TimeSpan.FromSeconds(20);
                client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", PassportTvLoginRequestSigner.UserAgent);
            })
            .ConfigurePrimaryHttpMessageHandler(CreateHandler);

        services.AddRefitClient<IEnhancedVipApi>()
            .ConfigureHttpClient((provider, client) =>
            {
                client.BaseAddress = new Uri("https://api.bilibili.com");
                client.Timeout = TimeSpan.FromSeconds(30);
                client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
                    provider.GetRequiredService<IOptionsMonitor<SecurityOptions>>().CurrentValue.UserAgentApp);
            })
            .ConfigurePrimaryHttpMessageHandler(CreateHandler);

        services.AddRefitClient<IFavoriteCollectionApi>()
            .ConfigureHttpClient((provider, client) =>
            {
                client.BaseAddress = new Uri("https://api.bilibili.com");
                client.Timeout = TimeSpan.FromSeconds(30);
                client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
                    provider.GetRequiredService<IOptionsMonitor<SecurityOptions>>().CurrentValue.UserAgent);
            })
            .ConfigurePrimaryHttpMessageHandler(CreateHandler);

        return services;
    }

    private static HttpMessageHandler CreateHandler() => new HttpClientHandler
    {
        UseCookies = false,
        AllowAutoRedirect = false,
    };
}
