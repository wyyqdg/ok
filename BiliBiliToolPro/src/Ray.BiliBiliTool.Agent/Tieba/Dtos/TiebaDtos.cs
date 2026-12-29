namespace Ray.BiliBiliTool.Agent.Tieba.Dtos;

/// <summary>贴吧 tbs 校验结果</summary>
public sealed class TiebaTbsResult(bool isLoggedIn, string tbs, string message)
{
    public bool IsLoggedIn { get; } = isLoggedIn;

    /// <summary>签到所需的 tbs 令牌</summary>
    public string Tbs { get; } = tbs;

    public string Message { get; } = message;
}

/// <summary>关注的贴吧</summary>
public sealed class TiebaForum(string id, string name)
{
    public string Id { get; } = id;

    public string Name { get; } = name;
}

/// <summary>关注的贴吧列表（一页）</summary>
public sealed class TiebaForumListResult(
    IReadOnlyList<TiebaForum> forums,
    bool hasMore,
    string errorMessage,
    bool isSuccess = true
)
{
    public bool IsSuccess { get; } = isSuccess;

    public IReadOnlyList<TiebaForum> Forums { get; } = forums;

    public bool HasMore { get; } = hasMore;

    public string ErrorMessage { get; } = errorMessage;
}

/// <summary>单个贴吧的签到结果</summary>
public sealed class TiebaSignResult(string errorCode, string errorMessage, int? signRank)
{
    public string ErrorCode { get; } = errorCode;

    public string ErrorMessage { get; } = errorMessage;

    /// <summary>今日签到顺序（第几个签到）</summary>
    public int? SignRank { get; } = signRank;

    public bool IsSuccess => ErrorCode == "0";

    /// <summary>今日已签到</summary>
    public bool IsAlreadySigned => ErrorCode == "160002";

    /// <summary>吧名失效（吧已改名）或吧被屏蔽</summary>
    public bool IsBlocked => ErrorCode == "340006";
}

/// <summary>上游脚本快照</summary>
public sealed class TiebaUpstreamScript(string content, string sha256)
{
    public string Content { get; } = content;

    /// <summary>脚本内容的 SHA256（十六进制小写）</summary>
    public string Sha256 { get; } = sha256;
}

/// <summary>上游最新提交信息</summary>
public sealed class TiebaUpstreamCommit(string sha, string title, string updatedAt)
{
    public string Sha { get; } = sha;

    public string Title { get; } = title;

    public string UpdatedAt { get; } = updatedAt;
}
