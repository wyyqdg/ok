using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ray.BiliBiliTool.Domain.Exceptions;

namespace Ray.BiliBiliTool.Infrastructure.Cookie;

public static class CookieJsonStore
{
    private static readonly SemaphoreSlim WriteGate = new(1, 1);

    public static async Task SaveAsync(string path, string cookie, string userId,
        CancellationToken cancellationToken = default)
    {
        if (!TryReadUserId(cookie, out var incomingId)
            || !long.TryParse(userId, NumberStyles.None, CultureInfo.InvariantCulture, out var expectedId)
            || expectedId <= 0 || incomingId != expectedId)
            throw new BiliValidationException("Cookie 与待保存的 B 站账号不一致");

        await WriteGate.WaitAsync(cancellationToken);
        string? temporaryPath = null;
        try
        {
            var fullPath = Path.GetFullPath(path);
            var document = File.Exists(fullPath)
                ? JsonNode.Parse(await File.ReadAllTextAsync(fullPath, cancellationToken),
                    documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) as JsonObject
                    ?? throw new BiliValidationException("Cookie 配置文件格式无效，保留原文件")
                : new JsonObject();
            JsonArray cookies;
            if (document.TryGetPropertyValue("BiliBiliCookies", out var existing))
                cookies = existing as JsonArray
                    ?? throw new BiliValidationException("Cookie 配置列表格式无效，保留原文件");
            else
                document["BiliBiliCookies"] = cookies = new JsonArray();

            var replaced = false;
            for (var index = 0; index < cookies.Count; index++)
            {
                if (cookies[index] is not JsonValue value || !value.TryGetValue<string>(out var savedCookie))
                    throw new BiliValidationException("Cookie 配置项格式无效，保留原文件");
                if (!TryReadUserId(savedCookie, out var savedId) || savedId != expectedId)
                    continue;
                cookies[index] = cookie;
                replaced = true;
            }
            if (!replaced)
                cookies.Add(cookie);

            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            temporaryPath = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.Asynchronous,
            };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using (var output = new FileStream(temporaryPath, options))
            {
                var content = Encoding.UTF8.GetBytes(document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
                await output.WriteAsync(content, cancellationToken);
                await output.FlushAsync(cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, fullPath, true);
        }
        finally
        {
            try
            {
                if (temporaryPath is not null && File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
            finally
            {
                WriteGate.Release();
            }
        }
    }

    private static bool TryReadUserId(string cookie, out long userId)
    {
        var parsed = new CookieInfo(new Dictionary<string, string>());
        parsed.MergeCurrentCookie(cookie);
        return long.TryParse(parsed.CookieItemDictionary.GetValueOrDefault("DedeUserID"),
            NumberStyles.None, CultureInfo.InvariantCulture, out userId) && userId > 0;
    }
}
