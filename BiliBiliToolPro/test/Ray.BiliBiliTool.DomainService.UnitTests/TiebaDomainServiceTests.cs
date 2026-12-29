using Microsoft.Extensions.Logging.Abstractions;
using Ray.BiliBiliTool.Agent.Tieba;
using Ray.BiliBiliTool.Agent.Tieba.Dtos;
using Ray.BiliBiliTool.DomainService;
using Ray.BiliBiliTool.DomainService.Dtos.Tieba;
using Xunit;

namespace Ray.BiliBiliTool.DomainService.UnitTests;

public class TiebaDomainServiceTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task IncompleteForumList_ReportsTheFailedPageWithoutSigningAPartialList(int failedPage)
    {
        var api = new FakeApi(page => page == failedPage
            ? new TiebaForumListResult([], false, "synthetic page failure", false)
            : new TiebaForumListResult([new TiebaForum("1", "fixture")], true, ""));
        var service = new TiebaDomainService(api, NullLogger<TiebaDomainService>.Instance);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CheckInAsync(0, "fixture", "BDUSS=synthetic", new TiebaCheckInOptions(0, 0, 0, 0, 0), CancellationToken.None));

        Assert.Contains($"第 {failedPage} 页失败", error.Message);
        Assert.Equal(failedPage, api.Pages.Count);
        Assert.Equal(0, api.SignCalls);
    }

    [Fact]
    public async Task CompleteForumList_SignsAllPages()
    {
        var api = new FakeApi(page => new TiebaForumListResult(
            [new TiebaForum(page.ToString(), $"fixture-{page}")], page == 1, ""));
        var service = new TiebaDomainService(api, NullLogger<TiebaDomainService>.Instance);

        var result = await service.CheckInAsync(0, "fixture", "BDUSS=synthetic", new TiebaCheckInOptions(0, 0, 0, 0, 0), CancellationToken.None);

        Assert.Equal(new[] { 1, 2 }, api.Pages);
        Assert.Equal(2, result.Total);
        Assert.Equal(2, result.Success);
        Assert.Equal(2, api.SignCalls);
    }

    private sealed class FakeApi(Func<int, TiebaForumListResult> getPage) : ITiebaApi
    {
        public List<int> Pages { get; } = [];
        public int SignCalls { get; private set; }
        public Task<TiebaTbsResult> GetTbsAsync(string cookie, CancellationToken cancellationToken) =>
            Task.FromResult(new TiebaTbsResult(true, "fixture", "fixture"));
        public Task<string> GetLoginUserNameAsync(string cookie, CancellationToken cancellationToken) =>
            Task.FromResult("fixture");
        public Task<TiebaForumListResult> GetFavoriteForumsAsync(string cookie, int pageNo, CancellationToken cancellationToken)
        {
            Pages.Add(pageNo);
            return Task.FromResult(getPage(pageNo));
        }
        public Task<TiebaSignResult> SignForumAsync(string cookie, string fid, string kw, string tbs, CancellationToken cancellationToken)
        {
            SignCalls++;
            return Task.FromResult(new TiebaSignResult("0", "", null));
        }
    }
}
