using System.Collections.ObjectModel;
using BlazingQuartz.Core.Models;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using Ray.BiliBiliTool.Domain;
using Ray.BiliBiliTool.Web.Services.Pages.Schedules;

namespace Ray.BiliBiliTool.Web.Components.Pages.Schedules;

public partial class HistoryDialog : ComponentBase
{
    [CascadingParameter]
    IMudDialogInstance MudDialog { get; set; } = null!;

    [Inject]
    private IHistoryDialogWorkflow HistoryWorkflow { get; set; } = null!;

    [EditorRequired]
    [Parameter]
    public Key JobKey { get; set; } = null!;

    [EditorRequired]
    [Parameter]
    public Key? TriggerKey { get; set; }

    ObservableCollection<ExecutionLog> ExecutionLogs { get; set; } = new();
    bool HasMore { get; set; } = false;

    private PageMetadata? _lastPageMeta;
    private long _firstLogId;

    void Close() => MudDialog.Cancel();

    protected override async Task OnInitializedAsync()
    {
        await OnRefreshHistory();
    }

    private async Task GetMoreLogs()
    {
        PageMetadata pageMeta;
        if (_lastPageMeta == null)
        {
            pageMeta = new(0, 5);
        }
        else
        {
            pageMeta = _lastPageMeta with { Page = _lastPageMeta.Page + 1 };
        }

        var result = await HistoryWorkflow.GetHistoryPageAsync(
            JobKey.Name,
            JobKey.Group ?? BlazingQuartz.Constants.DEFAULT_GROUP,
            TriggerKey?.Name,
            TriggerKey?.Group,
            pageMeta,
            _firstLogId
        );

        _lastPageMeta = result.PageMetadata;
        if (pageMeta.Page == 0)
        {
            _firstLogId = result.FirstOrDefault()?.LogId ?? 0;
        }

        result.ForEach(l => ExecutionLogs.Add(l));

        HasMore = result.Count == pageMeta.PageSize;
    }

    private async Task OnRefreshHistory()
    {
        ExecutionLogs.Clear();
        _lastPageMeta = null;
        _firstLogId = 0;
        HasMore = false;

        await GetMoreLogs();
    }

    private static string GetExecutionTime(ExecutionLog log)
    {
        var start = (log.FireTimeUtc ?? log.DateAddedUtc).LocalDateTime;
        if (log.FireTimeUtc is null || log.GetFinishTimeUtc() is not { } finish)
            return start.ToString("HH:mm:ss");

        var end = finish.LocalDateTime;
        var format = start.Date == end.Date ? "HH:mm:ss" : "yyyy-MM-dd HH:mm:ss";
        return $"{start:HH:mm:ss} – {end.ToString(format)}";
    }

    private Color GetTimelineDotColor(ExecutionLog log)
    {
        return log.LogType switch
        {
            LogType.ScheduleJob when log.IsException == true || log.IsSuccess == false => Color.Error,
            LogType.ScheduleJob => log.IsSuccess == true ? Color.Success : Color.Info,
            _ => Color.Tertiary,
        };
    }
}
