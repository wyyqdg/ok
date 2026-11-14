using Ray.BiliBiliTool.DomainService.Dtos.Tieba;

namespace Ray.BiliBiliTool.DomainService.Interfaces;

/// <summary>贴吧签到领域服务</summary>
public interface ITiebaDomainService : IDomainService
{
    /// <summary>校验贴吧 Cookie 是否可用</summary>
    Task<TiebaAccountProbe> ProbeAsync(string cookie, CancellationToken cancellationToken);

    /// <summary>为单个贴吧账号执行签到</summary>
    Task<TiebaAccountCheckInResult> CheckInAsync(
        int accountIndex,
        string accountName,
        string cookie,
        TiebaCheckInOptions options,
        CancellationToken cancellationToken
    );
}
