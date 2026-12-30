using Microsoft.Extensions.Logging.Abstractions;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Charge;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.NavApi;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain.Exceptions;

namespace Ray.BiliBiliTool.DomainService.UnitTests;

public class ChargeOutcomeEnhancementTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("-1")]
    [InlineData("0")]
    [InlineData("invalid")]
    [InlineData("123")]
    [InlineData("456")]
    [InlineData("9223372036854775808")]
    public async Task InvalidOrSelfTarget_NeverCallsTheChargeApi(string? target)
    {
        var service = Create(target, (_, _) => throw new InvalidOperationException("No requests expected"));
        await Assert.ThrowsAsync<BiliBusinessException>(() => service.Charge(User(), EnhancementTest.Cookie()));
    }

    [Theory]
    [InlineData(false, 5)]
    [InlineData(true, 1)]
    public async Task IneligibleAccountOrLowBalance_DoesNotCharge(bool annual, int balance)
    {
        var user = User();
        user.VipType = annual ? VipType.Annual : VipType.None;
        user.Wallet!.Coupon_balance = balance;
        await Create("789", (_, _) => throw new InvalidOperationException("No requests expected"))
            .Charge(user, EnhancementTest.Cookie());
    }

    [Theory]
    [InlineData(2028, 2, 28, 15, 0)]
    [InlineData(2028, 2, 28, 16, 1)]
    [InlineData(2028, 2, 29, 16, 0)]
    [InlineData(2027, 2, 28, 1, 1)]
    public async Task MonthEndGuardHonorsBusinessZoneBeforeAnyPayment(int year, int month, int day, int hour, int expected)
    {
        var clock = new EnhancementClock { Now = new(year, month, day, hour, 0, 0, TimeSpan.Zero) };
        var calls = 0;
        var options = new ChargeTaskOptions { IsEnable = true, AutoChargeUpId = "789", OnlyAtMonthEnd = true };
        var service = new ChargeDomainService(NullLogger<ChargeDomainService>.Instance,
            EnhancementTest.Options(new DailyTaskOptions()), EnhancementTest.Options(options),
            EnhancementTest.Api<IApiApi>((method, _) =>
            {
                Assert.Equal(nameof(IApiApi.ChargeV2Async), method);
                calls++;
                var result = Result(4);
                result.Order_no = "";
                return Task.FromResult(new BiliApiResponse<ChargeV2Response> { Code = 0, Data = result });
            }), clock);
        await service.Charge(User(), EnhancementTest.Cookie());
        Assert.Equal(expected, calls);
    }

    [Fact]
    public void MonthEndGuardRejectsUnknownZoneAndConflictingDateWithoutPersistingRandomComments()
    {
        var options = new ChargeTaskOptions { IsEnable = true, AutoChargeUpId = "789", OnlyAtMonthEnd = true,
            Cron = "0 0 12 28 * ?", BusinessTimeZoneId = "Invalid/Zone" };
        Assert.Equal(2, options.Validate(new(options)).Count());
        options.BusinessTimeZoneId = "Asia/Shanghai";
        options.Cron = "0 0 12 L * ?";
        Assert.NotEmpty(options.GetChargeComment());
        Assert.Equal("", options.ToConfigDictionary()["ChargeTaskConfig:ChargeComment"]);
    }

    [Fact]
    public async Task MissingWallet_IsNotTreatedAsConfirmedZeroBalance()
    {
        var user = User();
        user.Wallet = null;
        await Assert.ThrowsAsync<BiliBusinessException>(() => Create("789", (_, _) => throw new InvalidOperationException())
            .Charge(user, EnhancementTest.Cookie()));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("business-error")]
    [InlineData("missing-data")]
    [InlineData("pending")]
    public async Task UnconfirmedCharge_IsReportedAsFailureAndDoesNotSendAComment(string scenario)
    {
        var calls = 0;
        var service = Create("789", (method, _) =>
        {
            Assert.Equal(nameof(IApiApi.ChargeV2Async), method);
            calls++;
            var response = scenario == "null" ? null : new BiliApiResponse<ChargeV2Response>
            {
                Code = scenario == "business-error" ? -400 : 0,
                Data = scenario == "missing-data" ? null : Result(scenario == "pending" ? 1 : 4),
            };
            return Task.FromResult(response!);
        });
        await Assert.ThrowsAsync<BiliBusinessException>(() => service.Charge(User(), EnhancementTest.Cookie()));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfirmedCharge_RemainsSuccessfulWhenCommentFails(bool transportError)
    {
        var payments = 0;
        var comments = 0;
        var service = Create("789", (method, arguments) =>
        {
            if (method == nameof(IApiApi.ChargeV2Async))
            {
                payments++;
                var request = Assert.IsType<ChargeRequest>(arguments[0]);
                Assert.Equal(789, request.Up_mid);
                Assert.Equal(5m, request.Bp_num);
                return Task.FromResult(new BiliApiResponse<ChargeV2Response> { Code = 0, Data = Result(4) });
            }
            Assert.Equal(nameof(IApiApi.ChargeCommentAsync), method);
            comments++;
            if (transportError) throw new HttpRequestException("synthetic comment failure");
            return Task.FromResult(new BiliApiResponse<ChargeResponse> { Code = -400 });
        });
        await service.Charge(User(), EnhancementTest.Cookie());
        Assert.Equal(1, payments);
        Assert.Equal(1, comments);
    }

    [Fact]
    public async Task MissingOrderNumber_DoesNotTriggerAnotherPaymentOrAnInvalidComment()
    {
        var calls = 0;
        await Create("789", (method, _) =>
        {
            Assert.Equal(nameof(IApiApi.ChargeV2Async), method);
            calls++;
            var response = Result(4);
            response.Order_no = "";
            return Task.FromResult(new BiliApiResponse<ChargeV2Response> { Code = 0, Data = response });
        }).Charge(User(), EnhancementTest.Cookie());
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Cancellation_ReachesThePaymentRequestAndEscapesWithoutRetry()
    {
        using var cancellation = new CancellationTokenSource();
        var calls = 0;
        var service = Create("789", (method, arguments) =>
        {
            calls++;
            Assert.Equal(nameof(IApiApi.ChargeV2Async), method);
            Assert.Equal(cancellation.Token, Assert.IsType<CancellationToken>(arguments[^1]));
            cancellation.Cancel();
            return Task.FromCanceled<BiliApiResponse<ChargeV2Response>>(cancellation.Token);
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.Charge(User(), EnhancementTest.Cookie(), cancellation.Token));
        Assert.Equal(1, calls);
    }

    private static ChargeDomainService Create(string? target, Func<string, object?[], object?> handler) => new(
        NullLogger<ChargeDomainService>.Instance, EnhancementTest.Options(new DailyTaskOptions()),
        EnhancementTest.Options(new ChargeTaskOptions { IsEnable = true, AutoChargeUpId = target }),
        EnhancementTest.Api<IApiApi>(handler));

    private static UserInfo User() => new()
    {
        Mid = 456,
        VipStatus = VipStatus.Enable,
        VipType = VipType.Annual,
        Wallet = new() { Coupon_balance = 5 },
        Wbi_img = new() { img_url = "synthetic", sub_url = "synthetic" },
    };

    private static ChargeV2Response Result(int status) => new()
    {
        Status = status, Bp_num = "5", Order_no = "synthetic-order", Up_mid = 789,
    };
}
