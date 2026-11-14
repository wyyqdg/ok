using Ray.BiliBiliTool.DomainService.Dtos.Tieba;

namespace Ray.BiliBiliTool.DomainService.Interfaces;

/// <summary>贴吧脚本上游版本查询服务</summary>
public interface ITiebaUpstreamDomainService : IDomainService
{
    /// <summary>拉取上游脚本与最新提交信息</summary>
    Task<TiebaUpstreamSnapshot> FetchAsync(
        string repo,
        string branch,
        string file,
        CancellationToken cancellationToken
    );
}
