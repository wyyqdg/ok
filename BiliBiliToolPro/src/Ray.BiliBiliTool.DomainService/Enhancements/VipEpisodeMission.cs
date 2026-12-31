using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.VipBigPoint;

namespace Ray.BiliBiliTool.DomainService.Enhancements;

public enum VipEpisodeProgress
{
    Unknown,
    NotIssued,
    Incomplete,
    Completed,
}

public static class VipEpisodeMission
{
    public const string Code = "ogvwatchnew";
    public const string StepName = "日常6：观看剧集";
    public const string Module = "日常任务";

    public static CommonTaskItem? Find(VipBigPointCombine snapshot) =>
        snapshot.Task_info?.Modules?.FirstOrDefault(module => module.module_title == Module)?
            .common_task_item?.FirstOrDefault(task => task.task_code == Code);

    public static VipEpisodeProgress Inspect(VipBigPointCombine snapshot) => Find(snapshot) switch
    {
        null => VipEpisodeProgress.NotIssued,
        { state: 3, complete_times: >= 1 } => VipEpisodeProgress.Completed,
        { state: 0 or 1 or 2, complete_times: 0 } => VipEpisodeProgress.Incomplete,
        _ => VipEpisodeProgress.Unknown,
    };
}
