using System.ComponentModel.DataAnnotations;
using Ray.BiliBiliTool.Config.Options;
using Xunit;

namespace Ray.BiliBiliTool.Config.UnitTests;

public class ChargeConfigurationEnhancementTests
{
    [Fact]
    public void FreshConfiguration_IsDisabledAndDoesNotChooseARecipient()
    {
        var options = new ChargeTaskOptions();
        Assert.False(options.IsEnable);
        Assert.True(string.IsNullOrWhiteSpace(options.AutoChargeUpId));
        Assert.NotEmpty(options.ToConfigDictionary());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("-1")]
    [InlineData("0")]
    [InlineData("invalid")]
    public void EnablingCharge_RequiresAnExplicitPositiveUid(string? target)
    {
        var options = new ChargeTaskOptions { IsEnable = true, AutoChargeUpId = target };
        Assert.False(Validator.TryValidateObject(options, new ValidationContext(options), [], true));
        Assert.Throws<ValidationException>(() => options.ToConfigDictionary());
    }

    [Fact]
    public void AnExplicitRecipient_IsSavedWithoutFallbackSubstitution()
    {
        var options = new ChargeTaskOptions { IsEnable = true, AutoChargeUpId = "789" };
        Assert.True(Validator.TryValidateObject(options, new ValidationContext(options), [], true));
        Assert.Equal("789", options.ToConfigDictionary()["ChargeTaskConfig:AutoChargeUpId"]);
    }
}
