using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.NavApi;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain.Exceptions;
using Ray.BiliBiliTool.Domain.Tasks;
using Ray.BiliBiliTool.DomainService.Interfaces;

namespace Ray.BiliBiliTool.DomainService;

/// <summary>
/// 会员权益
/// </summary>
public class VipPrivilegeDomainService(
    ILogger<VipPrivilegeDomainService> logger,
    IApiApi apiApi,
    IOptionsMonitor<VipPrivilegeOptions> receiveVipPrivilegeOptions
) : IVipPrivilegeDomainService
{
    private readonly VipPrivilegeOptions _vipPrivilegeOptions =
        receiveVipPrivilegeOptions.CurrentValue;

    /// <summary>
    /// 每月领取大会员福利（B币券、大会员权益）
    /// </summary>
    /// <param name="userInfo"></param>
    /// <param name="ck"></param>
    public async Task<bool> ReceiveVipPrivilege(UserInfo userInfo, BiliCookie ck)
    {
        if (!_vipPrivilegeOptions.IsEnable)
        {
            logger.LogInformation("已配置为关闭，跳过");
            TaskStepAccumulator.Record("领取大会员福利", TaskStepStatus.Skipped, "配置未开启");
            return false;
        }

        //大会员类型
        VipType vipType = userInfo.GetVipType();
        if (vipType != VipType.Annual)
        {
            logger.LogInformation("普通会员和月度大会员每月不赠送B币券，不需要领取权益喽");
            TaskStepAccumulator.Record("领取大会员福利", TaskStepStatus.Skipped, "当前账号不是年度大会员");
            return false;
        }

        /*
        int targetDay = _dailyTaskOptions.DayOfReceiveVipPrivilege == -1
            ? 1
            : _dailyTaskOptions.DayOfReceiveVipPrivilege;

        _logger.LogInformation("【目标领取日期】{targetDay}号", targetDay);
        _logger.LogInformation("【今天】{day}号", DateTime.Today.Day);

        if (DateTime.Today.Day != targetDay
            && DateTime.Today.Day != DateTime.Today.LastDayOfMonth().Day)
        {
            _logger.LogInformation("跳过");
            return false;
        }
        */

        var claimed = false;
        var failed = false;
        foreach (var type in new[] { VipPrivilegeType.BCoinCoupon, VipPrivilegeType.MembershipBenefits })
        {
            try
            {
                claimed |= await ReceiveVipPrivilege(type, ck);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                failed = true;
                TaskStepAccumulator.Record(GetPrivilegeName(type), TaskStepStatus.Failed,
                    TaskStepAccumulator.DescribeException(exception));
                logger.LogError("{privilege}领取未完成（{error}）", GetPrivilegeName(type), exception.GetType().Name);
            }
        }
        if (failed)
            throw new BiliBusinessException("部分大会员福利未能领取，已保留失败结果；已领取部分请以 B 站记录为准");
        return claimed;
    }

    #region private

    /// <summary>
    /// 领取大会员每月赠送福利
    /// </summary>
    /// <param name="type">1.大会员B币券；2.大会员福利</param>
    /// <param name="ck"></param>
    private async Task<bool> ReceiveVipPrivilege(VipPrivilegeType type, BiliCookie ck)
    {
        var response = await apiApi.ReceiveVipPrivilegeAsync((int)type, ck.BiliJct, ck.ToString());

        var name = GetPrivilegeName(type);
        logger.LogInformation("【领取】{name}", name);

        if (response?.Code == 0)
        {
            logger.LogInformation("【结果】成功");
            TaskStepAccumulator.Record(name, TaskStepStatus.Succeeded, "领取接口已确认");
            return true;
        }
        if (response?.Code == 69801)
        {
            logger.LogInformation("【结果】本月已领取，跳过");
            TaskStepAccumulator.Record(name, TaskStepStatus.Skipped, "本月已领取");
            return false;
        }
        throw new BiliBusinessException($"{name}领取未成功（业务码 {response?.Code}）");
    }

    /// <summary>
    /// 获取权益名称
    /// </summary>
    /// <param name="type"></param>
    /// <returns></returns>
    private string GetPrivilegeName(VipPrivilegeType type)
    {
        switch (type)
        {
            case VipPrivilegeType.BCoinCoupon:
                return "年度大会员每月赠送的B币券";

            case VipPrivilegeType.MembershipBenefits:
                return "大会员福利/权益";
        }

        return "";
    }

    #endregion private
}
