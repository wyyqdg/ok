namespace Ray.BiliBiliTool.Config.Options;

/// <summary>
/// 贴吧签到任务配置
/// </summary>
public class TiebaTaskOptions : BaseConfigOptions
{
    public override string SectionName => "TiebaTaskConfig";

    /// <summary>上游脚本仓库（owner/repo）</summary>
    public string UpstreamRepo { get; set; } = "Sitoi/dailycheckin";

    /// <summary>上游分支</summary>
    public string UpstreamBranch { get; set; } = "main";

    /// <summary>上游脚本文件路径（相对仓库根目录）</summary>
    public string UpstreamFile { get; set; } = "dailycheckin/tieba/main.py";

    /// <summary>两次签到之间的随机间隔下限（毫秒）</summary>
    public int SignIntervalMinMs { get; set; } = 1000;

    /// <summary>两次签到之间的随机间隔上限（毫秒）</summary>
    public int SignIntervalMaxMs { get; set; } = 2500;

    /// <summary>每签到多少个吧休息一次</summary>
    public int RestEveryCount { get; set; } = 10;

    /// <summary>休息时间下限（毫秒）</summary>
    public int RestMinMs { get; set; } = 5000;

    /// <summary>休息时间上限（毫秒）</summary>
    public int RestMaxMs { get; set; } = 10000;

    public override Dictionary<string, string> ToConfigDictionary()
    {
        return MergeConfigDictionary(
            new Dictionary<string, string>
            {
                { $"{SectionName}:{nameof(UpstreamRepo)}", UpstreamRepo ?? "" },
                { $"{SectionName}:{nameof(UpstreamBranch)}", UpstreamBranch ?? "" },
                { $"{SectionName}:{nameof(UpstreamFile)}", UpstreamFile ?? "" },
                { $"{SectionName}:{nameof(SignIntervalMinMs)}", SignIntervalMinMs.ToString() },
                { $"{SectionName}:{nameof(SignIntervalMaxMs)}", SignIntervalMaxMs.ToString() },
                { $"{SectionName}:{nameof(RestEveryCount)}", RestEveryCount.ToString() },
                { $"{SectionName}:{nameof(RestMinMs)}", RestMinMs.ToString() },
                { $"{SectionName}:{nameof(RestMaxMs)}", RestMaxMs.ToString() },
            }
        );
    }
}
