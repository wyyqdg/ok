using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Charge;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.NavApi;

namespace Ray.BiliBiliTool.DomainService.Interfaces;

/// <summary>
/// 充电
/// </summary>
public interface IChargeDomainService : IDomainService
{
    /// <summary>
    /// 充电
    /// </summary>
    /// <param name="userInfo"></param>
    Task Charge(UserInfo userInfo, BiliCookie ck);

    Task Charge(UserInfo userInfo, BiliCookie cookie, CancellationToken cancellationToken) => Charge(userInfo, cookie);

    /// <summary>
    /// 充电后留言
    /// </summary>
    /// <param name="token"></param>
    Task ChargeComments(string token, BiliCookie ck);
}
