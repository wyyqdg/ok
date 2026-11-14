using Ray.BiliBiliTool.DomainService.Dtos;

namespace Ray.BiliBiliTool.DomainService.Interfaces;

/// <summary>面板源码上游更新检查。</summary>
public interface IPanelUpstreamDomainService : IDomainService
{
    /// <summary>比对本地构建提交与上游分支最新提交/最新 Release。</summary>
    Task<PanelUpstreamState> CheckAsync(CancellationToken cancellationToken = default);
}
