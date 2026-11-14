using System.Text.Json;

namespace Ray.BiliBiliTool.DomainService;

/// <summary>
/// 从部署目录 config/bili_access_key.json 读取 TV 扫码登录得到的 access_key。
/// 观看剧集任务（ogvwatchnew）的开始观看与上报完成接口要求 access_key 鉴权，
/// 仅使用 Web Cookie 会被拒绝（-403/-401）。
/// </summary>
public static class BiliAccessKeyProvider
{
    private const string FileName = "bili_access_key.json";

    public static string? GetAccessKey()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "config", FileName);
            if (!File.Exists(path))
                return null;

            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.TryGetProperty("access_key", out var accessKey)
                ? accessKey.GetString()
                : null;
        }
        catch
        {
            return null;
        }
    }
}
