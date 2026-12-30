using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Charge;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.NavApi;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain.Exceptions;
using Ray.BiliBiliTool.Domain.Tasks;
using Ray.BiliBiliTool.DomainService.Interfaces;

namespace Ray.BiliBiliTool.DomainService;

public class ChargeDomainService(
    ILogger<ChargeDomainService> logger,
    IOptionsMonitor<DailyTaskOptions> dailyTaskOptions,
    IOptionsMonitor<ChargeTaskOptions> chargeTaskOptions,
    IApiApi apiApi,
    TimeProvider? clock = null
) : IChargeDomainService
{
    private readonly ChargeTaskOptions _chargeTaskOptions = chargeTaskOptions.CurrentValue;

    public Task Charge(UserInfo userInfo, BiliCookie cookie) =>
        Charge(userInfo, cookie, CancellationToken.None);

    public async Task Charge(UserInfo userInfo, BiliCookie cookie, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_chargeTaskOptions.OnlyAtMonthEnd)
        {
            var zone = _chargeTaskOptions.GetScheduleTimeZone()
                ?? throw new BiliBusinessException("充电时区无效，未执行充电");
            var today = TimeZoneInfo.ConvertTime((clock ?? TimeProvider.System).GetUtcNow(), zone);
            if (today.Day != DateTime.DaysInMonth(today.Year, today.Month))
            {
                logger.LogInformation("{zone} 当前并非月末，跳过充电", zone.Id);
                TaskStepAccumulator.Record("B币券充电", TaskStepStatus.Skipped, "指定时区当前不是本月最后一天");
                return;
            }
        }
        if (userInfo.GetVipType() != VipType.Annual)
        {
            logger.LogInformation("不是年度大会员，跳过");
            TaskStepAccumulator.Record("B币券充电", TaskStepStatus.Skipped, "不是年度大会员");
            return;
        }

        if (userInfo.Wallet?.Coupon_balance is not decimal balance || balance < 0)
            throw new BiliBusinessException("未取得 B 币券余额，未执行充电");
        logger.LogInformation("【B币券】{balance}", balance);
        if (balance < 2)
        {
            logger.LogInformation("余额小于2，跳过充电");
            TaskStepAccumulator.Record("B币券充电", TaskStepStatus.Skipped, "B 币券不足 2");
            return;
        }

        if (!long.TryParse(_chargeTaskOptions.AutoChargeUpId?.Trim(), NumberStyles.None,
                CultureInfo.InvariantCulture, out var target) || target <= 0)
            throw new BiliBusinessException("请明确填写接收充电的 UP 主 UID；留空、-1 或无效 UID 不会执行充电");
        if (target == userInfo.Mid || target.ToString(CultureInfo.InvariantCulture) == cookie.UserId)
            throw new BiliBusinessException("充电目标 UID 不能是当前 B 站账号");

        var response = await apiApi.ChargeV2Async(new ChargeRequest(balance, target, cookie.BiliJct),
            cookie.ToString(), cancellationToken);
        if (response?.Code != 0 || response.Data?.Status != 4)
            throw new BiliBusinessException($"B 币券充电未确认成功（业务码 {response?.Code}，状态 {response?.Data?.Status}），请先核对 B 站订单记录");

        logger.LogInformation("【充电结果】成功，使用 {balance} B 币券；具体到账与经验以 B 站记录为准", balance);
        if (string.IsNullOrWhiteSpace(response.Data.Order_no))
        {
            logger.LogWarning("充电已成功，但响应缺少订单号，未发送留言");
            return;
        }

        try
        {
            await ChargeComments(response.Data.Order_no, cookie, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning("充电已成功，留言未完成（{error}），不会因此重复充电", exception.GetType().Name);
        }
    }

    public Task ChargeComments(string orderNumber, BiliCookie cookie) =>
        ChargeComments(orderNumber, cookie, CancellationToken.None);

    public async Task ChargeComments(string orderNumber, BiliCookie cookie, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var response = await apiApi.ChargeCommentAsync(
            new ChargeCommentRequest(orderNumber, _chargeTaskOptions.GetChargeComment(), cookie.BiliJct),
            cookie.ToString(), cancellationToken);
        if (response?.Code != 0)
            throw new BiliBusinessException($"充电留言未成功（业务码 {response?.Code}）");
        logger.LogInformation("充电留言已发送");
    }
}
