using System.ComponentModel;
using Ray.BiliBiliTool.Application.Contracts.Tieba;

namespace Ray.BiliBiliTool.Application.Contracts;

/// <summary>
/// 贴吧签到任务
/// </summary>
[Description("Tieba")]
public interface ITiebaTaskAppService : IAppService
{
    /// <summary>立即执行一次贴吧签到，返回汇总结果</summary>
    Task<TiebaRunSummary> RunAsync(CancellationToken cancellationToken = default);
}
