using System.ComponentModel.DataAnnotations;
using Ray.BiliBiliTool.Config.Options;
using Xunit;

namespace Ray.BiliBiliTool.Config.UnitTests;

public class BiliEnhancementOptionsTests
{
    [Fact]
    public void UpgradeDefaults_DoNotEnableAdditionalRequestsOrAccountWrites()
    {
        var daily = new DailyTaskOptions();
        Assert.False(daily.IsUpFriendlyMode);
        Assert.False(daily.SelectFavorite);
        Assert.False(daily.EnablePersistentCoinSelection);
        Assert.Equal(0, daily.AccountIntervalMaxSeconds);
        Assert.Equal(60, daily.UpFriendlyWatchSeconds);
        Assert.False(new VipBigPointOptions().EnableEnhancedOgvWatch);
    }

    [Fact]
    public void VipSettingsSave_CannotOverwriteOrSerializeAuthorizationTokens()
    {
        var options = new VipBigPointOptions
        {
            EnableEnhancedOgvWatch = true,
            AccessKeys = new() { ["123"] = "synthetic-tv-token" },
            AccessKeyExpiresAt = new() { ["123"] = 9999 },
        };
        var saved = options.ToConfigDictionary();
        Assert.Equal("true", saved["VipBigPointConfig:EnableEnhancedOgvWatch"]);
        Assert.DoesNotContain(saved, entry => entry.Key.Contains("AccessKey") || entry.Value.Contains("synthetic-tv-token"));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(3601, 0)]
    [InlineData(60, -1)]
    [InlineData(60, 301)]
    public void ExcessiveDurations_AreRejectedByTheSettingsForm(int watch, int interval)
    {
        var options = new DailyTaskOptions { UpFriendlyWatchSeconds = watch, AccountIntervalMaxSeconds = interval };
        Assert.False(Validator.TryValidateObject(options, new ValidationContext(options), [], true));
    }

    [Fact]
    public void DailySettingsSave_PreservesEveryEnhancementSwitch()
    {
        var saved = new DailyTaskOptions
        {
            IsUpFriendlyMode = true, SelectFavorite = true, EnablePersistentCoinSelection = true,
            UpFriendlyWatchSeconds = 45, AccountIntervalMaxSeconds = 90,
        }.ToConfigDictionary();
        Assert.Equal("true", saved["DailyTaskConfig:IsUpFriendlyMode"]);
        Assert.Equal("true", saved["DailyTaskConfig:SelectFavorite"]);
        Assert.Equal("true", saved["DailyTaskConfig:EnablePersistentCoinSelection"]);
        Assert.Equal("45", saved["DailyTaskConfig:UpFriendlyWatchSeconds"]);
        Assert.Equal("90", saved["DailyTaskConfig:AccountIntervalMaxSeconds"]);
    }
}
