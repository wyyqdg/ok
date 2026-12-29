using System.Text.Json.Nodes;
using Ray.BiliBiliTool.Domain.Exceptions;
using Ray.BiliBiliTool.Infrastructure.Cookie;

namespace Ray.BiliBiliTool.DomainService.UnitTests;

public class CookiePersistenceEnhancementTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ok-cookie-regression-" + Guid.NewGuid().ToString("N"));
    private string Target => Path.Combine(_directory, "cookies.json");

    [Fact]
    public void CookieItems_IgnoreEmptyFlagsAndKeepTheLastDuplicateWithoutSplittingValues()
    {
        var cookie = new CookieInfo(new());
        cookie.MergeCurrentCookie("DedeUserID=123;; ignored; token=abc=def==; buvid3=old; buvid3=new; =invalid;");
        Assert.Equal("123", cookie.CookieItemDictionary["DedeUserID"]);
        Assert.Equal("abc=def==", cookie.CookieItemDictionary["token"]);
        Assert.Equal("new", cookie.CookieItemDictionary["buvid3"]);
        Assert.Equal(3, cookie.CookieItemDictionary.Count);
    }

    [Fact]
    public void SetCookieHeaders_DoNotTurnAttributesIntoCookies()
    {
        var cookie = new CookieInfo(new());
        cookie.MergeCurrentCookieBySetCookieHeaders(new[]
        {
            "LIVE_BUVID=old; Domain=.bilibili.com; Path=/; HttpOnly",
            "LIVE_BUVID=new; Expires=Wed, 30 Dec 2026 00:00:00 GMT; Secure; SameSite=None",
        });
        Assert.Equal("new", Assert.Single(cookie.CookieItemDictionary).Value);
    }

    [Theory]
    [InlineData("key=line\r\nbreak")]
    [InlineData("ke\ny=value")]
    public void ControlCharacters_AreRejectedWithoutPartiallyMerging(string input)
    {
        var cookie = new CookieInfo(new() { ["old"] = "preserved" });
        Assert.Throws<BiliValidationException>(() => cookie.MergeCurrentCookie("first=value;" + input));
        Assert.Equal("preserved", Assert.Single(cookie.CookieItemDictionary).Value);
    }

    [Fact]
    public async Task UpdatingAnAccount_MatchesItsUidNotASubstringInAnotherCookie()
    {
        Directory.CreateDirectory(_directory);
        var other = "DedeUserID=9123; SESSDATA=synthetic-contains-123";
        await File.WriteAllTextAsync(Target, new JsonObject
        {
            ["BiliBiliCookies"] = new JsonArray(other, "DedeUserID=123; SESSDATA=synthetic-old"),
            ["Other"] = new JsonObject { ["Value"] = "preserved" },
        }.ToJsonString());
        var updated = "DedeUserID=123; SESSDATA=synthetic-new; token=with=equals";
        await CookieJsonStore.SaveAsync(Target, updated, "123");
        var saved = JsonNode.Parse(await File.ReadAllTextAsync(Target))!;
        Assert.Equal(other, saved["BiliBiliCookies"]![0]!.GetValue<string>());
        Assert.Equal(updated, saved["BiliBiliCookies"]![1]!.GetValue<string>());
        Assert.Equal("preserved", saved["Other"]!["Value"]!.GetValue<string>());
        Assert.Single(Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task ExistingCommentsAndTrailingCommas_DoNotPreventAnAtomicUpdate()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(Target, """{ /* synthetic comment */ "BiliBiliCookies":["DedeUserID=123; SESSDATA=old",], "Other":true, }""");
        await CookieJsonStore.SaveAsync(Target, "DedeUserID=123; SESSDATA=new", "123");
        var saved = JsonNode.Parse(await File.ReadAllTextAsync(Target))!;
        Assert.True(saved["Other"]!.GetValue<bool>());
        Assert.Equal("DedeUserID=123; SESSDATA=new", Assert.Single(saved["BiliBiliCookies"]!.AsArray())!.GetValue<string>());
    }

    [Theory]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("""{"BiliBiliCookies":42}""")]
    [InlineData("""{"BiliBiliCookies":[42]}""")]
    public async Task MalformedExistingConfiguration_IsNeverOverwritten(string original)
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(Target, original);
        await Assert.ThrowsAnyAsync<Exception>(() => CookieJsonStore.SaveAsync(Target, "DedeUserID=123; SESSDATA=new", "123"));
        Assert.Equal(original, await File.ReadAllTextAsync(Target));
        Assert.Single(Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task ConcurrentAccountRefreshes_KeepEveryAccountAndNoTemporaryFiles()
    {
        await Task.WhenAll(Enumerable.Range(1, 16).Select(userId => CookieJsonStore.SaveAsync(Target,
            $"DedeUserID={userId}; SESSDATA=synthetic-{userId}", userId.ToString())));
        var saved = JsonNode.Parse(await File.ReadAllTextAsync(Target))!["BiliBiliCookies"]!.AsArray();
        Assert.Equal(16, saved.Count);
        Assert.Equal(16, saved.Select(value => value!.GetValue<string>()).Distinct().Count());
        Assert.Single(Directory.GetFiles(_directory));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Target));
    }

    [Fact]
    public async Task WrongUidAndCancellation_DoNotCreateOrReplaceCredentials()
    {
        await Assert.ThrowsAsync<BiliValidationException>(() => CookieJsonStore.SaveAsync(Target, "DedeUserID=9123; SESSDATA=synthetic", "123"));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CookieJsonStore.SaveAsync(Target,
            "DedeUserID=123; SESSDATA=synthetic", "123", cancellation.Token));
        Assert.False(File.Exists(Target));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, true);
    }
}
