using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Options;
using MudBlazor;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Web.Services;

namespace Ray.BiliBiliTool.Web.Components.Pages.Today;

public partial class Today : ComponentBase, IDisposable
{
    [Parameter]
    public EventCallback OnChanged { get; set; }

    [Inject]
    private ITodayTaskService TodayTaskService { get; set; } = null!;

    [Inject]
    private IOptionsMonitor<AutoRecoverOptions> AutoRecoverOptions { get; set; } = null!;

    [Inject]
    private ISnackbar Snackbar { get; set; } = null!;

    private readonly CancellationTokenSource _lifetime = new();
    private List<AccountTodayTasksDto> _accounts = [];
    private bool _loadingLocal;
    private bool _refreshPending;
    private bool _busy;
    private bool _biliChecked;
    private string? _loadError;
    private DateTimeOffset? _lastRefresh;

    protected override Task OnInitializedAsync() => LoadLocalAsync();

    private async Task LoadLocalAsync()
    {
        _loadingLocal = true;
        _loadError = null;
        try
        {
            _accounts = await TodayTaskService.GetTodayStatusAsync(false, cancellationToken: _lifetime.Token);
            _refreshPending = _accounts.Count > 0;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            _loadError = $"加载今日任务失败：{error.Message}";
        }
        finally
        {
            _loadingLocal = false;
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!_refreshPending)
            return;

        _refreshPending = false;
        await RefreshAsync(force: false);
        if (!_lifetime.IsCancellationRequested)
            StateHasChanged();
    }

    private Task ManualRefreshAsync() => RefreshAsync(force: true);

    private Task RedoItemAsync(AccountTodayTasksDto account, string taskKey, TodayTaskItemDto item) =>
        RefreshAsync(true, async () =>
        {
            var result = await TodayTaskService.RedoAsync(account.UserId, taskKey, item.ItemKey);
            Snackbar.Add(result.Message, result.Success ? Severity.Success : Severity.Warning);
        });

    private Task RedoAccountAsync(AccountTodayTasksDto account) =>
        RefreshAsync(true, async () =>
        {
            var count = await TodayTaskService.RedoAllForAccountAsync(account.UserId);
            Snackbar.Add($"已补做 {count} 项", Severity.Success);
        });

    private Task RedoAllAsync() =>
        RefreshAsync(true, async () =>
        {
            var count = await TodayTaskService.RedoAllMissingAsync();
            Snackbar.Add($"已补做 {count} 项", Severity.Success);
        });

    private async Task RefreshAsync(bool force, Func<Task>? redo = null)
    {
        if (_busy)
            return;

        _busy = true;
        StateHasChanged();
        try
        {
            if (redo is not null)
            {
                try
                {
                    await redo();
                }
                catch (Exception error)
                {
                    Snackbar.Add($"补做失败：{error.Message}", Severity.Error);
                }
            }
            if (_lifetime.IsCancellationRequested)
                return;

            _accounts = await TodayTaskService.GetTodayStatusAsync(true, force, _lifetime.Token);
            _biliChecked = true;
            _lastRefresh = DateTimeOffset.Now;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            Snackbar.Add($"查询 B 站状态失败：{error.Message}", Severity.Warning);
        }
        finally
        {
            _busy = false;
        }
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private static bool CanRedo(AccountTodayTasksDto account) =>
        account.Groups.Any(group => group.Items.Any(item => item.CanRedo));

    private static bool IsTracked(TodayTaskItemDto item) =>
        item.State is not (TodayTaskItemState.NotToday or TodayTaskItemState.Disabled);

    private static double Percent((int Done, int Total) progress) =>
        progress.Total == 0 ? 0 : progress.Done * 100.0 / progress.Total;

    private static bool IsSingleItemTask(TodayTaskGroupDto group) =>
        group.Items.Count == 1 && group.Items[0].ItemKey is null;

    private static (int Done, int Total) ProgressOf(AccountTodayTasksDto account) =>
        ProgressOf(account.Groups.SelectMany(group => group.Items));

    private static (int Done, int Total) ProgressOf(IEnumerable<TodayTaskItemDto> items)
    {
        var tracked = items.Where(IsTracked).ToList();
        return (tracked.Count(item => item.State == TodayTaskItemState.Completed), tracked.Count);
    }

    private static string StateIcon(TodayTaskItemDto item) =>
        item.IsBiliPending ? Icons.Material.Filled.HourglassEmpty : StateIcon(item.State);

    private static string StateIcon(TodayTaskItemState state) =>
        state switch
        {
            TodayTaskItemState.Completed => Icons.Material.Filled.CheckCircle,
            TodayTaskItemState.NotDone => Icons.Material.Filled.Cancel,
            TodayTaskItemState.Failed => Icons.Material.Filled.ErrorOutline,
            TodayTaskItemState.RetryExhausted => Icons.Material.Filled.WarningAmber,
            TodayTaskItemState.Waiting => Icons.Material.Filled.Schedule,
            TodayTaskItemState.NotToday => Icons.Material.Filled.RemoveCircleOutline,
            TodayTaskItemState.Disabled => Icons.Material.Filled.Block,
            TodayTaskItemState.Unknown => Icons.Material.Filled.HelpOutline,
            _ => Icons.Material.Filled.HelpOutline,
        };

    private static Color StateColor(TodayTaskItemDto item) =>
        item.IsBiliPending ? Color.Default : StateColor(item.State);

    private static Color StateColor(TodayTaskItemState state) =>
        state switch
        {
            TodayTaskItemState.Completed => Color.Success,
            TodayTaskItemState.NotDone => Color.Error,
            TodayTaskItemState.Failed or TodayTaskItemState.RetryExhausted => Color.Warning,
            TodayTaskItemState.Waiting => Color.Info,
            TodayTaskItemState.Unknown => Color.Error,
            _ => Color.Default,
        };
}
