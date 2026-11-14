namespace Ray.BiliBiliTool.DomainService.Dtos.Tieba;

/// <summary>贴吧账号登录状态探测结果</summary>
public sealed class TiebaAccountProbe(bool success, string message)
{
    public bool Success { get; } = success;

    public string Message { get; } = message;
}

/// <summary>签到过程中的节奏控制参数</summary>
public sealed class TiebaCheckInOptions(
    int signIntervalMinMs = 1000,
    int signIntervalMaxMs = 2500,
    int restEveryCount = 10,
    int restMinMs = 3000,
    int restMaxMs = 8000
)
{
    public int SignIntervalMinMs { get; } = signIntervalMinMs;

    public int SignIntervalMaxMs { get; } = signIntervalMaxMs;

    public int RestEveryCount { get; } = restEveryCount;

    public int RestMinMs { get; } = restMinMs;

    public int RestMaxMs { get; } = restMaxMs;
}

/// <summary>单个贴吧的签到结果</summary>
public sealed class TiebaForumOutcome(string forumName, string status, string message)
{
    /// <summary>success / already / blocked / failed</summary>
    public string Status { get; } = status;

    public string ForumName { get; } = forumName;

    public string Message { get; } = message;
}

/// <summary>单个贴吧账号的签到结果</summary>
public sealed class TiebaAccountCheckInResult(
    int accountIndex,
    string accountName,
    bool loggedIn,
    string message,
    int total,
    int success,
    int alreadySigned,
    int blocked,
    int failed,
    IReadOnlyList<TiebaForumOutcome> outcomes
)
{
    public int AccountIndex { get; } = accountIndex;

    public string AccountName { get; } = accountName;

    public bool LoggedIn { get; } = loggedIn;

    public string Message { get; } = message;

    public int Total { get; } = total;

    public int Success { get; } = success;

    public int AlreadySigned { get; } = alreadySigned;

    public int Blocked { get; } = blocked;

    public int Failed { get; } = failed;

    public IReadOnlyList<TiebaForumOutcome> Outcomes { get; } = outcomes;

    /// <summary>至少有一个吧签到成功即视为该账号签到成功</summary>
    public bool IsSuccess => LoggedIn && (Success + AlreadySigned) > 0;
}

/// <summary>上游脚本快照</summary>
public sealed class TiebaUpstreamSnapshot(
    string repo,
    string branch,
    string file,
    string scriptSha256,
    string? commitSha,
    string? commitTitle,
    string? commitDate,
    string scriptContent,
    DateTimeOffset checkedAt
)
{
    public string Repo { get; } = repo;

    public string Branch { get; } = branch;

    public string File { get; } = file;

    public string ScriptSha256 { get; } = scriptSha256;

    public string? CommitSha { get; } = commitSha;

    public string? CommitTitle { get; } = commitTitle;

    public string? CommitDate { get; } = commitDate;

    public string ScriptContent { get; } = scriptContent;

    public DateTimeOffset CheckedAt { get; } = checkedAt;
}
