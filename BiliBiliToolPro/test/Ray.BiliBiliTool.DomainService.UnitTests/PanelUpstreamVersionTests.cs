using Microsoft.Extensions.Logging.Abstractions;
using Ray.BiliBiliTool.Agent.GitHub;
using Ray.BiliBiliTool.Agent.GitHub.Dtos;
using Ray.BiliBiliTool.DomainService;

namespace Ray.BiliBiliTool.DomainService.UnitTests;

public sealed class PanelUpstreamVersionTests
{
    private const string UpstreamSha = "b7fa477e547f82fd29ef5671da6ec74ffec3df65";

    [Theory]
    [InlineData("b7fa477.signfix2", "b7fa477")]
    [InlineData("b7fa477", "b7fa477")]
    [InlineData("B7FA477.signfix2", "B7FA477")]
    [InlineData(" b7fa477.signfix2 ", "b7fa477")]
    [InlineData(UpstreamSha, UpstreamSha)]
    [InlineData(UpstreamSha + ".signfix2", UpstreamSha)]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData(" ", "")]
    [InlineData("signfix2", "")]
    [InlineData("b7fa47", "")]
    [InlineData("b7fa47g.signfix2", "")]
    [InlineData(".signfix2", "")]
    [InlineData(UpstreamSha + "0", "")]
    public void ReadCommitSha_SeparatesBuildLabelAndValidatesSha(string? commit, string expected)
    {
        Assert.Equal(expected, PanelUpstreamDomainService.ReadCommitSha(commit));
    }

    [Theory]
    [InlineData("b7fa477.signfix2", false)]
    [InlineData("b7fa477", false)]
    [InlineData("B7FA477.signfix2", false)]
    [InlineData(UpstreamSha, false)]
    [InlineData("4ab02ce.signfix2", true)]
    public async Task CheckAsync_UsesBaseShaAndPreservesBuildLabel(
        string localCommit,
        bool expectedHasUpdate
    )
    {
        var service = new PanelUpstreamDomainService(
            new StubGitHubClient(),
            NullLogger<PanelUpstreamDomainService>.Instance
        );

        var state = await service.CheckAsync("0.0.0-dev", localCommit);

        Assert.Equal(expectedHasUpdate, state.HasUpdate);
        Assert.Equal("0.0.0-dev", state.LocalVersion);
        Assert.Equal(localCommit, state.LocalCommit);
        Assert.Equal(UpstreamSha, state.UpstreamCommitSha);
    }

    private sealed class StubGitHubClient : IGitHubClient
    {
        public Task<GitHubCommit?> GetLatestCommitAsync(
            string repo,
            string branch,
            CancellationToken cancellationToken
        ) => Task.FromResult<GitHubCommit?>(new(UpstreamSha, "Latest commit", ""));

        public Task<GitHubRelease?> GetLatestReleaseAsync(
            string repo,
            CancellationToken cancellationToken
        ) => Task.FromResult<GitHubRelease?>(null);
    }
}
