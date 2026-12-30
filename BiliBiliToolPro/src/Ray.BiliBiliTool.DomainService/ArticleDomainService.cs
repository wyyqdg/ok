using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ray.BiliBiliTool.Agent;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Article;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Interfaces;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Domain.Exceptions;
using Ray.BiliBiliTool.Domain.Tasks;
using Ray.BiliBiliTool.DomainService.Enhancements;
using Ray.BiliBiliTool.DomainService.Interfaces;

namespace Ray.BiliBiliTool.DomainService;

public class ArticleDomainService(
    IApiApi apiApi,
    ILogger<ArticleDomainService> logger,
    IOptionsMonitor<DailyTaskOptions> dailyTaskOptions,
    ICoinDomainService coinDomainService,
    IAccountApi accountApi
) : IArticleDomainService
{
    public async Task LikeArticle(long cvid, BiliCookie ck)
    {
        var response = await apiApi.LikeAsync(cvid, ck.BiliJct, ck.ToString());
        if (response?.Code != 0)
            throw new BiliBusinessException($"专栏点赞未确认（业务码 {response?.Code}）");
    }

    public Task<bool> AddCoinForArticles(BiliCookie ck) =>
        AddCoinForArticles(ck, new CoinDonationBudget(), CancellationToken.None);

    public async Task<bool> AddCoinForArticles(BiliCookie cookie, CoinDonationBudget budget,
        CancellationToken cancellationToken)
    {
        var options = dailyTaskOptions.CurrentValue;
        var authors = options.SupportUpIdList.Where(identifier => identifier > 0
            && identifier.ToString() != cookie.UserId).Distinct().ToArray();
        if (authors.Length == 0)
        {
            TaskStepAccumulator.Record("专栏投币", TaskStepStatus.Skipped, "无可用的配置 UP，转入视频选源");
            return false;
        }
        int requested = await budget.RefreshAsync(options, coinDomainService, cookie, logger, cancellationToken);
        if (requested == 0) return true;
        var counts = new Dictionary<long, int>();
        var visited = new HashSet<long>();
        Random.Shared.Shuffle(authors);
        for (var attempt = 0; attempt < 10 && budget.Remaining > 0; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            long author = authors[attempt % authors.Length];
            if (!counts.TryGetValue(author, out var count))
            {
                var metadata = await SearchAsync(new() { mid = author }, cancellationToken);
                counts[author] = count = metadata.Count;
            }
            if (count <= 0) continue;
            var page = await SearchAsync(new() { mid = author, ps = 1, pn = Random.Shared.Next(count) + 1 },
                cancellationToken);
            var article = page.Articles?.FirstOrDefault();
            if (article is null || article.Id <= 0)
                throw new BiliBusinessException("专栏分页缺失，未取得有效文章");
            if (!visited.Add(article.Id)) continue;
            var detail = await apiApi.SearchArticleInfoAsync(article.Id, cookie.ToString()).WaitAsync(cancellationToken);
            if (detail?.Code != 0 || detail.Data is null || detail.Data.Coin < 0
                || detail.Data.Mid > 0 && detail.Data.Mid != author)
                throw new BiliBusinessException($"专栏投币状态无法确认（业务码 {detail?.Code}）");
            if (detail.Data.Coin > 0) continue;
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (!await AddCoinForArticle(article.Id, author, cookie))
                {
                    TaskStepAccumulator.Record("专栏投币", TaskStepStatus.Failed, "接口拒绝本次投币");
                    return false;
                }
            }
            catch
            {
                budget.Stop();
                throw;
            }
            budget.Confirm();
            cancellationToken.ThrowIfCancellationRequested();
            if (options.SelectLike)
            {
                try
                {
                    await LikeArticle(article.Id, cookie);
                    TaskStepAccumulator.Record("专栏点赞", TaskStepStatus.Succeeded);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception exception)
                {
                    TaskStepAccumulator.Record("专栏点赞", TaskStepStatus.Failed,
                        TaskStepAccumulator.DescribeException(exception));
                }
            }
        }
        var succeeded = requested - budget.Remaining;
        TaskStepAccumulator.Record("专栏投币", succeeded == 0 ? TaskStepStatus.Skipped : TaskStepStatus.Succeeded,
            $"已确认 {succeeded} 次，剩余视频投币预算 {budget.Remaining}");
        return budget.Remaining == 0;
    }

    public async Task<bool> AddCoinForArticle(long cvid, long mid, BiliCookie ck)
    {
        var result = await apiApi.AddCoinForArticleAsync(new AddCoinForArticleRequest(cvid, mid, ck.BiliJct),
            ck.ToString(), $"https://www.bilibili.com/read/cv{cvid}/");
        if (result is null || result.Code == int.MinValue)
            throw new BiliBusinessException("专栏投币结果未知，停止本轮投币，请核对余额");
        if (result.Code != 0)
            logger.LogWarning("专栏投币被拒绝（业务码 {code}）", result.Code);
        return result.Code == 0;
    }

    private async Task<SearchUpArticlesResponse> SearchAsync(SearchArticlesByUpIdDto request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var response = await apiApi.SearchUpArticlesByUpIdAsync(request).WaitAsync(cancellationToken);
        if (response?.Code != 0 || response.Data is null || response.Data.Count < 0)
            throw new BiliBusinessException($"查询专栏失败（业务码 {response?.Code}）");
        return response.Data;
    }
}
