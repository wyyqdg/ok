using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Daily;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Video;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.VipBigPoint;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.VipBigPoint.ThreeDaysSign;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ShowApi;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Utils;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain.Exceptions;
using Ray.BiliBiliTool.DomainService.Dtos;
using Ray.BiliBiliTool.DomainService.Interfaces;

namespace Ray.BiliBiliTool.DomainService;

public class VipBigPointDomainService(
    ILogger<VipBigPointDomainService> logger,
    IOptionsMonitor<VipBigPointOptions> vipBigPointOptions,
    IShowApi showApi,
    IApiApi apiApi,
    IAccountDomainService accountDomainService,
    IVideoDomainService videoDomainService
) : IVipBigPointDomainService
{
    private readonly VipBigPointOptions _vipBigPointOptions = vipBigPointOptions.CurrentValue;

    public async Task<VipBigPointCombine> GetCombineAsync(BiliCookie ck)
    {
        var allTasks = await apiApi.GetCombineAsync(
            new GetCombineRequest { csrf = ck.BiliJct, buvid = ck.Buvid },
            ck.ToString()
        );
        if (allTasks.Code != 0 || allTasks.Data is null)
            throw new BiliBusinessException(allTasks.ToJsonStr());
        return allTasks.Data;
    }

    /// <summary>
    /// 领取大会员专属等级加速包
    /// </summary>
    public async Task VipExpressAsync(BiliCookie ck)
    {
        var re = await apiApi.GetVouchersInfoAsync(ck.ToString());
        if (re.Code == 0 && re.Data is not null)
        {
            var state = re.Data.List.Find(x => x.Type == 9)?.State;

            switch (state)
            {
                case 2:
                    logger.LogInformation("大会员经验观看任务未完成");
                    logger.LogInformation("开始观看视频");
                    // 观看视频，暂时没有好办法解决，先这样使着
                    DailyTaskInfo dailyTaskInfo = await accountDomainService.GetDailyTaskStatus(ck);
                    await videoDomainService.WatchAndShareVideo(dailyTaskInfo, ck);
                    // 跳转到未兑换，执行兑换任务
                    goto case 0;

                case 1:
                    logger.LogInformation("大会员经验已兑换");
                    break;

                case 0:
                    logger.LogInformation("大会员经验未兑换");
                    //兑换api
                    var response = await apiApi.ObtainVipExperienceAsync(
                        new VipExperienceRequest { csrf = ck.BiliJct },
                        ck.ToString()
                    );
                    if (response.Code != 0)
                    {
                        logger.LogInformation(
                            "大会员经验领取失败，错误信息：{message}",
                            response.Message
                        );
                        break;
                    }

                    logger.LogInformation("领取成功，经验+10 √");
                    var combine = await GetCombineAsync(ck);
                    combine.LogPointInfo(logger);
                    break;

                default:
                    logger.LogDebug("大会员经验领取失败，未知错误");
                    break;
            }
        }
    }

    /// <summary>
    /// 签到
    /// </summary>
    /// <param name="ck"></param>
    /// <exception cref="Exception"></exception>
    public async Task SignAsync(BiliCookie ck)
    {
        var signInfo = await apiApi.GetThreeDaySignAsync(
            new ThreeDaySignRequest { csrf = ck.BiliJct },
            ck.ToString()
        );
        if (signInfo.Data?.three_day_sign.signed == true)
        {
            logger.LogInformation("已完成，跳过");
            logger.LogInformation(signInfo.Data.ToString());
            return;
        }

        BiliApiResponse<Sign2Response> re = await apiApi.Sign2Async(
            new Sign2RequestPath(ck.BiliJct),
            new Sign2Request(),
            ck.ToString()
        );
        if (re.Code != 0 || re.Data is null)
        {
            // The sign endpoint may answer with a transient error (e.g. 6007000) after
            // the score has already been granted, and the status endpoint can lag behind.
            for (var attempt = 0; attempt < 3; attempt++)
            {
                await Task.Delay(3 * 1000);
                var signedInfo = await apiApi.GetThreeDaySignAsync(
                    new ThreeDaySignRequest { csrf = ck.BiliJct },
                    ck.ToString()
                );
                if (signedInfo.Data?.three_day_sign.signed == true)
                {
                    logger.LogWarning(
                        "签到接口返回失败但状态已为已签到，按成功处理：{re}",
                        re.ToJsonStr()
                    );
                    logger.LogInformation("签到成功");
                    signedInfo.Data?.LogPointInfo(logger);
                    return;
                }
            }

            throw new BiliBusinessException(re.ToJsonStr());
        }

        logger.LogInformation("签到成功");
        logger.LogInformation(re.Data.ToString());

        signInfo = await apiApi.GetThreeDaySignAsync(
            new ThreeDaySignRequest { csrf = ck.BiliJct },
            ck.ToString()
        );
        signInfo.Data?.LogPointInfo(logger);
    }

    /// <summary>
    /// 领取任务
    /// </summary>
    /// <param name="combine"></param>
    /// <param name="ck"></param>
    public async Task ReceiveDailyMissionsAsync(VipBigPointCombine combine, BiliCookie ck)
    {
        const string moduleCode = "日常任务";

        var module = combine.Task_info.Modules.FirstOrDefault(x => x.module_title == moduleCode);
        var missionsNeedReceive = module?.common_task_item.Where(x => x.state == 0).ToList();
        if (missionsNeedReceive == null || missionsNeedReceive.Count == 0)
        {
            logger.LogInformation("均已领取，跳过");
            return;
        }

        foreach (var targetTask in missionsNeedReceive)
        {
            logger.LogInformation("开始领取任务：{task}", targetTask.title);
            await TryReceive(targetTask.task_code, ck);
        }
    }

    public async Task ReceiveAndCompleteAsync(
        VipBigPointCombine info,
        string moduleCode,
        string taskCode,
        BiliCookie ck,
        Func<string, BiliCookie, Task<bool>> completeFunc
    )
    {
        var module = info.Task_info.Modules.FirstOrDefault(x => x.module_title == moduleCode);
        var bonusTask = module?.common_task_item.FirstOrDefault(x => x.task_code == taskCode);

        if (bonusTask == null)
        {
            logger.LogInformation("任务失效");
            return;
        }

        if (bonusTask.state == 3)
        {
            logger.LogInformation("已完成，跳过");
            return;
        }

        if (bonusTask.state == 0)
        {
            logger.LogInformation("开始领取任务");
            await TryReceive(bonusTask.task_code, ck);
        }

        logger.LogInformation("开始完成任务");
        var re = await completeFunc(taskCode, ck);

        //确认
        if (re)
        {
            // The task state can lag behind the score grant, so re-check a few times.
            var success = false;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var combine = await GetCombineAsync(ck);
                module = combine.Task_info.Modules.FirstOrDefault(x => x.module_title == moduleCode);
                bonusTask = module?.common_task_item.FirstOrDefault(x => x.task_code == taskCode);
                success = bonusTask is { state: 3, complete_times: >= 1 };
                if (success)
                    break;
                await Task.Delay(3 * 1000);
            }

            if (success)
                logger.LogInformation("确认：成功，经验 +10");
            else
                logger.LogWarning(
                    "确认：任务状态未更新 state={state} complete_times={times}",
                    bonusTask?.state,
                    bonusTask?.complete_times
                );
        }
    }

    public async Task<bool> CompleteAsync(string taskCode, BiliCookie ck)
    {
        var request = new ReceiveOrCompleteTaskRequest(taskCode);
        var re = await apiApi.VipBigPointCompleteAsync(request, ck.ToString());
        if (re.Code == 0)
        {
            logger.LogInformation("已完成");
            return true;
        }

        logger.LogInformation("失败：{msg}", re.ToJsonStr());
        return false;
    }

    public async Task<bool> CompleteViewAsync(string taskCode, BiliCookie ck)
    {
        var channel = taskCode switch
        {
            "animatetab" => "jp_channel",
            "filmtab" => "tv_channel",
            _ => throw new ArgumentOutOfRangeException(
                nameof(taskCode),
                $"Invalid taskCode: {taskCode}"
            ),
        };

        logger.LogInformation("开始浏览");
        await Task.Delay(10 * 1000);

        var request = new ViewRequest(channel);
        var re = await apiApi.VipBigPointViewComplete(request, ck.ToString());
        if (re.Code == 0)
        {
            logger.LogInformation("浏览完成");
            return true;
        }

        logger.LogInformation("浏览失败：{msg}", re.ToJsonStr());
        return false;
    }

    public async Task<bool> CompleteViewVipMallAsync(string taskCode, BiliCookie ck)
    {
        var re = await showApi.ViewVipMallAsync(
            new ViewVipMallRequest { Csrf = ck.BiliJct },
            ck.ToString()
        );
        if (re.Code != 0)
            throw new BiliBusinessException(re.ToJsonStr());
        return true;
    }

    public async Task<bool> CompleteV2Async(string taskCode, BiliCookie ck)
    {
        var request = new ReceiveOrCompleteTaskRequest(taskCode);
        var re = await apiApi.VipBigPointCompleteV2(request, ck.ToString());
        if (re.Code == 0)
        {
            logger.LogInformation("已完成");
            return true;
        }

        logger.LogInformation("失败：{msg}", re.ToJsonStr());
        return false;
    }

    /// <summary>
    /// 观看剧集任务（ogvwatchnew）完整流程：
    /// 开始观看（deliver/material/receive）获取 task_id/token，
    /// 再上报完成（deliver/task/complete，需 access_key + task_sign + sign）。
    /// 参考 bruno/api.bilibili.com/pgc/activity 与上游 issue #1195。
    /// </summary>
    public async Task<bool> CompleteOgvWatchAsync(string taskCode, BiliCookie ck)
    {
        var accessKey = BiliAccessKeyProvider.GetAccessKey();
        if (string.IsNullOrWhiteSpace(accessKey))
        {
            logger.LogInformation(
                "未配置 access_key，无法完成观看剧集任务（需 TV 扫码获取 access_key 后写入 config/bili_access_key.json）"
            );
            return true; // 返回 true 让外层重新查询任务状态并如实汇报
        }

        // 开始观看，获取本次观看任务的 task_id 和 token
        var startRequest = new StartOgvWatchRequest { access_key = accessKey };
        var start = await apiApi.StartOgvWatchAsync(startRequest, ck.ToString());
        var cfg = start.Data?.watch_count_down_cfg;
        if (start.Code != 0 || cfg is null || cfg.task_id == 0 || string.IsNullOrEmpty(cfg.token))
        {
            logger.LogInformation("开始观看失败：{msg}", start.ToJsonStr());
            return true;
        }
        logger.LogInformation("开始观看成功，task_id={task_id}", cfg.task_id);

        // 上报完成。APP 签名：先排除 sign/task_sign 算出 task_sign，再带上 task_sign 算出 sign
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var parameters = new Dictionary<string, string>
        {
            ["access_key"] = accessKey,
            ["appkey"] = AppSignHelper.AppKey,
            ["build"] = startRequest.build,
            ["c_locale"] = startRequest.c_locale,
            ["channel"] = startRequest.channel,
            ["disable_rcmd"] = "0",
            ["mobi_app"] = "android",
            ["platform"] = "android",
            ["s_locale"] = startRequest.s_locale,
            ["task_id"] = cfg.task_id.ToString(),
            ["timestamp"] = timestamp.ToString(),
            ["token"] = cfg.token,
            ["ts"] = (timestamp / 1000).ToString(),
        };
        var taskSign = AppSignHelper.Sign(parameters);
        parameters["task_sign"] = taskSign;
        var sign = AppSignHelper.Sign(parameters);

        var completeRequest = new CompleteOgvWatchRequest
        {
            access_key = accessKey,
            appkey = AppSignHelper.AppKey,
            task_id = cfg.task_id,
            token = cfg.token,
            task_sign = taskSign,
            timestamp = timestamp,
            ts = timestamp / 1000,
            sign = sign,
        };
        var re = await apiApi.CompleteOgvWatchAsync(completeRequest, ck.ToString());
        if (re.Code == 0)
            logger.LogInformation("上报完成成功");
        else
            // 上游 issue #1195：上报即使返回错误码，任务也可能实际完成，以状态确认为准
            logger.LogInformation("上报完成返回：{msg}（以任务状态确认为准）", re.ToJsonStr());

        return true;
    }

    #region private

    /// <summary>
    /// 领取任务
    /// </summary>
    private async Task TryReceive(string? taskCode, BiliCookie ck)
    {
        if (string.IsNullOrEmpty(taskCode))
        {
            logger.LogInformation("任务编码缺失，跳过领取");
            return;
        }

        BiliApiResponse? re = null;
        try
        {
            var request = new ReceiveOrCompleteTaskRequest(taskCode);
            re = await apiApi.VipBigPointReceiveV2(request, ck.ToString());
            if (re.Code == 0)
                logger.LogInformation("领取任务成功");
            else
                logger.LogInformation("领取任务失败：{msg}", re.ToJsonStr());
        }
        catch (Exception e)
        {
            logger.LogError("领取任务异常");
            logger.LogError(e.Message + re?.ToJsonStr());
        }
    }

    private async Task<bool> WatchBangumi(BiliCookie ck)
    {
        if (_vipBigPointOptions.ViewBangumiList.Count == 0)
            return false;

        long randomSsid = _vipBigPointOptions.ViewBangumiList[
            new Random().Next(0, _vipBigPointOptions.ViewBangumiList.Count)
        ];

        var res = await GetBangumi(randomSsid, ck);
        if (res is null)
        {
            return false;
        }

        var videoInfo = res.Value.Item1;

        // 随机播放时间
        int playedTime = new Random().Next(905, 1800);
        // 观看该视频
        var request = new UploadVideoHeartbeatRequest()
        {
            Aid = long.Parse(videoInfo.Aid),
            Bvid = videoInfo.Bvid,
            Cid = videoInfo.Cid,
            Mid = long.Parse(ck.UserId),
            Sid = randomSsid,
            Epid = res.Value.Item2,
            Csrf = ck.BiliJct,
            Type = 4,
            Sub_type = 1,
            Start_ts = DateTime.Now.ToTimeStamp() - playedTime,
            Played_time = playedTime,
            Realtime = playedTime,
            Real_played_time = playedTime,
        };
        BiliApiResponse apiResponse = await apiApi.UploadVideoHeartbeat(
            request.Aid,
            request.Played_time,
            request,
            ck.ToString()
        );
        if (apiResponse.Code == 0)
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// 从自定义的番剧ssid中选择其中的一部中的一集
    /// </summary>
    /// <param name="randomSsid">番剧ssid</param>
    /// <returns></returns>
    private async Task<(VideoInfoDto, long)?> GetBangumi(long randomSsid, BiliCookie ck)
    {
        try
        {
            if (randomSsid is 0 or long.MinValue)
                return null;
            var bangumiInfo = await apiApi.GetBangumiBySsid(randomSsid, ck.ToString());

            // 从获取的剧集中随机获得其中的一集

            var bangumi = bangumiInfo.Result.episodes[
                new Random().Next(0, bangumiInfo.Result.episodes.Count)
            ];
            var videoInfo = new VideoInfoDto()
            {
                Bvid = bangumi.bvid,
                Aid = bangumi.aid.ToString(),
                Cid = bangumi.cid,
                Copyright = 1,
                Duration = bangumi.duration,
                Title = bangumi.share_copy,
            };
            logger.LogInformation("本次播放的正片为：{title}", bangumi.share_copy);
            return (videoInfo, bangumi.ep_id);
        }
        catch (Exception e)
        {
            logger.LogError(e.Message);
        }

        return null;
    }

    #endregion
}
