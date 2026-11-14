using System.Security.Cryptography;
using System.Text;

namespace Ray.BiliBiliTool.Agent.BiliBiliAgent.Utils;

/// <summary>
/// 哔哩哔哩 APP 接口签名（appkey + seckey 方案，android64）
/// </summary>
public static class AppSignHelper
{
    public const string AppKey = "4409e2ce8ffd12b8";

    private const string AppSec = "59b43e04ad6965f34319062b478f83dd";

    /// <summary>
    /// 对参数集合生成 APP 签名：按 key 字典序排序、URL 编码后拼接，追加 seckey 取 MD5。
    /// </summary>
    public static string Sign(IDictionary<string, string> parameters)
    {
        var query = string.Join(
            "&",
            parameters
                .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}")
        );
        var hash = MD5.HashData(Encoding.UTF8.GetBytes(query + AppSec));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
