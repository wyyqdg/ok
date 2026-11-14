namespace Ray.BiliBiliTool.Application.Contracts.Tieba;

/// <summary>单个贴吧的签到结果</summary>
public sealed record TiebaForumRunResult(string ForumName, string Status, string Message);

/// <summary>单个贴吧账号的签到结果</summary>
public sealed record TiebaAccountRunResult(
    int AccountIndex,
    string AccountName,
    bool LoggedIn,
    string Message,
    int Total,
    int Success,
    int AlreadySigned,
    int Blocked,
    int Failed,
    IReadOnlyList<TiebaForumRunResult> Details
);

/// <summary>一次贴吧签到的汇总结果</summary>
public sealed record TiebaRunSummary(
    IReadOnlyList<TiebaAccountRunResult> Accounts,
    bool Success,
    string Message
);
