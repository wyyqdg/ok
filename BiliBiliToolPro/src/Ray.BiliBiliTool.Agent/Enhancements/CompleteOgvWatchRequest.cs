namespace Ray.BiliBiliTool.Agent.Enhancements;

public class CompleteOgvWatchRequest(long taskId, string token, string csrf)
{
    public string? access_key { get; set; }
    public string? actionKey { get; set; }
    public string? appkey { get; set; }
    public string build { get; } = VipBigPointAppRequestSigner.Build;
    public string c_locale { get; } = "zh_CN";
    public string channel { get; } = Constants.Channel;
    public string? csrf { get; set; } = csrf;
    public string device { get; } = "android";
    public int disable_rcmd { get; } = 0;
    public string mobi_app { get; } = "android";
    public string platform { get; } = "android";
    public string s_locale { get; } = "zh_CN";
    public string? sign { get; set; }
    public long task_id { get; set; } = taskId;
    public string token { get; set; } = token;
    public string? task_sign { get; set; }
    public long timestamp { get; set; }
    public long ts { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
}
