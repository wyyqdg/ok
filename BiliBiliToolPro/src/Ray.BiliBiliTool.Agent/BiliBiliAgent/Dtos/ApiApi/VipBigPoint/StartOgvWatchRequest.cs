namespace Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.VipBigPoint;

/// <summary>
/// 开始观看剧集任务请求（/pgc/activity/deliver/material/receive）
/// 参考 bruno/api.bilibili.com/pgc/activity/deliver/material/receive.yml
/// </summary>
public class StartOgvWatchRequest
{
    public string? access_key { get; set; }

    public string activity_code { get; } = "";

    public string build { get; } = "8451100";

    public string c_locale { get; } = "zh_CN";

    public string channel { get; } = Constants.Channel;

    public int disable_rcmd { get; } = 0;

    /// <summary>
    /// 剧集 ep_id，默认《让子弹飞》
    /// </summary>
    public long ep_id { get; set; } = 328482;

    public string from_spmid { get; } = "activity.h5.0.0";

    public string mobi_app { get; } = "android";

    public string platform { get; } = "android";

    public string s_locale { get; } = "zh_CN";

    /// <summary>
    /// 剧集 season_id，默认《让子弹飞》
    /// </summary>
    public long season_id { get; set; } = 12548;

    public string spmid { get; } = "united.player-video-detail.0.0";

    public string statistics { get; } =
        "{\"appId\":1,\"platform\":3,\"version\":\"8.45.1\",\"abtest\":\"\"}";
}
