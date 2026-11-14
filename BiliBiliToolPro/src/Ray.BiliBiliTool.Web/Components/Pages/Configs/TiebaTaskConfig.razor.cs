using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Options;
using Quartz;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Web.Jobs;

namespace Ray.BiliBiliTool.Web.Components.Pages.Configs;

public partial class TiebaTaskConfig : BaseConfigComponent<TiebaTaskOptions>
{
    [Inject]
    private IOptionsMonitor<TiebaTaskOptions> TiebaTaskOptionsMonitor { get; set; } = null!;

    protected override IOptionsMonitor<TiebaTaskOptions> OptionsMonitor => TiebaTaskOptionsMonitor;

    protected override JobKey GetJobKey() => TiebaJob.Key;
}
