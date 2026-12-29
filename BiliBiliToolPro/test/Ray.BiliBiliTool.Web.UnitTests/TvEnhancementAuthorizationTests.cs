using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Ray.BiliBiliTool.Config.SQLite;
using Ray.BiliBiliTool.DomainService.Enhancements;
using Ray.BiliBiliTool.Web.Services.Pages.BiliAccount;
using Xunit;

namespace Ray.BiliBiliTool.Web.UnitTests;

public class TvEnhancementAuthorizationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bili-tv-auth-tests", Guid.NewGuid().ToString("N"));
    private readonly IConfigurationRoot _configuration;
    private TvAuthorizationWorkflow Workflow => new(_configuration);

    public TvEnhancementAuthorizationTests()
    {
        Directory.CreateDirectory(_directory);
        _configuration = new ConfigurationBuilder().AddSqlite($"Data Source={Path.Combine(_directory, "panel.db")}",
            tableName: Ray.BiliBiliTool.Config.Constants.SqliteTableName).Build();
        Provider.BatchSet(new()
        {
            ["BiliBiliCookies:0"] = "DedeUserID=123; SESSDATA=synthetic-session",
            ["BiliBiliCookies:1"] = "DedeUserID=456; SESSDATA=synthetic-other-session",
        });
        _configuration.Reload();
    }

    private SqliteConfigurationProvider Provider => _configuration.Providers.OfType<SqliteConfigurationProvider>().Single();

    [Fact]
    public async Task Save_IsPerUidAndSurvivesAConfigurationReload()
    {
        var expiry = DateTimeOffset.UtcNow.AddHours(1);
        await Workflow.SaveAsync(new("123", "synthetic-tv-token", expiry));
        Assert.True(Workflow.GetStatus("123").IsConfigured);
        Assert.False(Workflow.GetStatus("456").IsConfigured);
        _configuration.Reload();
        Assert.False(Workflow.GetStatus("123").IsExpired);
        Assert.Equal(expiry.ToUnixTimeSeconds(), Workflow.GetStatus("123").ExpiresAt!.Value.ToUnixTimeSeconds());
        Assert.DoesNotContain("synthetic-tv-token", Workflow.GetStatus("123").ToString());
    }

    [Fact]
    public async Task ReorderingAccounts_DoesNotMoveTheAuthorizationToAnotherUid()
    {
        await Workflow.SaveAsync(new("123", "synthetic-tv-token", null));
        await new BiliAccountPageWorkflow(_configuration, null!).ReorderAsync(0, 1);
        Assert.True(Workflow.GetStatus("123").IsConfigured);
        Assert.False(Workflow.GetStatus("456").IsConfigured);
        Assert.StartsWith("DedeUserID=456", _configuration["BiliBiliCookies:0"]);
    }

    [Fact]
    public async Task RemovingLastAccountForUid_ClearsItsSavedToken()
    {
        await Workflow.SaveAsync(new("123", "synthetic-tv-token", null));
        await new BiliAccountPageWorkflow(_configuration, null!).DeleteAsync(0);
        Assert.False(Workflow.GetStatus("123").IsConfigured);
        Assert.Equal("", _configuration["VipBigPointConfig:AccessKeys:123"]);
        Assert.StartsWith("DedeUserID=456", _configuration["BiliBiliCookies:0"]);
    }

    [Fact]
    public async Task StaleDialog_CannotSaveAuthorizationAfterTheSelectedAccountWasChanged()
    {
        await new BiliAccountPageWorkflow(_configuration, null!).UpdateAsync(0, "DedeUserID=789; SESSDATA=synthetic-updated-session");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Workflow.SaveAsync(new("123", "synthetic-tv-token", null)));
        Assert.False(Workflow.GetStatus("123").IsConfigured);
    }

    [Fact]
    public async Task ChangingAnAccountUid_ClearsOnlyThePreviousUidsToken()
    {
        await Workflow.SaveAsync(new("123", "synthetic-tv-token", null));
        await Workflow.SaveAsync(new("456", "synthetic-other-token", null));
        await new BiliAccountPageWorkflow(_configuration, null!).UpdateAsync(0, "DedeUserID=789; SESSDATA=synthetic-updated-session");
        Assert.False(Workflow.GetStatus("123").IsConfigured);
        Assert.False(Workflow.GetStatus("789").IsConfigured);
        Assert.True(Workflow.GetStatus("456").IsConfigured);
    }

    [Fact]
    public async Task RevokingLocalAuthorization_DoesNotLogOutTheWebAccount()
    {
        await Workflow.SaveAsync(new("123", "synthetic-tv-token", null));
        await Workflow.RevokeAsync("123");
        Assert.False(Workflow.GetStatus("123").IsConfigured);
        Assert.StartsWith("DedeUserID=123", _configuration["BiliBiliCookies:0"]);
    }

    [Theory]
    [InlineData("123:other")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData(" 123")]
    public void InvalidUid_CannotBecomeAConfigurationPath(string uid) =>
        Assert.Throws<ArgumentException>(() => Workflow.GetStatus(uid));

    [Theory]
    [InlineData("not-a-timestamp")]
    [InlineData("-1")]
    [InlineData("9223372036854775807")]
    public async Task MalformedExpiry_IsReportedAsExpiredRatherThanValid(string expiry)
    {
        await Workflow.SaveAsync(new("123", "synthetic-tv-token", null));
        Provider.Set("VipBigPointConfig:AccessKeyExpiresAt:123", expiry);
        _configuration.Reload();
        Assert.True(Workflow.GetStatus("123").IsExpired);
    }

    public void Dispose()
    {
        (_configuration as IDisposable)?.Dispose();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
