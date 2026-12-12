using System.Reflection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.VipBigPoint;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.VipBigPoint.ThreeDaysSign;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.DomainService;
using Ray.BiliBiliTool.DomainService.Interfaces;

namespace Ray.BiliBiliTool.DomainService.UnitTests;

/// <summary>
/// sign2 answers 6007000 while the score is already granted; the status endpoint is the
/// authority, and it can lag behind the sign call for a few seconds.
/// </summary>
public sealed class VipBigPointFalseFailureTests
{
    private static readonly BiliCookie Cookie = new(
        new Dictionary<string, string>
        {
            ["DedeUserID"] = "123",
            ["SESSDATA"] = "synthetic",
            ["bili_jct"] = "synthetic",
        }
    );

    [Fact]
    public async Task Sign_ErrorResponseButStatusSigned_DoesNotThrow()
    {
        var signStatusCalls = 0;
        var sign2Calls = 0;

        var api = Proxy.Create<IApiApi>(
            (name, _) =>
            {
                switch (name)
                {
                    case nameof(IApiApi.GetThreeDaySignAsync):
                        signStatusCalls++;
                        return Task.FromResult(
                            new BiliApiResponse<ThreeDaySignResponse>
                            {
                                Code = 0,
                                Data = SignResponse(signed: signStatusCalls > 1),
                            }
                        );
                    case nameof(IApiApi.Sign2Async):
                        sign2Calls++;
                        return Task.FromResult(
                            new BiliApiResponse<Sign2Response>
                            {
                                Code = 6007000,
                                Message = "签到失败，请刷新重试",
                            }
                        );
                    default:
                        throw new NotSupportedException(name);
                }
            }
        );

        var service = CreateService(api);

        await service.SignAsync(Cookie);

        Assert.Equal(1, sign2Calls);
        Assert.True(signStatusCalls >= 2);
    }

    [Fact]
    public async Task Sign_ErrorResponseAndStillUnsigned_ThrowsBusinessException()
    {
        var api = Proxy.Create<IApiApi>(
            (name, _) =>
            {
                switch (name)
                {
                    case nameof(IApiApi.GetThreeDaySignAsync):
                        return Task.FromResult(
                            new BiliApiResponse<ThreeDaySignResponse>
                            {
                                Code = 0,
                                Data = SignResponse(signed: false),
                            }
                        );
                    case nameof(IApiApi.Sign2Async):
                        return Task.FromResult(
                            new BiliApiResponse<Sign2Response>
                            {
                                Code = 6007000,
                                Message = "签到失败，请刷新重试",
                            }
                        );
                    default:
                        throw new NotSupportedException(name);
                }
            }
        );

        var service = CreateService(api);

        await Assert.ThrowsAsync<Ray.BiliBiliTool.Domain.Exceptions.BiliBusinessException>(() =>
            service.SignAsync(Cookie)
        );
    }

    [Fact]
    public async Task Confirm_StateLaggingThenCompleted_DoesNotReportFailure()
    {
        var combineCalls = 0;
        var api = Proxy.Create<IApiApi>(
            (name, _) =>
            {
                if (name != nameof(IApiApi.GetCombineAsync))
                    throw new NotSupportedException(name);

                combineCalls++;
                return Task.FromResult(
                    new BiliApiResponse<VipBigPointCombine>
                    {
                        Code = 0,
                        Data = Combine(state: combineCalls >= 2 ? 3 : 2),
                    }
                );
            }
        );

        var service = CreateService(api);
        var completeCalls = 0;

        await service.ReceiveAndCompleteAsync(
            Combine(state: 2),
            "日常任务",
            "animatetab",
            Cookie,
            (_, _) =>
            {
                completeCalls++;
                return Task.FromResult(true);
            }
        );

        Assert.Equal(1, completeCalls);
        Assert.Equal(2, combineCalls);
    }

    private static VipBigPointDomainService CreateService(IApiApi api) =>
        new(
            NullLogger<VipBigPointDomainService>.Instance,
            new StaticOptionsMonitor<VipBigPointOptions>(new VipBigPointOptions()),
            showApi: null!,
            api,
            accountDomainService: null!,
            videoDomainService: null!
        );

    private static ThreeDaySignResponse SignResponse(bool signed) =>
        new()
        {
            big_point = new BigPointDto(4070, 0, 0, 0),
            three_day_sign = new ThreeDaySignDto(
                previous_vip_status: 1,
                vip_status: 1,
                day: 1,
                signed: signed,
                count: 1,
                has_coupon: false,
                countdown: 0,
                score: 5,
                vip_score: 0,
                explain: string.Empty,
                exp_value: 0,
                received_coupon: false,
                duration: 7
            ),
        };

    private static VipBigPointCombine Combine(int state) =>
        new()
        {
            point_info = new PointInfo(4070, 0, 0, 0),
            Task_info = new TaskInfo
            {
                Modules =
                [
                    new ModuleItem
                    {
                        module_title = "日常任务",
                        common_task_item =
                        [
                            new CommonTaskItem
                            {
                                title = "浏览追番频道",
                                task_code = "animatetab",
                                state = state,
                                complete_times = state == 3 ? 1 : 0,
                            },
                        ],
                    },
                ],
            },
        };

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;

        public T Get(string? name) => value;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    public class Proxy : DispatchProxy
    {
        public Func<string, object?[], object> Handler { get; set; } = null!;

        protected override object Invoke(MethodInfo? method, object?[]? args) =>
            Handler(method!.Name, args!);

        public static T Create<T>(Func<string, object?[], object> handler)
            where T : class
        {
            var value = Create<T, Proxy>();
            var proxy = (Proxy)(object)value;
            proxy.Handler = handler;
            return value;
        }
    }
}
