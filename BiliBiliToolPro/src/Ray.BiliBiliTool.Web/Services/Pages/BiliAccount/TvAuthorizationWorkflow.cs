using Ray.BiliBiliTool.Config.SQLite;
using Ray.BiliBiliTool.DomainService.Enhancements;

namespace Ray.BiliBiliTool.Web.Services.Pages.BiliAccount;

public sealed record TvAuthorizationStatus(bool IsConfigured, bool IsExpired, DateTimeOffset? ExpiresAt);

public interface ITvAuthorizationWorkflow
{
    TvAuthorizationStatus GetStatus(string userId);
    Task SaveAsync(TvAuthorizationCredential credential);
    Task RevokeAsync(string userId);
}

public sealed class TvAuthorizationWorkflow(IConfiguration configuration, TimeProvider? clock = null) : ITvAuthorizationWorkflow
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public TvAuthorizationStatus GetStatus(string userId)
    {
        ValidateUserId(userId);
        var configured = !string.IsNullOrWhiteSpace(configuration[$"VipBigPointConfig:AccessKeys:{userId}"]);
        var expiresValue = configuration[$"VipBigPointConfig:AccessKeyExpiresAt:{userId}"];
        DateTimeOffset? expiry = null;
        if (!string.IsNullOrWhiteSpace(expiresValue) && (!long.TryParse(expiresValue, out var parsedExpiry) || parsedExpiry < 0))
            return new(configured, true, null);
        if (long.TryParse(expiresValue, out var timestamp) && timestamp > 0)
        {
            try { expiry = DateTimeOffset.FromUnixTimeSeconds(timestamp); }
            catch (ArgumentOutOfRangeException) { return new(configured, true, null); }
        }
        return new(configured, configured && expiry <= _clock.GetUtcNow(), expiry);
    }

    public Task SaveAsync(TvAuthorizationCredential credential)
    {
        ArgumentNullException.ThrowIfNull(credential);
        ValidateUserId(credential.UserId);
        var storedAccounts = configuration.GetSection("BiliBiliCookies").Get<List<string>>() ?? [];
        if (!storedAccounts.Any(cookie => cookie.Split(';', StringSplitOptions.TrimEntries)
            .Any(part => part == $"DedeUserID={credential.UserId}")))
            throw new InvalidOperationException("所选 B 站账号已删除或变更，未保存 TV 授权");
        if (string.IsNullOrWhiteSpace(credential.AccessKey) || credential.AccessKey.Length > 2048
            || credential.AccessKey.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)) || credential.ExpiresAt <= _clock.GetUtcNow())
            throw new InvalidOperationException("TV 授权凭据无效或已过期，请重新扫码");
        return PersistAsync(credential.UserId, credential.AccessKey, credential.ExpiresAt?.ToUnixTimeSeconds() ?? 0);
    }

    public Task RevokeAsync(string userId)
    {
        ValidateUserId(userId);
        return PersistAsync(userId, "", 0);
    }

    private Task PersistAsync(string userId, string accessKey, long expiresAt)
    {
        if (configuration is not IConfigurationRoot root)
            throw new InvalidOperationException("配置存储不可用，未保存 TV 授权");
        var provider = root.Providers.OfType<SqliteConfigurationProvider>().SingleOrDefault()
            ?? throw new InvalidOperationException("配置数据库不可用，未保存 TV 授权");
        provider.BatchSet(new Dictionary<string, string>
        {
            [$"VipBigPointConfig:AccessKeys:{userId}"] = accessKey,
            [$"VipBigPointConfig:AccessKeyExpiresAt:{userId}"] = expiresAt.ToString(System.Globalization.CultureInfo.InvariantCulture),
        });
        root.Reload();
        return Task.CompletedTask;
    }

    private static void ValidateUserId(string userId)
    {
        if (!long.TryParse(userId, out var numericId) || numericId <= 0
            || userId != numericId.ToString(System.Globalization.CultureInfo.InvariantCulture))
            throw new ArgumentException("B 站 UID 无效", nameof(userId));
    }
}
