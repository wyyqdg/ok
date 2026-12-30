using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Relation;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.UpInfo;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.LiveApi;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.LiveTraceApi;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain.Exceptions;
using Ray.BiliBiliTool.Domain.Tasks;
using Ray.BiliBiliTool.DomainService.Dtos;
using Ray.BiliBiliTool.DomainService.Interfaces;
using Ray.BiliBiliTool.Infrastructure;
using Ray.BiliBiliTool.Infrastructure.Extensions;
using UpInfoDto = Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.UpInfo.UpInfo;

namespace Ray.BiliBiliTool.DomainService;

/// <summary>
/// 直播
/// </summary>
public class LiveDomainService(
    ILogger<LiveDomainService> logger,
    ILiveApi liveApi,
    IApiApi apiApi,
    ILiveTraceApi liveTraceApi,
    IOptionsMonitor<DailyTaskOptions> dailyTaskOptions,
    IOptionsMonitor<LiveLotteryTaskOptions> liveLotteryTaskOptions,
    IOptionsMonitor<LiveFansMedalTaskOptions> liveFansMedalTaskOptions,
    IOptionsMonitor<SecurityOptions> securityOptions,
    IOptionsMonitor<Silver2CoinTaskOptions> silver2CoinTaskOptions
) : ILiveDomainService
{
    private readonly LiveLotteryTaskOptions _liveLotteryTaskOptions =
        liveLotteryTaskOptions.CurrentValue;
    private readonly DailyTaskOptions _dailyTaskOptions = dailyTaskOptions.CurrentValue;
    private readonly SecurityOptions _securityOptions = securityOptions.CurrentValue;
    private readonly Silver2CoinTaskOptions _silver2CoinTaskOptions =
        silver2CoinTaskOptions.CurrentValue;

    /// <summary>
    /// 本次通过天选关注的主播
    /// </summary>
    private List<ListItemDto> _tianXuanFollowed = new();

    /// <summary>
    /// 开始抽奖前最后一个关注的up
    /// </summary>
    private long _lastFollowUpId;
    private int _joinedLotteryCount;

    /// <summary>
    /// 直播签到
    /// </summary>
    public async Task LiveSign(BiliCookie ck)
    {
        var response = await liveApi.Sign(ck.ToString());

        if (response?.Code == 0 && response.Data is not null)
        {
            logger.LogInformation("【签到结果】成功");
            logger.LogInformation(
                "【本次获取】{text},{special}",
                response.Data.Text,
                response.Data.SpecialText
            );
        }
        else
        {
            throw new BiliBusinessException($"直播签到未获有效成功响应（业务码 {response?.Code}）");
        }
    }

    /// <summary>
    /// 直播中心银瓜子兑换B币
    /// </summary>
    /// <returns>兑换银瓜子后硬币余额</returns>
    public async Task<bool> ExchangeSilver2Coin(BiliCookie ck)
    {
        var result = false;

        if (!_silver2CoinTaskOptions.IsEnable)
        {
            logger.LogInformation("已配置为关闭，跳过");
            TaskStepAccumulator.Record("银瓜子兑换硬币", TaskStepStatus.Skipped, "配置未开启");
            return false;
        }

        logger.LogInformation("【今天】{day}号", DateTime.Today.Day);

        BiliApiResponse<LiveWalletStatusResponse> queryStatus = await liveApi.GetLiveWalletStatus(
            ck.ToString()
        );
        if (queryStatus?.Code != 0 || queryStatus.Data is null)
        {
            throw new BiliBusinessException($"获取直播钱包信息失败（业务码 {queryStatus?.Code}）");
        }

        logger.LogInformation("【银瓜子余额】 {silver}", queryStatus.Data.Silver);
        logger.LogInformation("【硬币余额】 {coin}", queryStatus.Data.Coin);
        logger.LogInformation("【今日剩余兑换次数】 {left}", queryStatus.Data.Silver_2_coin_left);

        if (queryStatus.Data.Silver_2_coin_left <= 0)
        {
            TaskStepAccumulator.Record("银瓜子兑换硬币", TaskStepStatus.Skipped, "今日没有剩余兑换次数");
            return false;
        }

        logger.LogInformation("开始尝试兑换...");
        Silver2CoinRequest request = new(ck.BiliJct);
        var response = await liveApi.Silver2Coin(request, ck.ToString());
        if (response?.Code == 0 && response.Data is not null)
        {
            result = true;
            logger.LogInformation("【兑换结果】成功兑换 {coin} 枚硬币", response.Data?.Coin);
            logger.LogInformation("【银瓜子余额】 {silver}", response.Data?.Silver);
        }
        else
        {
            throw new BiliBusinessException($"银瓜子兑换未获有效成功响应（业务码 {response?.Code}）");
        }

        return result;
    }

    #region 天选时刻抽奖

    /// <summary>
    /// 天选抽奖
    /// </summary>
    public async Task TianXuan(BiliCookie ck)
    {
        _tianXuanFollowed = new List<ListItemDto>();
        _joinedLotteryCount = 0;
        int failures = 0;

        if (_liveLotteryTaskOptions.AutoGroupFollowings)
        {
            //获取此时最后一个关注的up，此后再新增的关注，与参与成功的抽奖，取交集，就是本地新增的天选关注
            _lastFollowUpId = await GetLastFollowUpId(ck);
        }

        //获取直播的分区
        BiliApiResponse<GetArteaListResponse> areaResponse = await liveApi.GetAreaList(
            ck.ToString()
        );
        if (areaResponse?.Code != 0 || areaResponse.Data?.Data is null)
        {
            throw new BiliBusinessException($"获取直播分区失败（业务码 {areaResponse?.Code}）");
        }

        List<AreaDto> areaList = areaResponse.Data.Data;

        //遍历分区
        foreach (var area in areaList)
        {
            logger.LogInformation("【扫描分区】{area}..." + Environment.NewLine, area.Name);

            //每个分区下搜索若干页（v3 接口，逐房间校验天选挂件）
            for (int i = 1; i < 4; i++)
            {
                var request = new GetRoomListV3Request
                {
                    platform = "web",
                    parent_area_id = area.Id,
                    area_id = 0,
                    sort_type = "online",
                    page = i,
                    page_size = 99,
                };
                BiliApiResponse<GetListResponse> listResponse = await liveApi.GetRoomListV3(
                    request,
                    ck.ToString()
                );
                if (listResponse?.Code != 0 || listResponse.Data?.List is null)
                {
                    failures++;
                    logger.LogWarning(
                        "获取分区直播间列表失败：{message}({code})",
                        listResponse?.Message,
                        listResponse?.Code
                    );
                    break;
                }

                var reData = listResponse.Data;

                foreach (var item in reData.List)
                {
                    if (!IsTianXuanPendant(item.Pendant_info))
                        continue;
                    try
                    {
                        await TryJoinTianXuan(item, ck);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception exception)
                    {
                        failures++;
                        logger.LogWarning("直播间抽奖未完成：{reason}", TaskStepAccumulator.DescribeException(exception));
                    }
                }

                if (reData.List.Count < 99)
                    break;
            }
        }

        if (failures > 0)
            throw new BiliBusinessException($"直播抽奖有 {failures} 项请求未获确认，已确认参与 {_joinedLotteryCount} 场；未自动重试参与请求");
        if (_joinedLotteryCount == 0)
        {
            logger.LogInformation("未搜索到直播间");
            TaskStepAccumulator.Record("抽奖", TaskStepStatus.Skipped, "没有符合条件的免费抽奖");
            return;
        }
        TaskStepAccumulator.Record("抽奖", TaskStepStatus.Succeeded, $"已确认参与 {_joinedLotteryCount} 场，不代表中奖");
    }

    /// <summary>
    /// 天选时刻挂件 id：504 为旧版，1432 为「天选之旅」新版
    /// </summary>
    private static readonly long[] TianXuanPendantIds = [504, 1432];

    internal static bool IsTianXuanPendant(JsonElement? pendantInfo)
    {
        if (pendantInfo is not { ValueKind: JsonValueKind.Object } information)
            return false;
        foreach (var property in information.EnumerateObject())
        {
            var pendant = property.Value;
            if (pendant.ValueKind != JsonValueKind.Object)
                continue;
            if (pendant.TryGetProperty("pendent_id", out var identifier))
            {
                long pendantId = 0;
                if (identifier.ValueKind == JsonValueKind.Number)
                    identifier.TryGetInt64(out pendantId);
                else if (identifier.ValueKind == JsonValueKind.String)
                    long.TryParse(identifier.GetString(), out pendantId);
                if (TianXuanPendantIds.Contains(pendantId))
                    return true;
            }
            foreach (var field in new[] { "name", "content" })
                if (pendant.TryGetProperty(field, out var label) && label.ValueKind == JsonValueKind.String
                    && label.GetString()?.Contains("天选", StringComparison.Ordinal) == true)
                    return true;
        }
        return false;
    }

    public async Task TryJoinTianXuan(ListItemDto target, BiliCookie ck)
    {
        logger.LogDebug("【房间】{name}", target.Title);
        try
        {
            //黑名单
            if (_liveLotteryTaskOptions.DenyUidList.Contains(target.Uid.ToString()))
            {
                logger.LogDebug("黑名单，跳过");
                return;
            }

            var checkResponse = await liveApi.CheckTianXuan(target.Roomid, ck.ToString());
            CheckTianXuanDto? check = checkResponse?.Data;

            if (checkResponse?.Code != 0 || check == null)
            {
                throw new BiliBusinessException($"获取天选信息失败（业务码 {checkResponse?.Code}），未参与抽奖");
            }

            if (check.Status != TianXuanStatus.Enable)
            {
                logger.LogDebug("已开奖，跳过" + Environment.NewLine);
                return;
            }

            //根据配置过滤
            if (
                !check.AwardNameIsSatisfied(
                    _liveLotteryTaskOptions.IncludeAwardNameList,
                    _liveLotteryTaskOptions.ExcludeAwardNameList
                )
            )
            {
                logger.LogDebug("不满足配置的筛选条件，跳过" + Environment.NewLine);
                return;
            }

            //是否需要赠礼
            if (check.Gift_price > 0)
            {
                logger.LogDebug("【赠礼】{gift}", check.GiftDesc);
                logger.LogDebug("需赠送礼物，跳过" + Environment.NewLine);
                return;
            }

            //条件
            if (check.Require_type != RequireType.None && check.Require_type != RequireType.Follow)
            {
                logger.LogDebug("【条件】{text}", check.Require_text);
                logger.LogDebug("要求粉丝勋章，跳过");
                return;
            }

            logger.LogInformation("【房间】{name}", target.ShortTitle);
            logger.LogInformation("【主播】{name}({id})", target.Uname, target.Uid);
            logger.LogInformation(
                "【奖品】{name}【条件】{text}",
                check.Award_name,
                check.Require_text
            );

            var request = new JoinTianXuanRequest
            {
                Id = check.Id,
                Gift_id = check.Gift_id,
                Gift_num = check.Gift_num,
                Csrf = ck.BiliJct,
            };
            var re = await liveApi.Join(request, ck.ToString());
            if (re?.Code == 0)
            {
                _joinedLotteryCount++;
                logger.LogInformation("【抽奖】成功 √" + Environment.NewLine);
                if (check.Require_type == RequireType.Follow)
                    _tianXuanFollowed.AddIfNotExist(target, x => x.Uid == target.Uid);
                return;
            }

            throw new BiliBusinessException($"抽奖参与未获成功确认（业务码 {re?.Code}），本次不重试");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogWarning("【抽奖异常】{reason}", TaskStepAccumulator.DescribeException(ex));
            throw;
        }
    }

    /// <summary>
    /// 将本次抽奖新增的关注统一转移到指定分组中
    /// </summary>
    public async Task GroupFollowing(BiliCookie ck)
    {
        if (!_tianXuanFollowed.Any())
        {
            logger.LogInformation("未关注主播");
            TaskStepAccumulator.Record("自动分组关注的主播", TaskStepStatus.Skipped, "本次没有新增的抽奖关注");
            return;
        }

        logger.LogInformation(
            "【抽奖的主播】{ups}",
            string.Join("，", _tianXuanFollowed.Select(x => x.Uname))
        );

        //目标分组up集合
        List<ListItemDto> targetUps = await GetNeedGroup(ck);
        logger.LogInformation(
            "【将自动分组】{ups}",
            string.Join("，", targetUps.Select(x => x.Uname))
        );

        if (!targetUps.Any())
        {
            TaskStepAccumulator.Record("自动分组关注的主播", TaskStepStatus.Skipped, "没有需要移动分组的新增关注");
            return;
        }

        //目标分组Id
        long targetGroupId = await GetOrCreateTianXuanGroupId(ck);

        //执行批量分组
        var referer = string.Format(RelationApiConstant.CopyReferer, ck.UserId);
        var req = new CopyUserToGroupRequest(
            targetUps.Select(x => x.Uid).ToList(),
            targetGroupId.ToString(),
            ck.BiliJct
        );
        var re = await apiApi.CopyUpsToGroup(req, ck.ToString(), referer);

        if (re?.Code == 0)
        {
            logger.LogInformation("【分组结果】全部成功");
        }
        else
        {
            throw new BiliBusinessException($"主播分组未获成功确认（业务码 {re?.Code}），未自动重试");
        }
    }

    /// <summary>
    /// 获取抽奖前最后一个关注的up
    /// </summary>
    /// <returns></returns>
    private async Task<long> GetLastFollowUpId(BiliCookie ck)
    {
        var followings = await apiApi.GetFollowings(
            new GetFollowingsRequest(long.Parse(ck.UserId), FollowingsOrderType.TimeDesc),
            ck.ToString()
        );
        EnsureFollowingsValid(followings);
        return followings.Data!.List.FirstOrDefault()?.Mid ?? 0;
    }

    /// <summary>
    /// 获取本次需要自动分组的主播
    /// </summary>
    /// <returns></returns>
    private async Task<List<ListItemDto>> GetNeedGroup(BiliCookie ck)
    {
        List<long> addUpIds = new();

        //获取最后一个upId之后关注的所有upId
        var followings = await apiApi.GetFollowings(
            new GetFollowingsRequest(long.Parse(ck.UserId), FollowingsOrderType.TimeDesc),
            ck.ToString()
        );

        EnsureFollowingsValid(followings);
        foreach (UpInfoDto item in followings.Data?.List ?? [])
        {
            if (item.Mid == _lastFollowUpId)
            {
                break;
            }

            addUpIds.Add(item.Mid);
        }

        //和成功抽奖的主播取交集
        List<ListItemDto> target = new();
        foreach (var listItemDto in _tianXuanFollowed)
        {
            if (addUpIds.Contains(listItemDto.Uid))
                target.Add(listItemDto);
        }

        return target;
    }

    /// <summary>
    /// 获取或创建天选时刻分组
    /// </summary>
    /// <returns></returns>
    private async Task<long> GetOrCreateTianXuanGroupId(BiliCookie ck)
    {
        //获取天选分组Id，没有就创建
        long groupId = 0;
        string referer = string.Format(RelationApiConstant.GetTagsReferer, ck.UserId);
        var groups = await apiApi.GetTags(ck.ToString(), referer);
        if (groups?.Code != 0 || groups.Data is null)
            throw new BiliBusinessException($"获取关注分组失败（业务码 {groups?.Code}），未盲目创建分组");
        var tianXuanGroup = groups.Data.FirstOrDefault(x => x.Name == "天选时刻");
        if (tianXuanGroup == null)
        {
            logger.LogInformation("“天选时刻”分组不存在，尝试创建...");
            //创建一个
            var createRe = await apiApi.CreateTag(
                new CreateTagRequest { Tag = "天选时刻", Csrf = ck.BiliJct },
                ck.ToString()
            );
            if (createRe?.Code != 0 || createRe.Data is null || createRe.Data.Tagid <= 0)
            {
                throw new BiliBusinessException($"创建天选时刻分组失败（业务码 {createRe?.Code}），未执行分组移动");
            }

            groupId = createRe.Data.Tagid;
            logger.LogInformation("创建成功");
        }
        else
        {
            logger.LogInformation("“天选时刻”分组已存在");
            groupId = tianXuanGroup.Tagid;
        }

        if (groupId <= 0)
            throw new BiliBusinessException("天选时刻分组编号无效，未执行分组移动");
        return groupId;
    }

    private static void EnsureFollowingsValid(BiliApiResponse<GetFollowingsResponse>? response)
    {
        if (response?.Code != 0 || response.Data?.List is null
            || response.Data.Total > 0 && response.Data.List.Count == 0)
            throw new BiliBusinessException($"获取关注列表失败（业务码 {response?.Code}），未执行后续关注分组操作");
    }

    #endregion

    public Task SendDanmakuToFansMedalLive(
        BiliCookie ck,
        CancellationToken cancellationToken = default
    ) => RunFansMedalTaskAsync(ck, "sendDanmu", cancellationToken);

    public Task SendHeartBeatToFansMedalLive(
        BiliCookie ck,
        CancellationToken cancellationToken = default
    ) => RunFansMedalTaskAsync(ck, "watchLive", cancellationToken);

    public Task LikeFansMedalLive(BiliCookie ck, CancellationToken cancellationToken = default) =>
        RunFansMedalTaskAsync(ck, "like", cancellationToken);

    private async Task RunFansMedalTaskAsync(
        BiliCookie ck,
        string action,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!LiveFansMedalTaskRunner.ShouldRun(liveFansMedalTaskOptions.CurrentValue, action))
        {
            LiveFansMedalTaskRunner.RecordSkip(action, "配置未开启或任务量为零");
            return;
        }
        if (!await CheckLiveCookie(ck, cancellationToken))
            throw new BiliBusinessException("直播 Cookie 配置失败");
        var runner = new LiveFansMedalTaskRunner(
            liveApi,
            liveTraceApi,
            logger,
            liveFansMedalTaskOptions.CurrentValue,
            securityOptions.CurrentValue.UserAgent
        );
        await runner.RunAsync(ck, action, cancellationToken);
    }

    /// <summary>
    /// 自动配置直播相关 Cookie，来兼容较低版本中保存的 Cookie 配置
    /// </summary>
    /// <returns>
    /// bool 成功配置 or not
    /// </returns>
    private async Task<bool> CheckLiveCookie(BiliCookie cookie, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!string.IsNullOrWhiteSpace(cookie.LiveBuvid))
            return true;
        try
        {
            using var response = await liveApi.GetLiveHome(cookie.ToString(), cancellationToken);
            response.EnsureSuccessStatusCode();
            var payload = JsonSerializer.Deserialize<BiliApiResponse>(
                await response.Content.ReadAsStringAsync(cancellationToken),
                JsonSerializerOptionsBuilder.DefaultOptions);
            if (payload?.Code != 0 || !response.Headers.TryGetValues("Set-Cookie", out var headers))
                throw new BiliBusinessException("直播 Cookie 响应未确认成功");
            var refreshed = new BiliCookie(new Dictionary<string, string>(cookie.CookieItemDictionary));
            refreshed.MergeCurrentCookieBySetCookieHeaders(headers);
            if (string.IsNullOrWhiteSpace(refreshed.LiveBuvid) || refreshed.UserId != cookie.UserId)
                throw new BiliBusinessException("直播 Cookie 响应缺少有效设备标识或账号不一致");
            cookie.MergeCurrentCookie(refreshed.CookieStr);
            logger.LogInformation("直播 Cookie 已配置");
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning("直播 Cookie 配置未完成（{error}），未执行后续互动", exception.GetType().Name);
            return false;
        }
    }
}
