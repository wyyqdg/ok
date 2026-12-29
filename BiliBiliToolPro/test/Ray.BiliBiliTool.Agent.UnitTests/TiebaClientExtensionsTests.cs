using System;
using System.Net.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Ray.BiliBiliTool.Agent.Tieba;
using Xunit;

namespace Ray.BiliBiliTool.Agent.UnitTests;

public class TiebaClientExtensionsTests
{
    [Fact]
    public void QrClient_DisablesSharedCookiesAndSensitiveRequestLogging()
    {
        using var provider = new ServiceCollection()
            .AddTiebaClients(new ConfigurationBuilder().Build())
            .BuildServiceProvider();
        using var client = provider.GetRequiredService<IHttpClientFactory>()
            .CreateClient(TiebaClientExtensions.QrLoginClientName);
        Assert.Equal(TimeSpan.FromSeconds(40), client.Timeout);
        Assert.Equal(1024 * 1024, client.MaxResponseContentBufferSize);
        var handler = provider.GetRequiredService<IHttpMessageHandlerFactory>()
            .CreateHandler(TiebaClientExtensions.QrLoginClientName);
        while (handler is DelegatingHandler delegating)
        {
            Assert.DoesNotContain("Logging", handler.GetType().Name);
            handler = Assert.IsAssignableFrom<HttpMessageHandler>(delegating.InnerHandler);
        }
        var primary = Assert.IsType<HttpClientHandler>(handler);
        Assert.False(primary.UseCookies);
        Assert.False(primary.AllowAutoRedirect);
        Assert.IsType<TiebaQrLoginSessionFactory>(provider.GetRequiredService<ITiebaQrLoginSessionFactory>());
    }

    [Fact]
    public void AddTiebaClients_NamedClientDisablesRedirectsAndSetsThirtySecondTimeout()
    {
        using var provider = new ServiceCollection()
            .AddTiebaClients(new ConfigurationBuilder().Build())
            .BuildServiceProvider();
        using var client = provider
            .GetRequiredService<IHttpClientFactory>()
            .CreateClient(TiebaClientExtensions.HttpClientName);

        Assert.Equal(TimeSpan.FromSeconds(30), client.Timeout);

        var handler = provider
            .GetRequiredService<IHttpMessageHandlerFactory>()
            .CreateHandler(TiebaClientExtensions.HttpClientName);
        while (handler is DelegatingHandler delegating)
            handler = Assert.IsAssignableFrom<HttpMessageHandler>(delegating.InnerHandler);

        var primary = Assert.IsType<HttpClientHandler>(handler);
        Assert.False(primary.AllowAutoRedirect);
        Assert.False(primary.UseCookies);
    }
}
