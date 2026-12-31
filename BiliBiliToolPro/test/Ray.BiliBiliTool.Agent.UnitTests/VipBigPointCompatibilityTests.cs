using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.VipBigPoint;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Refit;
using Xunit;

namespace Ray.BiliBiliTool.Agent.UnitTests;

public class VipBigPointCompatibilityTests
{
    [Theory]
    [InlineData("", -1, -1)]
    [InlineData(",\"state\":0", 0, -1)]
    [InlineData(",\"complete_times\":0", -1, 0)]
    [InlineData(",\"state\":0,\"complete_times\":0", 0, 0)]
    public void MissingEpisodeProgressIsDifferentFromAnExplicitZero(string fields, int state, int count)
    {
        var task = JsonSerializer.Deserialize<CommonTaskItem>(
            "{\"title\":\"观看剧集\",\"task_code\":\"ogvwatchnew\"" + fields + "}");
        Assert.NotNull(task);
        Assert.Equal(state, task.state);
        Assert.Equal(count, task.complete_times);
    }

    [Theory]
    [InlineData("")]
    [InlineData(",\"sing_task_item\":null")]
    [InlineData(",\"sing_task_item\":{\"count\":3,\"base_score\":5,\"histories\":[]}")]
    public async Task Combine_ParsesWithMissingNullOrLegacySignMetadata(string signProperty)
    {
        var json = """
            {"code":0,"data":{"point_info":{"point":4835},"task_info":{"modules":[
              {"module_title":"日常任务","common_task_item":[
                {"title":"观看剧集","task_code":"ogvwatchnew","state":3,"complete_times":1}
              ]}
            ]$SIGN$}}}
            """.Replace("$SIGN$", signProperty, StringComparison.Ordinal);
        using var handler = new ResponseHandler(json);
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://api.bilibili.com") };
        var api = RestService.For<IApiApi>(client);

        var response = await api.GetCombineAsync(new GetCombineRequest { buvid = "fixture", csrf = "fixture" }, "fixture");

        Assert.Equal(0, response.Code);
        Assert.NotNull(response.Data);
        Assert.Equal(4835, response.Data.point_info.point);
        var module = Assert.Single(response.Data.Task_info.Modules);
        var task = Assert.Single(module.common_task_item);
        Assert.Equal("ogvwatchnew", task.task_code);
        Assert.Equal(3, task.state);
        Assert.Equal(1, task.complete_times);
    }

    [Theory]
    [InlineData("""{"code":0,"data":{"point_info":{"point":4835}}}""")]
    [InlineData("""{"code":0,"data":{"task_info":{"modules":[]}}}""")]
    [InlineData("""{"code":0,"data":{"point_info":{"point":4835},"task_info":{"modules":[{"common_task_item":[]}]}}}""")]
    [InlineData("""{"code":0,"data":{"point_info":{"point":4835},"task_info":{"modules":[{"module_title":"日常任务","common_task_item":[{"title":"观看剧集"}]}]}}}""")]
    public async Task Combine_StillRejectsMissingRequiredTaskOrPointMetadata(string json)
    {
        using var handler = new ResponseHandler(json);
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://api.bilibili.com") };
        var api = RestService.For<IApiApi>(client);

        var error = await Assert.ThrowsAsync<ApiException>(() => api.GetCombineAsync(new GetCombineRequest { buvid = "fixture", csrf = "fixture" }, "fixture"));

        Assert.IsType<JsonException>(error.InnerException);
    }

    [Fact]
    public async Task Combine_PreservesLoginErrorsInsteadOfReportingMissingLegacyMetadata()
    {
        using var handler = new ResponseHandler("""{"code":-101,"message":"账号未登录"}""");
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://api.bilibili.com") };
        var api = RestService.For<IApiApi>(client);

        var response = await api.GetCombineAsync(new GetCombineRequest { buvid = "fixture", csrf = "fixture" }, "fixture");

        Assert.Equal(-101, response.Code);
        Assert.Equal("账号未登录", response.Message);
        Assert.Null(response.Data);
    }

    private sealed class ResponseHandler(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/x/vip_point/task/combine", request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
        }
    }
}
