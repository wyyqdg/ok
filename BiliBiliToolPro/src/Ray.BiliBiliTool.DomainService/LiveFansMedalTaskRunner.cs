using Microsoft.Extensions.Logging;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.LiveApi;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.LiveTraceApi;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain.Exceptions;
using Ray.BiliBiliTool.Domain.Tasks;

namespace Ray.BiliBiliTool.DomainService;

public class LiveFansMedalTaskRunner(
    ILiveApi liveApi,
    ILiveTraceApi traceApi,
    ILogger logger,
    LiveFansMedalTaskOptions options,
    string userAgent,
    Func<TimeSpan, CancellationToken, Task>? delay = null
)
{
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;
    private int _likesSent;

    public async Task RunAsync(BiliCookie cookie, string action, CancellationToken token = default)
    {
        var customBudget = action switch
        {
            "like" => Math.Clamp(options.LikeNumber, 0, 5000),
            "sendDanmu" => Math.Clamp(options.SendDanmakuNumber, 0, 100),
            _ => Math.Clamp(options.HeartBeatNumber, 0, 1440) * 60,
        };
        if (!ShouldRun(options, action))
        {
            RecordSkip(action, "配置未开启或任务量为零");
            return;
        }

        var medals = await GetMedalsAsync(cookie, token);
        var failures = 0;
        var processed = 0;
        var unsupported = 0;
        // Limit concurrent watch sessions while retaining parallel watching.
        using var watchSlots = new SemaphoreSlim(8);
        async Task ExecuteAsync(FansMedalPanelItem medal)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                var data = await GetTasksAsync(cookie, medal, token);
                if (LiveFansMedalTaskOptions.SkipForLevel(options.SkipLevel100Medals, data.Level)) return;
                var plan = LiveFansMedalTaskPlanner.Plan(data, action);
                var target = Math.Min(
                    plan.Remaining,
                    options.FollowDailyTaskLimit
                        ? action == "like"
                            ? 5000
                            : action == "sendDanmu"
                                ? 100
                                : 86400
                        : customBudget
                );
                if (action == "like")
                    target = Math.Min(target, 5000 - _likesSent);
                if (target <= 0)
                    return;

                if (action == "watchLive")
                {
                    await watchSlots.WaitAsync(token);
                    try
                    {
                        await WatchAsync(cookie, medal, target, token);
                    }
                    finally
                    {
                        watchSlots.Release();
                    }
                }
                else
                {
                    await InteractAsync(cookie, medal, data, action, target, token);
                }
                Interlocked.Increment(ref processed);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (UnsupportedMedalTaskException exception)
            {
                Interlocked.Increment(ref unsupported);
                logger.LogWarning(
                    "粉丝牌 {medal} 的{action}任务已跳过：{reason}；标题「{title}」，进度「{progress}」",
                    TaskStepAccumulator.CleanText(medal.Medal.Medal_name, 64),
                    ActionName(action),
                    exception.Message,
                    TaskStepAccumulator.CleanText(exception.TaskInfo.Title, 120),
                    TaskStepAccumulator.CleanText(exception.TaskInfo.Sub_title, 120)
                );
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref failures);
                logger.LogError(
                    "粉丝牌 {medal} 的 {action} 任务失败：{reason}",
                    medal.Medal.Medal_name,
                    action,
                    ex is BiliBusinessException or InvalidOperationException
                        ? ex.Message
                        : ex.GetType().Name
                );
            }
        }

        if (action == "watchLive")
            await Task.WhenAll(medals.Select(ExecuteAsync));
        else
            foreach (var medal in medals)
                await ExecuteAsync(medal);

        if (failures > 0)
            throw new BiliBusinessException($"{failures} 个粉丝牌的 {action} 任务执行失败");
        if (unsupported > 0)
            TaskStepAccumulator.Record(
                ActionName(action),
                processed > 0 ? TaskStepStatus.Succeeded : TaskStepStatus.Skipped,
                $"跳过 {unsupported} 个粉丝牌：无法识别任务格式，详见日志"
            );
        else if (processed == 0)
            RecordSkip(action, medals.Count == 0 ? "没有符合筛选条件的粉丝牌" : "没有待执行的任务量");
    }

    internal static void RecordSkip(string action, string reason) =>
        TaskStepAccumulator.Record(ActionName(action), TaskStepStatus.Skipped, reason);

    private static string ActionName(string action) => action switch
    {
        "like" => "点赞直播间",
        "sendDanmu" => "发送弹幕",
        "watchLive" => "直播时长挂机",
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };

    private async Task<List<FansMedalPanelItem>> GetMedalsAsync(
        BiliCookie cookie,
        CancellationToken token
    )
    {
        var result = new Dictionary<long, FansMedalPanelItem>();
        var excluded = options.GetExcludedAnchorIds();
        var included = options.GetIncludedAnchorIds();
        for (var page = 1; page <= 1000; page++)
        {
            var data = Require(
                await liveApi.GetFansMedalPanel(page, cookie.ToString(), token),
                "获取粉丝牌列表"
            );
            foreach (var item in data.Special_list.Concat(data.List))
            {
                if (
                    item.Medal.Target_id > 0
                    && item.Room_info.Room_id > 0
                    && !LiveFansMedalTaskOptions.SkipForLevel(options.SkipLevel100Medals, item.Medal.Level)
                    && !excluded.Contains(item.Medal.Target_id)
                    && (!options.OnlySelectedAnchors || included.Contains(item.Medal.Target_id))
                )
                    result.TryAdd(item.Medal.Target_id, item);
            }
            if (!data.Page_info.Has_more && page >= data.Page_info.Total_page)
                return result.Values.ToList();
            await _delay(TimeSpan.FromMilliseconds(500), token);
        }
        throw new BiliBusinessException("粉丝牌列表分页未完成");
    }

    private async Task<ActivatedMedalResponse> GetTasksAsync(
        BiliCookie cookie,
        FansMedalPanelItem medal,
        CancellationToken token
    ) =>
        Require(
            await liveApi.GetActivatedMedalInfo(
                medal.Medal.Target_id,
                cookie.BiliJct,
                cookie.ToString(),
                token
            ),
            "获取粉丝牌任务进度"
        );

    private async Task<int> InteractAsync(
        BiliCookie cookie,
        FansMedalPanelItem medal,
        ActivatedMedalResponse data,
        string action,
        int target,
        CancellationToken token
    )
    {
        var sent = 0;
        var failures = 0;
        var previous = LiveFansMedalTaskPlanner.Plan(data, action);
        while (sent < target && previous.Remaining > 0)
        {
            var roundTarget = Math.Min(
                target - sent,
                Math.Min(previous.Remaining, previous.RoundSize)
            );
            var roundSent = 0;
            while (roundSent < roundTarget)
            {
                token.ThrowIfCancellationRequested();
                var room = Require(
                    await liveApi.GetLiveRoomInfo(medal.Room_info.Room_id, token),
                    "获取直播状态"
                );
                if (action == "like" && room.Live_Status != 1)
                    return sent;
                if (
                    action == "sendDanmu"
                    && options.DanmakuOnlyWhenOffline
                    && room.Live_Status == 1
                )
                    return sent;
                // A live room can be lit with likes without additional chat messages.
                if (
                    action == "sendDanmu"
                    && !data.Is_lighted
                    && room.Live_Status == 1
                    && options.EnableLike
                )
                    return sent;
                var amount = action == "like" ? Math.Min(10, roundTarget - roundSent) : 1;
                if (action == "like")
                {
                    amount = Math.Min(amount, 5000 - _likesSent);
                    if (amount <= 0)
                        return sent;
                }
                BiliApiResponse response;
                if (action == "like")
                    response = await liveApi.LikeLiveRoom(
                        new LikeLiveRoomRequest(
                            medal.Room_info.Room_id,
                            cookie.BiliJct,
                            amount,
                            medal.Medal.Target_id,
                            cookie.UserId
                        ).RawTextBuild(),
                        cookie.ToString()
                    );
                else
                    response = await liveApi.SendLiveDanmuku(
                        new SendLiveDanmukuRequest(
                            cookie.BiliJct,
                            medal.Room_info.Room_id,
                            options.DanmakuContent
                        )
                        {
                            Rnd = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(),
                        },
                        cookie.ToString()
                    );
                if (response.Code != 0)
                {
                    failures++;
                    var threshold =
                        action == "like"
                            ? 3
                            : Math.Clamp(options.SendDanmakugiveUpThreshold, 1, 10);
                    if (failures >= threshold)
                        throw new BiliBusinessException($"粉丝牌互动失败，错误码 {response.Code}");
                }
                else
                {
                    sent += amount;
                    roundSent += amount;
                    failures = 0;
                    if (action == "like")
                        _likesSent += amount;
                }
                await _delay(TimeSpan.FromSeconds(action == "like" ? 3 : 7), token);
            }

            var wasLighted = data.Is_lighted;
            data = await GetTasksAsync(cookie, medal, token);
            var latest = LiveFansMedalTaskPlanner.Plan(data, action);
            LogProgress(medal, data, action);
            // A lighting task changes into a different daily task after lighting.
            if (!wasLighted && data.Is_lighted)
            {
                if (!options.FollowDailyTaskLimit)
                    return sent;
                target = Math.Min(action == "like" ? 5000 : 100, sent + latest.Remaining);
                previous = latest;
                continue;
            }
            if (roundSent >= previous.RoundSize && latest.Remaining >= previous.Remaining)
            {
                await _delay(TimeSpan.FromSeconds(3), token);
                data = await GetTasksAsync(cookie, medal, token);
                latest = LiveFansMedalTaskPlanner.Plan(data, action);
                if (latest.Remaining >= previous.Remaining)
                    throw new BiliBusinessException("互动已发送，B 站任务进度尚未更新");
            }
            previous = latest;
        }
        return sent;
    }

    public static bool ShouldRun(LiveFansMedalTaskOptions configuration, string action) => action switch
    {
        "like" => configuration.EnableLike && (configuration.FollowDailyTaskLimit || configuration.LikeNumber > 0),
        "sendDanmu" => configuration.EnableDanmaku && (configuration.FollowDailyTaskLimit || configuration.SendDanmakuNumber > 0),
        "watchLive" => configuration.EnableWatch && (configuration.FollowDailyTaskLimit || configuration.HeartBeatNumber > 0),
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };

    private async Task WatchAsync(
        BiliCookie cookie,
        FansMedalPanelItem medal,
        int target,
        CancellationToken token
    )
    {
        var roomId = medal.Room_info.Room_id;
        var room = Require(await liveApi.GetLiveRoomInfo(roomId, token), "获取直播状态");
        if (room.Live_Status != 1 || room.Parent_area_id <= 0)
            return;
        var uuid = Guid.NewGuid().ToString();
        var device = $"[\"{cookie.LiveBuvid}\",\"{uuid}\"]";
        async Task<HeartBeatResponse> EnterAsync(int fallbackInterval)
        {
            token.ThrowIfCancellationRequested();
            var response = await traceApi.EnterRoom(new EnterRoomRequest(roomId, room.Parent_area_id,
                room.Area_id, 0, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), userAgent,
                cookie.BiliJct, medal.Medal.Target_id, device), cookie.ToString(), token);
            if (response?.Code != 0 || !TryGetHeartBeatState(response.Data, fallbackInterval, out var chain))
                throw new BiliBusinessException("进入直播间未取得有效心跳参数");
            return chain!;
        }

        var state = await EnterAsync(60);
        var watched = 0;
        var sequence = 1;
        var failures = 0;
        var lastCheck = 0;
        var rebuilds = 0;
        while (watched < target)
        {
            token.ThrowIfCancellationRequested();
            var interval = state.Heartbeat_interval;
            await _delay(TimeSpan.FromSeconds(interval), token);
            token.ThrowIfCancellationRequested();
            room = Require(await liveApi.GetLiveRoomInfo(roomId, token), "获取直播状态");
            if (room.Live_Status != 1)
                return;
            var response = await traceApi.HeartBeat(new HeartBeatRequest(roomId, room.Parent_area_id,
                room.Area_id, sequence, cookie.LiveBuvid, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                state.Timestamp, userAgent, state.Secret_rule, state.Secret_key!, cookie.BiliJct,
                uuid, device, interval, medal.Medal.Target_id), cookie.ToString(), token);
            var validChain = TryGetHeartBeatState(response?.Data, interval, out var nextState);
            if (response?.Code != 0 || !validChain)
            {
                if (++failures >= Math.Clamp(options.HeartBeatSendGiveUpThreshold, 1, 10))
                    throw new BiliBusinessException($"直播观看心跳未成功，业务码 {response?.Code}");
                if (validChain)
                    state = nextState!;
                else if (rebuilds++ < 2)
                {
                    logger.LogWarning("直播间 {room} 的心跳链失效，重新建立；保留已确认的观看进度", roomId);
                    state = await EnterAsync(interval);
                    sequence = 1;
                }
                else
                    throw new BiliBusinessException("直播观看心跳链反复失效，已停止重建");
                continue;
            }

            state = nextState!;
            failures = 0;
            sequence++;
            watched += interval;
            if (watched - lastCheck >= 60 || watched >= target)
            {
                var data = await GetTasksAsync(cookie, medal, token);
                var remaining = LiveFansMedalTaskPlanner.Plan(data, "watchLive").Remaining;
                LogProgress(medal, data, "watchLive");
                lastCheck = watched;
                if (remaining == 0)
                    return;
                if (options.FollowDailyTaskLimit && watched >= target)
                {
                    await _delay(TimeSpan.FromSeconds(3), token);
                    token.ThrowIfCancellationRequested();
                    data = await GetTasksAsync(cookie, medal, token);
                    if (LiveFansMedalTaskPlanner.Plan(data, "watchLive").Remaining > 0)
                        throw new BiliBusinessException("观看时长已达到目标，B 站任务尚未完成");
                }
            }
        }
    }

    private static bool TryGetHeartBeatState(HeartBeatResponse? response, int fallbackInterval,
        out HeartBeatResponse? state)
    {
        state = null;
        if (response is null || string.IsNullOrWhiteSpace(response.Secret_key)
            || response.Secret_rule is not { Count: > 0 } || response.Timestamp <= 0
            || response.Heartbeat_interval < 0 || response.Heartbeat_interval > 300)
            return false;
        state = new HeartBeatResponse
        {
            Secret_key = response.Secret_key,
            Secret_rule = response.Secret_rule,
            Timestamp = response.Timestamp,
            Heartbeat_interval = response.Heartbeat_interval == 0 ? fallbackInterval : response.Heartbeat_interval,
        };
        return true;
    }

    private void LogProgress(FansMedalPanelItem medal, ActivatedMedalResponse data, string action)
    {
        var task = data.Task_info.FirstOrDefault(item => item.Jump_type == action);
        logger.LogInformation(
            "粉丝牌 {medal} 的任务进度：{progress}，完成状态：{done}",
            medal.Medal.Medal_name,
            task?.Sub_title ?? "",
            task?.Is_done ?? false
        );
    }

    private static T Require<T>(BiliApiResponse<T>? response, string operation)
        where T : class
    {
        if (response?.Code != 0 || response.Data is null)
            throw new BiliBusinessException($"{operation}失败，错误码 {response?.Code}");
        return response.Data;
    }
}
