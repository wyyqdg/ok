using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Options;
using System.Text.Json;
using Quartz;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Web.Jobs;

namespace Ray.BiliBiliTool.Web.Components.Pages.Configs;

public partial class TiebaTaskConfig : BaseConfigComponent<TiebaTaskOptions>
{
    private bool _referenceExpanded;

    [Inject]
    private IOptionsMonitor<TiebaTaskOptions> TiebaTaskOptionsMonitor { get; set; } = null!;

    protected override IOptionsMonitor<TiebaTaskOptions> OptionsMonitor => TiebaTaskOptionsMonitor;

    protected override JobKey GetJobKey() => TiebaJob.Key;

    protected override Task OnInitializedAsync() => ReloadDraftAsync();

    private async Task ReloadDraftAsync()
    {
        await base.LoadConfigAsync();
        _config = JsonSerializer.Deserialize<TiebaTaskOptions>(JsonSerializer.Serialize(_config))!;
    }

    protected override Task HandleValidSubmitAsync()
    {
        if (_config.SignIntervalMinMs > _config.SignIntervalMaxMs || _config.RestMinMs > _config.RestMaxMs)
        {
            _saveMessage = new MarkupString("签到间隔和休息时间的下限不能大于上限。");
            _saveSuccess = false;
            return Task.CompletedTask;
        }

        return base.HandleValidSubmitAsync();
    }
}
