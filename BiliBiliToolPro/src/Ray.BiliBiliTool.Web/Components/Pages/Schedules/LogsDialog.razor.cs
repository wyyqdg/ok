using BlazingQuartz.Core.Models;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using Ray.BiliBiliTool.Domain;
using Ray.BiliBiliTool.Web.Services.Pages.Schedules;

namespace Ray.BiliBiliTool.Web.Components.Pages.Schedules;

public partial class LogsDialog : ComponentBase, IDisposable
{
    [CascadingParameter]
    private IMudDialogInstance MudDialog { get; set; } = null!;

    [Inject]
    private ILogsDialogWorkflow LogsWorkflow { get; set; } = null!;

    [EditorRequired]
    [Parameter]
    public Key JobKey { get; set; } = null!;

    [EditorRequired]
    [Parameter]
    public Key? TriggerKey { get; set; }

    void Close() => MudDialog.Cancel();

    private List<BiliLogs> _logs = [];
    private readonly CancellationTokenSource _lifetime = new();
    private bool _loading;
    private bool _loadError;
    private string? _fireInstanceId;
    private PeriodicTimer? _timer;

    protected override Task OnInitializedAsync() => RefreshAsync();

    private async Task RefreshAsync()
    {
        if (_loading || TriggerKey is null || _lifetime.IsCancellationRequested)
            return;

        _loading = true;
        _loadError = false;
        var token = _lifetime.Token;
        try
        {
            _fireInstanceId ??= await LogsWorkflow.GetLatestRunInstanceIdAsync(JobKey.Name, TriggerKey.Name);
            if (_fireInstanceId is null || token.IsCancellationRequested)
                return;

            _logs = await LogsWorkflow.GetLogsForRunAsync(_fireInstanceId, 300, token);
            if (_timer is null && !token.IsCancellationRequested)
            {
                _timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
                _ = MonitorAsync(_timer, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            _loadError = true;
        }
        finally
        {
            _loading = false;
        }
    }

    private async Task MonitorAsync(PeriodicTimer timer, CancellationToken token)
    {
        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                await RefreshAsync();
                if (!token.IsCancellationRequested)
                    StateHasChanged();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private static string GetLogLevelClass(string logLevel)
    {
        return logLevel.ToLower() switch
        {
            "error" => "log-level-error",
            "warning" => "log-level-warning",
            "debug" => "log-level-debug",
            _ => "log-level-info",
        };
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _timer?.Dispose();
        _lifetime.Dispose();
    }
}
