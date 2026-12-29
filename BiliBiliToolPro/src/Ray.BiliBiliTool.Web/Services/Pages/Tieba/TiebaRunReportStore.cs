using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Ray.BiliBiliTool.Application.Contracts.Tieba;
using Ray.BiliBiliTool.Config.SQLite;

namespace Ray.BiliBiliTool.Web.Services.Pages.Tieba;

public sealed class TiebaRunReportStore(IConfiguration configuration, ILogger<TiebaRunReportStore> logger)
    : ITiebaRunReportStore
{
    public const string ReportKey = "TiebaLastRunReport";

    public TiebaRunReport? Load()
    {
        var json = configuration[ReportKey];
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            var report = JsonSerializer.Deserialize<TiebaRunReport>(json);
            if (report?.Summary?.Accounts is null || report.FinishedAt < report.StartedAt
                || report.Summary.Accounts.Any(account => account is null || account.Details is null
                    || account.Details.Any(detail => detail is null)
                    || account.Total < 0 || account.Success < 0 || account.AlreadySigned < 0
                    || account.Failed < 0 || account.Blocked < 0
                    || (long)account.Success + account.AlreadySigned + account.Failed + account.Blocked > account.Total))
                throw new JsonException();
            _ = report.GetTotals();
            _ = report.CrossesDayBoundary();
            return report;
        }
        catch
        {
            logger.LogWarning("读取贴吧签到结果失败，将显示为尚无可用记录");
            return null;
        }
    }

    public bool Save(TiebaRunReport report)
    {
        try
        {
            var provider = (configuration as IConfigurationRoot)?.Providers
                .OfType<SqliteConfigurationProvider>().FirstOrDefault();
            if (provider is null)
                throw new InvalidOperationException();
            provider.Set(ReportKey, JsonSerializer.Serialize(report));
            return true;
        }
        catch
        {
            logger.LogWarning("保存贴吧签到结果失败，请检查配置数据库是否可写");
            return false;
        }
    }
}
