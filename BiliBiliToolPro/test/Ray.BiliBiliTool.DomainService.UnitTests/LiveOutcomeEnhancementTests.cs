using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Relation;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.UpInfo;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.LiveApi;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain.Exceptions;
using Ray.BiliBiliTool.Domain.Tasks;

namespace Ray.BiliBiliTool.DomainService.UnitTests;

public class LiveOutcomeEnhancementTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(-101, true)]
    public async Task SignNeedsASuccessCodeAndNonemptyData(int code, bool data)
    {
        var service = Service((method, arguments) => Task.FromResult(new BiliApiResponse<LiveSignResponse>
            { Code = code, Data = data ? new() : null }));
        await Assert.ThrowsAsync<BiliBusinessException>(() => service.LiveSign(EnhancementTest.Cookie()));
    }

    [Fact]
    public async Task WalletErrorCannotTriggerAnExchangeEvenWhenItContainsPlausibleData()
    {
        int writes = 0;
        var service = Service((method, arguments) =>
        {
            if (method == nameof(ILiveApi.GetLiveWalletStatus))
                return Task.FromResult(new BiliApiResponse<LiveWalletStatusResponse> { Code = -101, Data = new() { Silver_2_coin_left = 1 } });
            writes++;
            throw new InvalidOperationException();
        });
        await Assert.ThrowsAsync<BiliBusinessException>(() => service.ExchangeSilver2Coin(EnhancementTest.Cookie()));
        Assert.Equal(0, writes);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(-101, true)]
    public async Task ExchangeCannotSucceedWithErrorDataOrMissingData(int code, bool data)
    {
        var service = Service((method, arguments) => method == nameof(ILiveApi.GetLiveWalletStatus)
            ? Task.FromResult(new BiliApiResponse<LiveWalletStatusResponse> { Code = 0, Data = new() { Silver_2_coin_left = 1 } })
            : Task.FromResult(new BiliApiResponse<Silver2CoinResponse> { Code = code, Data = data ? new() : null }));
        await Assert.ThrowsAsync<BiliBusinessException>(() => service.ExchangeSilver2Coin(EnhancementTest.Cookie()));
    }

    [Fact]
    public async Task ExhaustedExchangeQuotaIsASkipRatherThanAnAttemptedSuccess()
    {
        using var steps = new TaskStepAccumulator();
        var service = Service((method, arguments) =>
        {
            Assert.Equal(nameof(ILiveApi.GetLiveWalletStatus), method);
            return Task.FromResult(new BiliApiResponse<LiveWalletStatusResponse> { Code = 0, Data = new() });
        });
        Assert.False(await service.ExchangeSilver2Coin(EnhancementTest.Cookie()));
        Assert.Equal(TaskStepStatus.Skipped, Assert.Single(steps.Results).Status);
    }

    [Fact]
    public async Task LotteryErrorDataCannotBeUsedToJoinARoom()
    {
        int writes = 0;
        var service = Service((method, arguments) =>
        {
            if (method == nameof(ILiveApi.CheckTianXuan))
                return Task.FromResult(new BiliApiResponse<CheckTianXuanDto> { Code = -101, Data = Check() });
            writes++;
            throw new InvalidOperationException();
        });
        await Assert.ThrowsAsync<BiliBusinessException>(() => service.TryJoinTianXuan(Room(1), EnhancementTest.Cookie()));
        Assert.Equal(0, writes);
    }

    [Fact]
    public async Task LotteryCancellationIsNotSwallowed()
    {
        var service = Service((method, arguments) => Task.FromException<BiliApiResponse<CheckTianXuanDto>>(new OperationCanceledException()));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.TryJoinTianXuan(Room(1), EnhancementTest.Cookie()));
    }

    [Fact]
    public async Task RoomScanContinuesAfterOneFailureButKeepsTheOverallFailure()
    {
        int checks = 0;
        int joins = 0;
        var service = Service((method, arguments) => method switch
        {
            nameof(ILiveApi.GetAreaList) => Task.FromResult(new BiliApiResponse<GetArteaListResponse>
                { Code = 0, Data = new() { Data = [new() { Id = 1, Name = "synthetic" }] } }),
            nameof(ILiveApi.GetRoomListV3) => Task.FromResult(new BiliApiResponse<GetListResponse>
                { Code = 0, Data = new() { List = [Room(1), Room(2)] } }),
            nameof(ILiveApi.CheckTianXuan) => Task.FromResult(new BiliApiResponse<CheckTianXuanDto>
                { Code = ++checks == 1 ? -101 : 0, Data = Check() }),
            nameof(ILiveApi.Join) => Join(),
            _ => throw new InvalidOperationException(method),
        });
        Task<BiliApiResponse<JoinTianXuanResponse>> Join()
        {
            joins++;
            return Task.FromResult(new BiliApiResponse<JoinTianXuanResponse> { Code = 0 });
        }
        var failure = await Assert.ThrowsAsync<BiliBusinessException>(() => service.TianXuan(EnhancementTest.Cookie()));
        Assert.Equal(2, checks);
        Assert.Equal(1, joins);
        Assert.Contains("已确认参与 1 场", failure.Message);
    }

    [Theory]
    [InlineData("followings")]
    [InlineData("tags")]
    [InlineData("create")]
    [InlineData("invalid-id")]
    public async Task FailedGroupingPreconditionsCannotCreateOrMoveToAnInvalidGroup(string failure)
    {
        int creates = 0;
        int moves = 0;
        var api = EnhancementTest.Api<IApiApi>((method, arguments) =>
        {
            if (method == nameof(IApiApi.GetFollowings))
                return Task.FromResult(new BiliApiResponse<GetFollowingsResponse>
                {
                    Code = failure == "followings" ? -101 : 0,
                    Data = new() { Total = 1, List = [new() { Mid = 456, Uname = "synthetic" }] },
                });
            if (method == nameof(IApiApi.GetTags))
                return Task.FromResult(new BiliApiResponse<List<TagDto>> { Code = failure == "tags" ? -101 : 0, Data = [] });
            if (method == nameof(IApiApi.CreateTag))
            {
                creates++;
                return Task.FromResult(new BiliApiResponse<CreateTagResponse>
                    { Code = failure == "create" ? -101 : 0, Data = new() { Tagid = 0 } });
            }
            moves++;
            throw new InvalidOperationException(method);
        });
        var service = Service((method, arguments) => throw new InvalidOperationException(), api);
        typeof(LiveDomainService).GetField("_tianXuanFollowed", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(service, new List<ListItemDto> { Room(1) });
        await Assert.ThrowsAsync<BiliBusinessException>(() => service.GroupFollowing(EnhancementTest.Cookie()));
        Assert.Equal(failure is "create" or "invalid-id" ? 1 : 0, creates);
        Assert.Equal(0, moves);
    }

    private static LiveDomainService Service(Func<string, object?[], object?> handler, IApiApi? api = null) => new(
        NullLogger<LiveDomainService>.Instance, EnhancementTest.Api<ILiveApi>(handler), api!, null!,
        EnhancementTest.Options(new DailyTaskOptions()), EnhancementTest.Options(new LiveLotteryTaskOptions { AutoGroupFollowings = false }),
        EnhancementTest.Options(new LiveFansMedalTaskOptions()), EnhancementTest.Options(new SecurityOptions()),
        EnhancementTest.Options(new Silver2CoinTaskOptions { IsEnable = true }));

    private static CheckTianXuanDto Check() => new()
        { Id = 1, Award_name = "synthetic", Require_type = RequireType.None, Status = TianXuanStatus.Enable };

    private static ListItemDto Room(long roomId) => new()
    {
        Roomid = roomId, Uid = 456, Title = "synthetic", Uname = "synthetic", Parent_name = "synthetic",
        Pendant_info = JsonSerializer.SerializeToElement(new { top = new { pendent_id = 504 } }),
    };
}
