using Bunit;
using Bunit.TestDoubles;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Extensions;
using MudBlazor.Services;
using Ray.BiliBiliTool.Web.Components;
using Ray.BiliBiliTool.Web.Services;
using Ray.BiliBiliTool.Web.Services.Pages.Login;
using Xunit;

namespace Ray.BiliBiliTool.Web.ComponentTests;

public class RoutesTests : ComponentTestBase
{
    public RoutesTests()
    {
        Services.AddMudServices();
        Services.AddSingleton<IAppInfoProvider>(new FakeAppInfoProvider("test"));
        Services.AddSingleton<ILoginPageStateFactory>(new LoginPageStateFactory());
        JSInterop.Mode = JSRuntimeMode.Loose;
        this.AddAuthorization().SetNotAuthorized();
        SetRendererInfo(new RendererInfo("Server", true));
    }

    [Fact]
    public void RenderComponent_UnauthorizedAdmin_RedirectsToLoginWithReturnUrl()
    {
        var navigation = ((IServiceProvider)Services).GetRequiredService<NavigationManager>();
        navigation.NavigateTo("/Admin?tab=account");

        var cut = Render<Routes>();

        cut.WaitForAssertion(() =>
            navigation
                .Uri.Should()
                .Be(navigation.BaseUri + "login?returnUrl=%2FAdmin%3Ftab%3Daccount")
        );
        cut.Find("input[name=returnUrl]").GetAttribute("value").Should().Be("/Admin?tab=account");
        cut.Markup.Should().NotContain("app-sidebar");
    }

    [Fact]
    public void RenderComponent_LoginRoute_UsesDedicatedLayoutWithoutBusinessNavigation()
    {
        ((IServiceProvider)Services).GetRequiredService<NavigationManager>().NavigateTo("/login");

        var cut = Render<Routes>();

        cut.Markup.Should().Contain("app-login-shell");
        cut.Markup.Should().NotContain("app-sidebar");
        cut.Markup.Should().NotContain("退出登录");
    }

    [Fact]
    public void RenderComponent_LoginWithSavedDarkMode_UsesSavedPreference()
    {
        JSInterop.Setup<string>("localStorage.getItem", "bilitool-dark").SetResult("1");
        ((IServiceProvider)Services).GetRequiredService<NavigationManager>().NavigateTo("/login");

        var cut = Render<Routes>();

        cut.WaitForAssertion(() =>
            cut.FindComponent<MudThemeProvider>()
                .Instance.GetState(x => x.IsDarkMode)
                .Should()
                .BeTrue()
        );
    }

    [Theory]
    [InlineData("/Tieba?panel=settings")]
    [InlineData("/?panel=accounts")]
    [InlineData("/Configurations/DailyJobConfig")]
    public void ProtectedPanel_PreservesReturnAddressAndFocusesLogin(string path)
    {
        ((IServiceProvider)Services).GetRequiredService<NavigationManager>().NavigateTo(path);

        var page = Render<Routes>();

        page.Find("h1").TextContent.Should().Be("登录面板");
        page.Find("input[name=returnUrl]").GetAttribute("value").Should().Be(path);
        page.FindAll(".panel-dialog").Should().BeEmpty();
        JSInterop.Invocations.Select(invocation => invocation.Identifier)
            .Should().Contain("Blazor._internal.domWrapper.focusBySelector");
    }
}
