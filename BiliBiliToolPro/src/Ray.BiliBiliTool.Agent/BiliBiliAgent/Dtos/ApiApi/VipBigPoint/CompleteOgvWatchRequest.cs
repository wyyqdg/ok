namespace Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.VipBigPoint;

/// <summary>
/// 上报完成观看剧集任务请求（/pgc/activity/deliver/task/complete）
/// 参考 bruno/api.bilibili.com/pgc/activity/deliver/task/complete-ogv.yml
/// 需要 access_key + task_sign + sign（APP 签名）。
/// 注意：参与签名的字段值只使用字母数字与 [._-]，保证签名字符串与实际表单编码一致。
/// </summary>
public class CompleteOgvWatchRequest
{
    public string? access_key { get; set; }

    public string appkey { get; set; } = "";

    public string build { get; } = "8451100";

    public string c_locale { get; } = "zh_CN";

    public string channel { get; } = Constants.Channel;

    public int disable_rcmd { get; } = 0;

    public string mobi_app { get; } = "android";

    public string platform { get; } = "android";

    public string s_locale { get; } = "zh_CN";

    public long task_id { get; set; }

    public string? task_sign { get; set; }

    /// <summary>
    /// 当前时间（毫秒）
    /// </summary>
    public long timestamp { get; set; }

    public string? token { get; set; }

    /// <summary>
    /// 当前时间（秒）
    /// </summary>
    public long ts { get; set; }

    public string? sign { get; set; }
}
