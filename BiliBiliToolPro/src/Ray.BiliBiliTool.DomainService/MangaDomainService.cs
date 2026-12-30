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
using Refit;

namespace Ray.BiliBiliTool.DomainService;

/// <summary>
/// 漫画
/// </summary>
public class MangaDomainService(
    ILogger<MangaDomainService> logger,
    IMangaApi mangaApi,
    IOptionsMonitor<MangaTaskOptions> mangaTaskOptions,
    IOptionsMonitor<DailyTaskOptions> dailyTaskOptions,
    IOptionsMonitor<VipPrivilegeOptions> vipPrivilegeOptions
) : IMangaDomainService
{
    private readonly MangaTaskOptions _mangaTaskOptions = mangaTaskOptions.CurrentValue;
    private readonly DailyTaskOptions _dailyTaskOptions = dailyTaskOptions.CurrentValue;
    private readonly VipPrivilegeOptions _vipPrivilegeOptions = vipPrivilegeOptions.CurrentValue;

    /// <summary>
    /// 漫画签到
    /// </summary>
    public async Task MangaSign(BiliCookie ck)
    {
        BiliApiResponse response;
        try
        {
            response = await mangaApi.ClockIn(_dailyTaskOptions.DevicePlatform, ck.ToString());
        }
        catch (ApiException exception) when (exception.StatusCode == System.Net.HttpStatusCode.BadRequest
            && IsAlreadySignedResponse(exception.Content))
        {
            TaskStepAccumulator.Record("漫画签到", TaskStepStatus.Skipped, "接口明确返回今日已签到");
            logger.LogInformation("【漫画签到】今日已签到，跳过重复签到");
            return;
        }

        if (response?.Code == 0)
        {
            logger.LogInformation("【签到结果】成功");
        }
        else if (IsAlreadySigned(response?.Message))
        {
            TaskStepAccumulator.Record("漫画签到", TaskStepStatus.Skipped, "接口明确返回今日已签到");
        }
        else
        {
            throw new BiliBusinessException($"漫画签到未获成功确认（业务码 {response?.Code}）");
        }
    }

    /// <summary>
    /// 漫画阅读
    /// </summary>
    public async Task MangaRead(BiliCookie ck)
    {
        if (_mangaTaskOptions.CustomComicId <= 0)
        {
            TaskStepAccumulator.Record("漫画阅读", TaskStepStatus.Skipped, "未配置漫画阅读目标");
            return;
        }
        BiliApiResponse response = await mangaApi.ReadManga(
            _dailyTaskOptions.DevicePlatform,
            _mangaTaskOptions.CustomComicId,
            _mangaTaskOptions.CustomEpId,
            ck.ToString()
        );

        if (response?.Code == 0)
        {
            logger.LogInformation("【漫画阅读】成功");
        }
        else
        {
            throw new BiliBusinessException($"漫画阅读未获成功确认（业务码 {response?.Code}）");
        }
    }

    /// <summary>
    /// 获取大会员漫画权益
    /// </summary>
    /// <param name="reason_id">权益号，由https://api.bilibili.com/x/vip/privilege/my得到权益号数组，取值范围为数组中的整数
    /// 这里为方便直接取1，为领取漫读劵，暂时不取其他的值</param>
    public async Task ReceiveMangaVipReward(int reason_id, UserInfo userInfo, BiliCookie ck)
    {
        if (userInfo.GetVipType() == 0)
        {
            logger.LogInformation("不是会员，跳过");
            TaskStepAccumulator.Record("领取漫画权益", TaskStepStatus.Skipped, "当前账号不是大会员");
            return;
        }

        int day = DateTime.Today.Day;
        logger.LogInformation("【今天】{day}号", day);

        var response = await mangaApi.ReceiveMangaVipReward(reason_id, ck.ToString());
        if (response?.Code == 0 && response.Data is not null)
        {
            logger.LogInformation("【领取结果】成功");
            logger.LogInformation($"【获取】{response.Data.Amount}张漫读劵");
        }
        else
        {
            throw new BiliBusinessException($"漫画权益领取未获有效成功响应（业务码 {response?.Code}）");
        }
    }

    private static bool IsAlreadySigned(string? message) => message?.Trim() is
        "今日已签到" or "今日已签到过" or "今日已签到过，无法重复签到" or "clockin is duplicate";

    private static bool IsAlreadySignedResponse(string? content)
    {
        if (string.IsNullOrWhiteSpace(content) || content.Length > 4096) return false;
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(content);
            if (document.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) return false;
            foreach (var key in new[] { "msg", "message" })
                if (document.RootElement.TryGetProperty(key, out var message)
                    && message.ValueKind == System.Text.Json.JsonValueKind.String && IsAlreadySigned(message.GetString()))
                    return true;
        }
        catch (System.Text.Json.JsonException) { }
        return false;
    }
}
