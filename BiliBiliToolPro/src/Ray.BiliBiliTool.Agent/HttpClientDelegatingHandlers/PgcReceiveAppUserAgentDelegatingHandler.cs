using Microsoft.Extensions.Options;
using Ray.BiliBiliTool.Config.Options;

namespace Ray.BiliBiliTool.Agent.HttpClientDelegatingHandlers;

/// <summary>
/// The VIP big point activity endpoints validate the client by User-Agent: with the
/// global web UA the receive endpoint rejects claims with 6007000 "请将客户端更新至最新版本",
/// while an app-style UA is accepted (verified against the live API on 2026-10-24).
/// The whole /pgc/activity/ family (receive, deliver/material/receive, deliver/task/complete)
/// is rewritten to the app UA; all other endpoints keep the global UA.
/// </summary>
public class PgcReceiveAppUserAgentDelegatingHandler(IOptionsMonitor<SecurityOptions> options)
    : DelegatingHandler
{
    private const string PgcActivityPath = "/pgc/activity/";

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken
    )
    {
        if (
            request.RequestUri is not null
            && request.RequestUri.AbsolutePath.StartsWith(PgcActivityPath, StringComparison.Ordinal)
        )
        {
            request.Headers.Remove("User-Agent");
            request.Headers.TryAddWithoutValidation(
                "User-Agent",
                options.CurrentValue.UserAgentApp
            );
        }

        return base.SendAsync(request, cancellationToken);
    }
}
