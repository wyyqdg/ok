using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Ray.BiliBiliTool.Web.Components.Comps;
using Xunit;

namespace Ray.BiliBiliTool.Web.ComponentTests;

public class PageHeroTests : ComponentTestBase
{
    public PageHeroTests()
    {
        Services.AddMudServices();
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [Theory]
    [InlineData(false, "B 站任务", "/", "任务设置")]
    [InlineData(true, "贴吧签到", "/Tieba", "签到设置")]
    public void Header_HasOneHeadingAndActionsForTheCurrentPlatform(
        bool isTieba, string title, string path, string settings
    )
    {
        var header = Render<PageHero>(parameters => parameters
            .Add(hero => hero.IsTieba, isTieba)
            .Add(hero => hero.Title, title)
            .Add(hero => hero.Description, "页面说明")
        );

        header.FindAll("h1").Single().TextContent.Should().Be(title);
        header.Find(".panel-header p").TextContent.Should().Be("页面说明");
        header.FindAll("a").Should().HaveCount(2);
        header.Find($"a[href='{path}?panel=settings']").TextContent.Should().Contain(settings);
        header.Find($"a[href='{path}?panel=schedules']").TextContent.Should().Contain("计划与日志");
    }
}
