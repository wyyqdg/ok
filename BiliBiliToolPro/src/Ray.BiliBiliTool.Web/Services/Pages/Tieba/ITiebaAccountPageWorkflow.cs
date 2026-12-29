using Ray.BiliBiliTool.Application.Contracts.Tieba;

namespace Ray.BiliBiliTool.Web.Services.Pages.Tieba;

/// <summary>贴吧签到页面工作流：账号维护、立即签到、上游脚本跟踪。</summary>
public interface ITiebaAccountPageWorkflow
{
    Task<List<TiebaAccountDto>> GetAllAccountsAsync();

    Task AddAsync(string cookieStr);

    Task AddOrUpdateQrLoginAsync(string cookieStr);

    Task UpdateAsync(int index, string cookieStr);

    Task DeleteAsync(int index);

    Task ReorderAsync(int fromIndex, int toIndex);

    Task<TiebaAccountProbeResult> ProbeAsync(string cookieStr);

    Task<bool> RunNowAsync(CancellationToken cancellationToken = default);

    Task<TiebaUpstreamState> GetUpstreamStateAsync();

    Task<TiebaUpstreamState> CheckUpstreamAsync(CancellationToken cancellationToken = default);

    Task<TiebaUpstreamState> SyncUpstreamAsync(CancellationToken cancellationToken = default);
}
