namespace Ray.BiliBiliTool.Application.Contracts;

public interface IAccountBatchAppService : IAppService
{
    Task<AccountBatchResult> RunBatchAsync(CancellationToken cancellationToken = default);
}

public sealed record AccountBatchResult(int Total, int Failed)
{
    public string Summary => Total == 0 ? "未配置账号，本次未执行" : $"共 {Total} 个账号，执行无错误 {Total - Failed}，失败 {Failed}";
}
