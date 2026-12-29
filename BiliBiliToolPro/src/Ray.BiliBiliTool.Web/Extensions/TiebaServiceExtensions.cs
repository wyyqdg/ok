using Ray.BiliBiliTool.Agent.GitHub;
using Ray.BiliBiliTool.Agent.Tieba;
using Ray.BiliBiliTool.Application.Contracts.Tieba;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Web.Services.Pages.Tieba;

namespace Ray.BiliBiliTool.Web.Extensions;

public static class TiebaServiceExtensions
{
    public static IServiceCollection AddTiebaServices(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        if (configuration is IConfigurationRoot root)
            TiebaAccountPageWorkflow.CompactStoredAccounts(root);
        services.AddTiebaClients(configuration);
        services.AddGitHubClients();
        services.Configure<TiebaTaskOptions>(configuration.GetSection("TiebaTaskConfig"));
        services.AddSingleton<ITiebaRunReportStore, TiebaRunReportStore>();
        services.AddSingleton<TiebaRunState>();
        services.AddScoped<ITiebaAccountPageWorkflow, TiebaAccountPageWorkflow>();
        return services;
    }
}
