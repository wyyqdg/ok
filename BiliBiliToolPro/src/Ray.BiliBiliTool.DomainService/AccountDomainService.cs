using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Daily;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Relation;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.UpInfo;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.NavApi;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain.Exceptions;
using Ray.BiliBiliTool.Domain.Tasks;
using Ray.BiliBiliTool.DomainService.Interfaces;
using UpInfoDto = Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.UpInfo.UpInfo;

namespace Ray.BiliBiliTool.DomainService;

/// <summary>
/// 账户
/// </summary>
public class AccountDomainService(
    ILogger<AccountDomainService> logger,
    IApiApi apiApi,
    INavApi navApi,
    IOptionsMonitor<UnfollowBatchedTaskOptions> unfollowBatchedTaskOptions,
    IOptionsMonitor<DailyTaskOptions> dailyTaskOptions
) : IAccountDomainService
{
    private readonly UnfollowBatchedTaskOptions _unfollowBatchedTaskOptions =
        unfollowBatchedTaskOptions.CurrentValue;
    private readonly DailyTaskOptions _dailyTaskOptions = dailyTaskOptions.CurrentValue;

    /// <summary>
    /// 登录
    /// </summary>
    /// <returns></returns>
    public async Task<UserInfo> LoginByCookie(BiliCookie cookie)
    {
        BiliApiResponse<UserInfo> apiResponse = await navApi.GetNavAsync(cookie.ToString());

        if (apiResponse?.Code != 0 || apiResponse.Data is not { IsLogin: true, Mid: > 0 }
            || apiResponse.Data.Mid.ToString() != cookie.UserId)
        {
            throw new BiliBusinessException("登录失败，请检查Cookie");
        }

        UserInfo useInfo = apiResponse.Data;

        logger.LogInformation("【账号】{name} | UID {uid} | {type} / {status}",
            useInfo.GetFuzzyUname(), useInfo.Mid, useInfo.VipType.Description(), useInfo.VipStatus.Description());
        var level = useInfo.Level_info;
        var progress = level switch
        {
            null => "等级未知",
            { Current_level: >= 6 } => $"Lv{level.Current_level} | 经验 {level.Current_exp}",
            _ when level.GetNext_expLong() <= 0 => $"Lv{level.Current_level} | 经验 {level.Current_exp}",
            _ => $"Lv{level.Current_level} | {level.Current_exp}/{level.GetNext_expLong()}"
                + $" | Lv{level.Current_level + 1} 预估 {CalculateUpgradeTime(useInfo)} 天",
        };
        logger.LogInformation("【进度】{progress} | 硬币 {money}", progress, useInfo.Money?.ToString() ?? "未知");

        return useInfo;
    }

    /// <summary>
    /// 获取每日任务完成情况
    /// </summary>
    /// <returns></returns>
    public async Task<DailyTaskInfo> GetDailyTaskStatus(BiliCookie ck)
    {
        var response = await apiApi.GetDailyTaskRewardInfoAsync(ck.ToString());
        if (response?.Code != 0 || response.Data is null)
        {
            logger.LogWarning("查询每日任务状态失败（业务码 {code}），重试一次", response?.Code);
            response = await apiApi.GetDailyTaskRewardInfoAsync(ck.ToString());
        }
        if (response?.Code != 0 || response.Data is null)
            throw new BiliBusinessException($"每日任务状态无法确认（业务码 {response?.Code}）");
        return response.Data;
    }

    /// <summary>
    /// 取关
    /// </summary>
    /// <param name="groupName"></param>
    /// <param name="count"></param>
    public Task UnfollowBatched(BiliCookie ck) => UnfollowBatched(ck, CancellationToken.None);

    public async Task UnfollowBatched(BiliCookie ck, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var options = _unfollowBatchedTaskOptions;
        if (options.Count == 0)
        {
            TaskStepAccumulator.Record("批量取关", TaskStepStatus.Skipped, "目标数为零");
            return;
        }
        if (options.Count < -1 || string.IsNullOrWhiteSpace(options.GroupName))
            throw new BiliBusinessException("取关分组或数量无效，未执行取关");
        var tag = await GetTag(options.GroupName, ck);
        if (tag is null || tag.Count == 0)
        {
            TaskStepAccumulator.Record("批量取关", TaskStepStatus.Skipped, tag is null ? "分组不存在" : "分组为空");
            return;
        }
        if (tag.Tagid <= 0 || tag.Count < 0)
            throw new BiliBusinessException("分组编号或人数无效，未执行取关");

        var count = options.Count == -1 ? tag.Count : Math.Min(options.Count, tag.Count);
        var request = new GetSpecialFollowingsRequest(long.Parse(ck.UserId), tag.Tagid);
        var lastPage = (tag.Count - 1) / request.Ps + 1;
        var targets = new List<UpInfoDto>();
        var seen = new HashSet<long>();
        for (var page = lastPage; page > 0 && targets.Count < count; page--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            request.Pn = page;
            var response = await apiApi.GetFollowingsByTag(request, ck.ToString());
            var expected = Math.Min(request.Ps, tag.Count - (page - 1) * request.Ps);
            if (response?.Code != 0 || response.Data is not { } items || items.Count != expected
                || items.Any(item => item is null || item.Mid <= 0 || !seen.Add(item.Mid)))
                throw new BiliBusinessException($"取关分组第 {page} 页不完整或重复（业务码 {response?.Code}），未执行取关");
            targets.AddRange(items.AsEnumerable().Reverse().Take(count - targets.Count));
        }

        var retained = new HashSet<long>();
        foreach (var entry in options.RetainUidList)
        {
            if (!long.TryParse(entry, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var uid) || uid <= 0)
                throw new BiliBusinessException("保留名单中存在无效 UID，未执行取关");
            retained.Add(uid);
        }
        var referer = string.Format(RelationApiConstant.ModifyReferer, ck.UserId, tag.Tagid);
        int succeeded = 0, skipped = 0, failed = 0;
        foreach (var target in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (retained.Contains(target.Mid) || target.Mid.ToString() == ck.UserId)
            {
                skipped++;
                continue;
            }
            var response = await apiApi.ModifyRelation(
                new ModifyRelationRequest(target.Mid, ck.BiliJct), ck.ToString(), referer);
            if (response?.Code == 0)
                succeeded++;
            else
            {
                logger.LogWarning("取关未确认（业务码 {code}）", response?.Code);
                failed++;
            }
        }
        var summary = $"成功 {succeeded}，保留 {skipped}，失败 {failed}";
        logger.LogInformation("【批量取关】{summary}", summary);
        if (failed > 0)
            throw new BiliBusinessException($"取关未全部完成：{summary}");
        TaskStepAccumulator.Record("批量取关", succeeded > 0 ? TaskStepStatus.Succeeded : TaskStepStatus.Skipped, summary);
    }

    private async Task<TagDto?> GetTag(string groupName, BiliCookie ck)
    {
        string getTagsReferer = string.Format(RelationApiConstant.GetTagsReferer, ck.UserId);
        var response = await apiApi.GetTags(ck.ToString(), getTagsReferer);
        if (response?.Code != 0 || response.Data is null)
            throw new BiliBusinessException($"获取取关分组失败（业务码 {response?.Code}），未执行取关");
        var matches = response.Data.Where(tag => tag.Name == groupName).Take(2).ToArray();
        if (matches.Length > 1)
            throw new BiliBusinessException("存在同名分组，未执行取关");
        return matches.SingleOrDefault();
    }

    /// <summary>
    /// 计算升级时间
    /// </summary>
    /// <param name="useInfo"></param>
    /// <returns>升级时间</returns>
    public int CalculateUpgradeTime(UserInfo useInfo)
    {
        var level = useInfo.Level_info;
        if (level is null || level.Current_level >= 6)
            return 0;

        decimal needExp = (decimal)level.GetNext_expLong() - level.Current_exp;
        if (needExp <= 0)
            return 0;

        int dailyExp =
            5 + (_dailyTaskOptions.IsWatchVideo ? 5 : 0) + (_dailyTaskOptions.IsShareVideo ? 5 : 0);
        int coinLimit = _dailyTaskOptions.ShouldSkipCoinDonation(level.Current_level)
            ? 0 : Math.Clamp(_dailyTaskOptions.NumberOfCoins, 0, 5);
        decimal availableCoins =
            decimal.Floor(useInfo.Money ?? 0)
            - Math.Max(0, _dailyTaskOptions.NumberOfProtectedCoins);

        // Forecast one login coin per day, spending only above the protected balance.
        decimal ExpAfter(int days) =>
            (decimal)days * dailyExp
            + 10 * Math.Min((decimal)days * coinLimit, Math.Max(0, availableCoins + days));

        int low = 1;
        int high = int.MaxValue;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (ExpAfter(middle) >= needExp)
                high = middle;
            else
                low = middle + 1;
        }
        return low;
    }
}
