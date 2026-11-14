namespace Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.VipBigPoint;

/// <summary>
/// 开始观看剧集任务响应
/// </summary>
public class StartOgvWatchResponse
{
    public string? closeType { get; set; }

    public string? showTime { get; set; }

    /// <summary>
    /// 观看倒计时配置，携带本次观看任务的 task_id 和 token
    /// </summary>
    public WatchCountDownCfg? watch_count_down_cfg { get; set; }
}

public class WatchCountDownCfg
{
    public long task_id { get; set; }

    public string? token { get; set; }

    /// <summary>
    /// 需要观看的毫秒数（通常为 600000，即 10 分钟）
    /// </summary>
    public long milliseconds { get; set; }
}
