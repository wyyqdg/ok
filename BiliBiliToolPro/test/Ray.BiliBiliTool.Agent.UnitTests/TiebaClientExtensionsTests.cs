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
