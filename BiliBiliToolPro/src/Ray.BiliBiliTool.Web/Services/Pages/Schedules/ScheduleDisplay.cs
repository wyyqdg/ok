using BlazingQuartz;
using BlazingQuartz.Core.Models;
using Ray.BiliBiliTool.Web.Jobs;

namespace Ray.BiliBiliTool.Web.Services.Pages.Schedules;

public sealed record ScheduleDisplay(string Name, string? Url = null, string? Scope = null, string LinkText = "任务设置")
{
    public static ScheduleDisplay For(string? name)
    {
        var task = TaskCatalog.All.FirstOrDefault(definition => definition.JobName == name);
        if (task is not null)
        {
            var url = TaskHelpCatalog.ConfigurationUrl(task.TaskKey);
            var scope = name switch
            {
                nameof(VipBigPointJob) => "整组：签到、福利、浏览和观看剧集",
                nameof(DailyJob) => "登录、观看视频、分享、投币和大会员福利",
                _ => null,
            };
            return new(task.DisplayName, url, scope);
        }
        return name switch
        {
            nameof(VipPrivilegeJob) => new("大会员福利", TaskHelpCatalog.ConfigurationUrl("VipPrivilegeTaskAppService"),
                "领取 B 币券等权益，不是积分任务"),
            nameof(TiebaJob) => new("贴吧签到", "/Configurations/TiebaTaskConfig"),
            nameof(AutoRecoverJob) => new("自动补做", "/Today", "检查已到期的漏做项", "补做设置"),
            nameof(LoginJob) => new("B 站登录", "/BiliAccount", LinkText: "账号管理"),
            nameof(TestBiliJob) => new("B 站登录状态检测", "/BiliAccount", "检查账号 Cookie 是否有效", "账号管理"),
            _ => new(string.IsNullOrWhiteSpace(name) ? "未知任务" : name),
        };
    }

    public static string Plan(ScheduleModel model)
    {
        if (model.JobStatus is JobStatus.NoTrigger or JobStatus.NoSchedule) return "未安排";
        var detail = model.TriggerDetail;
        if (!string.IsNullOrWhiteSpace(detail?.CronExpression))
            return TaskSchedulePlan.TryParse(detail.CronExpression, out var plan)
                ? plan.Summary : $"自定义：{detail.CronExpression}";
        if (model.TriggerType == TriggerType.Simple && detail is not null)
        {
            if (!detail.RepeatForever && detail.RepeatCount == 0) return "单次执行";
            var unit = detail.TriggerIntervalUnit switch
            {
                IntervalUnit.Hour => "小时",
                IntervalUnit.Minute => "分钟",
                IntervalUnit.Second => "秒",
                _ => null,
            };
            if (unit is not null) return $"每隔 {detail.TriggerInterval} {unit}";
        }
        return model.TriggerDescription ?? "自定义计划";
    }

    public static string Time(ScheduleModel model, DateTimeOffset? instant) => instant is null
        ? "—"
        : TimeZoneInfo.ConvertTime(instant.Value, Zone(model)).ToString("yyyy-MM-dd HH:mm:ss");

    public static TimeZoneInfo Zone(ScheduleModel model) => model.TriggerType == TriggerType.Cron
        ? model.TriggerDetail?.InTimeZone ?? TimeZoneInfo.Local : TimeZoneInfo.Local;

    public static string Status(JobStatus status) => status switch
    {
        JobStatus.Running => "运行中",
        JobStatus.Idle => "待执行",
        JobStatus.Paused => "已暂停",
        JobStatus.NoTrigger => "未设计划",
        JobStatus.NoSchedule => "已结束",
        JobStatus.Error => "调度异常",
        _ => "未知",
    };
}
