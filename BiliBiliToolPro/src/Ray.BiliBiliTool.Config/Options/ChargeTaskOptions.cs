using System.ComponentModel.DataAnnotations;
using System.Globalization;

namespace Ray.BiliBiliTool.Config.Options;

public class ChargeTaskOptions : BaseConfigOptions, IValidatableObject
{
    public ChargeTaskOptions() => IsEnable = false;

    public override string SectionName => "ChargeTaskConfig";

    /// <summary>
    /// 充电Up主Id
    /// </summary>
    public string? AutoChargeUpId { get; set; }

    public bool OnlyAtMonthEnd { get; set; }
    public string BusinessTimeZoneId { get; set; } = "Asia/Shanghai";
    public string? ChargeComment { get; set; }

    public string GetChargeComment() => string.IsNullOrWhiteSpace(ChargeComment)
        ? DefaultComments[Random.Shared.Next(DefaultComments.Count)] : ChargeComment;

    public TimeZoneInfo? GetScheduleTimeZone()
    {
        if (!OnlyAtMonthEnd) return TimeZoneInfo.Local;
        return !string.IsNullOrWhiteSpace(BusinessTimeZoneId)
            && TimeZoneInfo.TryFindSystemTimeZoneById(BusinessTimeZoneId.Trim(), out var zone) ? zone : null;
    }

    private static readonly List<string> DefaultComments =
    [
        "棒",
        "棒唉",
        "棒耶",
        "加油~",
        "UP加油!",
        "支持~",
        "支持支持！",
        "催更啦",
        "顶顶",
        "留下脚印~",
        "干杯",
        "bilibili干杯",
        "o(*￣▽￣*)o",
        "(｡･∀･)ﾉﾞ嗨",
        "(●ˇ∀ˇ●)",
        "( •̀ ω •́ )y",
        "(ง •_•)ง",
        ">.<",
        "^_~",
    ];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (IsEnable && OnlyAtMonthEnd)
        {
            if (GetScheduleTimeZone() is null)
                yield return new ValidationResult("无法识别此时区，请填写有效的时区，例如 Asia/Shanghai", [nameof(BusinessTimeZoneId)]);
            var fields = Cron?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields is not [_, _, _, "L", "*", "?"])
                yield return new ValidationResult("月末保护要求执行周期为每月，日期为最后一天", [nameof(Cron)]);
        }
        if (IsEnable && (!long.TryParse(AutoChargeUpId?.Trim(), NumberStyles.None,
                CultureInfo.InvariantCulture, out var target) || target <= 0))
            yield return new ValidationResult("启用充电前必须明确填写接收充电的 UP 主 UID（正整数）", [nameof(AutoChargeUpId)]);
    }

    public override Dictionary<string, string> ToConfigDictionary()
    {
        Validator.ValidateObject(this, new ValidationContext(this), true);
        return MergeConfigDictionary(
            new Dictionary<string, string>
            {
                { $"{SectionName}:{nameof(AutoChargeUpId)}", AutoChargeUpId ?? "" },
                { $"{SectionName}:{nameof(ChargeComment)}", ChargeComment ?? "" },
                { $"{SectionName}:{nameof(OnlyAtMonthEnd)}", OnlyAtMonthEnd.ToString().ToLowerInvariant() },
                { $"{SectionName}:{nameof(BusinessTimeZoneId)}", BusinessTimeZoneId?.Trim() ?? "" },
            }
        );
    }
}
