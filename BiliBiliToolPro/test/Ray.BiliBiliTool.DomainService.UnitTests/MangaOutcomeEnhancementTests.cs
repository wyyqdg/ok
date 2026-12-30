using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.MangaApi;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.NavApi;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain.Exceptions;
using Ray.BiliBiliTool.Domain.Tasks;
using Refit;

namespace Ray.BiliBiliTool.DomainService.UnitTests;

public class MangaOutcomeEnhancementTests
{
    [Theory]
    [InlineData(-101)]
    [InlineData(-400)]
    [InlineData(null)]
    public async Task SignRejectionOrMissingResponseCannotBeReportedAsSuccess(int? code)
    {
        var service = Service((method, arguments) => Task.FromResult(code.HasValue ? new BiliApiResponse { Code = code.Value } : null!));
        await Assert.ThrowsAsync<BiliBusinessException>(() => service.MangaSign(EnhancementTest.Cookie()));
    }

    [Fact]
    public async Task NetworkFailureIsNotMisreportedAsAlreadySigned()
    {
        var service = Service((method, arguments) => Task.FromException<BiliApiResponse>(new HttpRequestException("synthetic network failure")));
        await Assert.ThrowsAsync<HttpRequestException>(() => service.MangaSign(EnhancementTest.Cookie()));
    }

    [Fact]
    public async Task CancelledSignRequestPropagatesCancellation()
    {
        var service = Service((method, arguments) => Task.FromException<BiliApiResponse>(new OperationCanceledException()));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.MangaSign(EnhancementTest.Cookie()));
    }

    [Theory]
    [InlineData("今日已签到")]
    [InlineData("clockin is duplicate")]
    public async Task ExplicitDuplicateResponseIsRecordedAsSkipped(string message)
    {
        using var steps = new TaskStepAccumulator();
        await Service((method, arguments) => Task.FromResult(new BiliApiResponse { Code = 1, Message = message }))
            .MangaSign(EnhancementTest.Cookie());
        Assert.Equal(TaskStepStatus.Skipped, Assert.Single(steps.Results).Status);
    }

    [Theory]
    [InlineData("{\"msg\":\"clockin is duplicate\"}", true)]
    [InlineData("{\"msg\":\"invalid platform\"}", false)]
    [InlineData("not-json", false)]
    public async Task Http400RequiresAnExplicitDuplicatePayloadBeforeItCanBeSkipped(string content, bool duplicate)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://manga.bilibili.com/synthetic");
        using var response = new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent(content) };
        var failure = await ApiException.Create(request, HttpMethod.Post, response, new RefitSettings());
        var service = Service((method, arguments) => Task.FromException<BiliApiResponse>(failure));
        using var steps = new TaskStepAccumulator();
        if (duplicate)
        {
            await service.MangaSign(EnhancementTest.Cookie());
            Assert.Equal(TaskStepStatus.Skipped, Assert.Single(steps.Results).Status);
        }
        else
        {
            await Assert.ThrowsAnyAsync<ApiException>(() => service.MangaSign(EnhancementTest.Cookie()));
            Assert.Empty(steps.Results);
        }
    }

    [Fact]
    public async Task UnconfiguredReadingIsSkippedWithoutCallingTheApi()
    {
        using var steps = new TaskStepAccumulator();
        await Service((method, arguments) => throw new InvalidOperationException(), new MangaTaskOptions { CustomComicId = 0, CustomEpId = 0 })
            .MangaRead(EnhancementTest.Cookie());
        Assert.Equal(TaskStepStatus.Skipped, Assert.Single(steps.Results).Status);
    }

    [Theory]
    [InlineData(-101)]
    [InlineData(null)]
    public async Task ReadingRejectionOrMissingResponseFails(int? code)
    {
        var service = Service((method, arguments) => Task.FromResult(code.HasValue ? new BiliApiResponse { Code = code.Value } : null!));
        await Assert.ThrowsAsync<BiliBusinessException>(() => service.MangaRead(EnhancementTest.Cookie()));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(-101, true)]
    public async Task RewardNeedsBothASuccessCodeAndValidData(int code, bool data)
    {
        var service = Service((method, arguments) => Task.FromResult(new BiliApiResponse<MangaVipRewardResponse>
        {
            Code = code, Data = data ? new() { Amount = 5 } : null,
        }));
        await Assert.ThrowsAsync<BiliBusinessException>(() => service.ReceiveMangaVipReward(1, Member(), EnhancementTest.Cookie()));
    }

    [Fact]
    public async Task SuccessfulSignReadAndRewardRemainCompatible()
    {
        var service = Service((method, arguments) => method == nameof(IMangaApi.ReceiveMangaVipReward)
            ? Task.FromResult(new BiliApiResponse<MangaVipRewardResponse> { Code = 0, Data = new() { Amount = 5 } })
            : Task.FromResult(new BiliApiResponse { Code = 0 }));
        await service.MangaSign(EnhancementTest.Cookie());
        await service.MangaRead(EnhancementTest.Cookie());
        await service.ReceiveMangaVipReward(1, Member(), EnhancementTest.Cookie());
    }

    private static MangaDomainService Service(Func<string, object?[], object?> handler, MangaTaskOptions? options = null) => new(
        NullLogger<MangaDomainService>.Instance, EnhancementTest.Api<IMangaApi>(handler),
        EnhancementTest.Options(options ?? new MangaTaskOptions { CustomComicId = 1, CustomEpId = 2 }),
        EnhancementTest.Options(new DailyTaskOptions()), EnhancementTest.Options(new VipPrivilegeOptions()));

    private static UserInfo Member() => new()
    {
        Mid = 123, VipStatus = VipStatus.Enable, VipType = VipType.Annual,
        Wbi_img = new() { img_url = "synthetic", sub_url = "synthetic" },
    };
}
