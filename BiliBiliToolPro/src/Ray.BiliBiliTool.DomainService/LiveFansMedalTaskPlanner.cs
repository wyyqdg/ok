using System.Globalization;
using System.Text.RegularExpressions;
using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.LiveApi;

namespace Ray.BiliBiliTool.DomainService;

public record LiveFansMedalPlan(int Remaining, int RoundSize);

internal sealed class UnsupportedMedalTaskException(FansMedalTaskInfo task, string reason)
    : InvalidOperationException(reason)
{
    public FansMedalTaskInfo TaskInfo { get; } = task;
}

public static class LiveFansMedalTaskPlanner
{
    private static readonly Regex Number = new(
        @"\d+(?:\.\d+)?",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1)
    );
    private static readonly Regex Progress = new(
        @"(\d+(?:\.\d+)?)\s*/\s*(\d+(?:\.\d+)?)",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1)
    );

    public static LiveFansMedalPlan Plan(ActivatedMedalResponse data, string action)
    {
        var task = data.Task_info.FirstOrDefault(item => item.Jump_type == action);
        if (task is null || task.Is_done || (data.Is_lighted && data.Reach_free_intimacy_limit))
            return new(0, 0);

        var title = task.Title?.Trim() ?? "";
        var quantity = Number.Match(title);
        var progress = Progress.Match(task.Sub_title ?? "");
        int round;
        if (quantity.Success)
        {
            if (!decimal.TryParse(quantity.Value, CultureInfo.InvariantCulture, out var size)
                || size is <= 0 or > 1440)
                throw new UnsupportedMedalTaskException(task, "粉丝牌任务数量超出支持范围");
            round = checked((int)decimal.Ceiling(size * (action == "watchLive" ? 60 : 1)));
        }
        else if (progress.Success && IsUnitTask(action, title))
        {
            round = 1;
        }
        else
        {
            throw new UnsupportedMedalTaskException(task, "无法读取粉丝牌任务要求");
        }

        if (!progress.Success)
        {
            if (!data.Is_lighted)
                return new(round, round);
            throw new UnsupportedMedalTaskException(task, "无法读取粉丝牌每日任务进度");
        }

        var style = quantity.Success ? NumberStyles.AllowDecimalPoint : NumberStyles.None;
        if (!decimal.TryParse(progress.Groups[1].Value, style, CultureInfo.InvariantCulture, out var current)
            || !decimal.TryParse(progress.Groups[2].Value, style, CultureInfo.InvariantCulture, out var limit)
            || limit is <= 0 or > 1000)
            throw new UnsupportedMedalTaskException(task, "粉丝牌任务进度超出支持范围");
        return new(checked((int)decimal.Ceiling(Math.Max(0, limit - current) * round)), round);
    }

    private static bool IsUnitTask(string action, string title) => action switch
    {
        "sendDanmu" => title is "发弹幕" or "发送弹幕",
        "like" => title == "点赞",
        "watchLive" => false,
        _ => title == "投喂粉丝灯牌",
    };
}
