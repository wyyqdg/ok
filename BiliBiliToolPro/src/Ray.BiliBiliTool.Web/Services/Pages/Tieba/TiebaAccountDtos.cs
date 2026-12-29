namespace Ray.BiliBiliTool.Web.Services.Pages.Tieba;

/// <summary>贴吧账号</summary>
public sealed class TiebaAccountDto(int index, string name, string cookieStr)
{
    public int Index { get; } = index;

    public string Name { get; } = name;

    public string CookieStr { get; } = cookieStr;
}

/// <summary>贴吧账号检测结果</summary>
public sealed class TiebaAccountProbeResult(bool success, string message)
{
    public bool Success { get; } = success;

    public string Message { get; } = message;
}

/// <summary>上游脚本跟踪状态</summary>
public sealed class TiebaUpstreamState
{
    public string Repo { get; init; } = "";

    public string Branch { get; init; } = "";

    public string File { get; init; } = "";

    /// <summary>最近一次检查到的上游脚本 SHA256</summary>
    public string UpstreamSha256 { get; init; } = "";

    /// <summary>本地已同步副本的 SHA256</summary>
    public string LocalSha256 { get; init; } = "";

    public string? CommitSha { get; init; }

    public string? CommitTitle { get; init; }

    public string? CommitDate { get; init; }

    public string? LastCheckedAt { get; init; }

    public string? LocalScriptPath { get; init; }

    /// <summary>最近一次拉取到的上游脚本内容</summary>
    public string ScriptContent { get; init; } = "";

    public bool HasLocalVersion => !string.IsNullOrWhiteSpace(LocalSha256);

    public bool HasCheckedUpstream => !string.IsNullOrWhiteSpace(UpstreamSha256);

    /// <summary>远端版本已检查，但还没有保存本地参考副本。</summary>
    public bool NeedsSync => HasCheckedUpstream && !HasLocalVersion;

    public bool HasUpdate =>
        HasCheckedUpstream
        && HasLocalVersion
        && !string.Equals(UpstreamSha256, LocalSha256, StringComparison.OrdinalIgnoreCase);
}
