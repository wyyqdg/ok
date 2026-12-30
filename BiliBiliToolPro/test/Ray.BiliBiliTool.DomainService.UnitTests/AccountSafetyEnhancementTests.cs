using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Coin;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Daily;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Relation;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.UpInfo;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.VipBigPoint;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.NavApi;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain.Exceptions;
using Xunit;

namespace Ray.BiliBiliTool.DomainService.UnitTests;

public sealed class AccountSafetyEnhancementTests
{
    [Fact]
    public void IncompleteDailyOrCoinResponsesDoNotBecomeActionableDefaults()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<DailyTaskInfo>("{\"Watch\":false,\"Share\":false}"));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<DonatedCoinsForVideo>("{}"));
        Assert.Equal(0, JsonSerializer.Deserialize<DonatedCoinsForVideo>("{\"Multiply\":0}")!.Multiply);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DailyRewardRetryChecksBothBusinessCodeAndPayload(bool recovered)
    {
        var attempts = 0;
        var service = Account(EnhancementTest.Api<IApiApi>((method, _) =>
        {
            Assert.Equal(nameof(IApiApi.GetDailyTaskRewardInfoAsync), method);
            attempts++;
            return Task.FromResult(new BiliApiResponse<DailyTaskInfo>
            {
                Code = attempts == 1 || recovered ? 0 : -101,
                Data = attempts == 1 ? null : new() { Login = true },
            });
        }));
        var query = service.GetDailyTaskStatus(EnhancementTest.Cookie());
        if (recovered) Assert.True((await query).Login);
        else await Assert.ThrowsAsync<BiliBusinessException>(() => query);
        Assert.Equal(2, attempts);
    }

    [Theory]
    [InlineData(0, true, 444)]
    [InlineData(-101, true, 123)]
    [InlineData(0, false, 123)]
    public async Task LoginRejectsMismatchedAccountOrFailedStatus(int code, bool loggedIn, long accountId)
    {
        var navigation = EnhancementTest.Api<INavApi>((_, _) => Task.FromResult(new BiliApiResponse<UserInfo>
        {
            Code = code, Data = new() { Mid = accountId, IsLogin = loggedIn, Wbi_img = new() { img_url = "", sub_url = "" } },
        }));
        await Assert.ThrowsAsync<BiliBusinessException>(() => Account(null!, navigation: navigation).LoginByCookie(EnhancementTest.Cookie()));
    }

    [Theory]
    [InlineData("short")]
    [InlineData("duplicate")]
    [InlineData("rejected")]
    [InlineData("invalid-retain")]
    [InlineData("unknown-count")]
    public async Task InvalidGroupOrRetainListCannotPartiallyModifyRelations(string condition)
    {
        var writes = new List<long>();
        var service = Account(GroupApi(condition, writes), new()
        {
            Count = 3, GroupName = "fixture", RetainUids = condition == "invalid-retain" ? "20,invalid" : "20",
        });
        await Assert.ThrowsAsync<BiliBusinessException>(() => service.UnfollowBatched(EnhancementTest.Cookie()));
        Assert.Empty(writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreservesRetainedTargetsWithoutSubstitutionAndReportsUnconfirmedWrites(bool fail)
    {
        var writes = new List<long>();
        var service = Account(GroupApi(fail ? "write" : "normal", writes), new()
        {
            Count = 3, GroupName = "fixture", RetainUids = "020",
        });
        var execution = service.UnfollowBatched(EnhancementTest.Cookie());
        if (fail) await Assert.ThrowsAsync<BiliBusinessException>(() => execution);
        else await execution;
        Assert.Equal(new long[] { 21, 19 }, writes);
    }

    [Fact]
    public void VipOverviewOmitsPurchasesWithoutMutatingTheSourceTasks()
    {
        var overview = new VipBigPointCombine
        {
            point_info = new(50, 0, 0, 0),
            Task_info = new() { Modules = [
                new() { module_title = "付费组", common_task_item = [
                    new() { title = "付费项目", task_code = "tvodbuy" },
                    new() { title = "购买装扮", task_code = "another-code" },
                ] },
                new() { module_title = "日常组", common_task_item = [
                    new() { title = "浏览活动", task_code = "view", state = 3 },
                    new() { title = "付费项目", task_code = "vipmallbuy" },
                ] },
            ] },
        };
        var logger = new EnhancementLogger<VipBigPointCombine>();
        overview.LogFullInfo(logger);
        var log = string.Join(";", logger.Messages);
        Assert.Contains("日常组", log);
        Assert.Contains("浏览活动", log);
        Assert.DoesNotContain("付费", log);
        Assert.DoesNotContain("购买", log);
        Assert.Equal(2, overview.Task_info.Modules[1].common_task_item.Count);
    }

    private static AccountDomainService Account(IApiApi api, UnfollowBatchedTaskOptions? options = null, INavApi? navigation = null) =>
        new(NullLogger<AccountDomainService>.Instance, api, navigation!, EnhancementTest.Options(options ?? new()),
            EnhancementTest.Options(new DailyTaskOptions()));

    private static IApiApi GroupApi(string condition, List<long> writes) => EnhancementTest.Api<IApiApi>((method, arguments) =>
    {
        if (method == nameof(IApiApi.GetTags))
        {
            var tag = new TagDto { Name = "fixture", Tagid = 101 };
            if (condition != "unknown-count") tag.Count = 21;
            return Task.FromResult(new BiliApiResponse<List<TagDto>> { Code = 0, Data = [tag] });
        }
        if (method == nameof(IApiApi.GetFollowingsByTag))
        {
            var request = Assert.IsType<GetSpecialFollowingsRequest>(arguments[0]);
            var authors = Enumerable.Range(1, 21).Skip((request.Pn - 1) * request.Ps).Take(request.Ps)
                .Select(number => new UpInfo { Mid = number, Uname = "fixture" }).ToList();
            if (request.Pn == 1 && condition == "short") authors.RemoveAt(0);
            if (request.Pn == 1 && condition == "duplicate") authors[0].Mid = 21;
            return Task.FromResult(new BiliApiResponse<List<UpInfo>>
            {
                Code = request.Pn == 1 && condition == "rejected" ? -400 : 0, Data = authors,
            });
        }
        Assert.Equal(nameof(IApiApi.ModifyRelation), method);
        var change = Assert.IsType<ModifyRelationRequest>(arguments[0]);
        writes.Add(change.Fid);
        return Task.FromResult(new BiliApiResponse { Code = condition == "write" && change.Fid == 19 ? -400 : 0 });
    });
}
