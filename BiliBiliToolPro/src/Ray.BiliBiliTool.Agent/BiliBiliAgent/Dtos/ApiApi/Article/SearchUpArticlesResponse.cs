namespace Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Article;

public class SearchUpArticlesResponse
{
    public List<ArticleInfo> Articles { get; set; } = [];
    public int Count { get; set; } = -1;
}

public class ArticleInfo
{
    public long Id { get; set; }

    public required string Title { get; set; }
}
