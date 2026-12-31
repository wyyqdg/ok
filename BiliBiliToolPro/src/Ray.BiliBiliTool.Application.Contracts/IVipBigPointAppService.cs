using System.ComponentModel;

namespace Ray.BiliBiliTool.Application.Contracts;

/// <summary>
/// 每日自动任务
/// </summary>
[Description("VipBigPoint")]
public interface IVipBigPointAppService : IAppService
{
    Task RetryPartAsync(long userId, VipPointPart part, CancellationToken cancellationToken);
}

public enum VipPointPart
{
    Regular,
    Episode,
}
