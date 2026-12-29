using Microsoft.Extensions.Logging.Abstractions;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.NavApi;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain.Exceptions;

namespace Ray.BiliBiliTool.DomainService.UnitTests;

public class VipPrivilegeOutcomeEnhancementTests
{
    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(0, 69801, true)]
    [InlineData(69801, 69801, false)]
    public async Task AlreadyClaimedBenefits_AreSkippedRatherThanMarkedFailed(int coupon, int benefits, bool expected)
    {
        var codes = new Queue<int>(new[] { coupon, benefits });
        var service = Service((_, _) => Task.FromResult(new BiliApiResponse { Code = codes.Dequeue() }));
        Assert.Equal(expected, await service.ReceiveVipPrivilege(User(), EnhancementTest.Cookie()));
        Assert.Empty(codes);
    }

    [Theory]
    [InlineData(-400, 0)]
    [InlineData(0, -400)]
    [InlineData(-101, 69801)]
    public async Task ARejectedBenefit_DoesNotHideFailureOrPreventTheOtherBenefit(int coupon, int benefits)
    {
        var codes = new Queue<int>(new[] { coupon, benefits });
        var service = Service((_, _) => Task.FromResult(new BiliApiResponse { Code = codes.Dequeue() }));
        await Assert.ThrowsAsync<BiliBusinessException>(() => service.ReceiveVipPrivilege(User(), EnhancementTest.Cookie()));
        Assert.Empty(codes);
    }

    [Fact]
    public async Task MissingResponse_IsFailedButTheSecondBenefitIsStillAttempted()
    {
        var calls = 0;
        var service = Service((_, _) => Task.FromResult(++calls == 1 ? null! : new BiliApiResponse { Code = 0 }));
        await Assert.ThrowsAsync<BiliBusinessException>(() => service.ReceiveVipPrivilege(User(), EnhancementTest.Cookie()));
        Assert.Equal(2, calls);
    }

    private static VipPrivilegeDomainService Service(Func<string, object?[], object?> handler) => new(
        NullLogger<VipPrivilegeDomainService>.Instance, EnhancementTest.Api<IApiApi>(handler),
        EnhancementTest.Options(new VipPrivilegeOptions { IsEnable = true }));

    private static UserInfo User() => new()
    {
        Mid = 123, VipStatus = VipStatus.Enable, VipType = VipType.Annual,
        Wbi_img = new() { img_url = "synthetic", sub_url = "synthetic" },
    };
}
