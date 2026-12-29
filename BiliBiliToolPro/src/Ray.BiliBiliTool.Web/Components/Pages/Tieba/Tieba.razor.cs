using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Options;
using MudBlazor;
using Ray.BiliBiliTool.Application.Contracts.Tieba;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Web.Components.Comps;
using Ray.BiliBiliTool.Web.Services;
using Ray.BiliBiliTool.Web.Services.Pages.Tieba;

namespace Ray.BiliBiliTool.Web.Components.Pages.Tieba;

public partial class Tieba : ComponentBase, IDisposable
{
    [Inject]
    private ITiebaAccountPageWorkflow Workflow { get; set; } = null!;

    [Inject]
    private IDialogService DialogService { get; set; } = null!;

    [Inject]
    private ISnackbar Snackbar { get; set; } = null!;

    [Inject]
    private IOptionsMonitor<TiebaTaskOptions> TiebaOptions { get; set; } = null!;

    [Inject]
    private TiebaRunState RunState { get; set; } = null!;

    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<int, TiebaAccountProbeResult> _probes = new();
    private readonly HashSet<int> _probePending = new();
    private List<TiebaAccountDto> _accounts = [];
    private bool _loading = true;
    private bool _saving;
    private bool _running;
    private bool _qrLoginOpen;
    private string? _loadError;

    private bool Running => _running || RunState.IsPending;
    private bool Busy => Running || _loading || _saving || _qrLoginOpen || _probePending.Count > 0;
    private TiebaTaskOptions TaskOptions => TiebaOptions.CurrentValue;
    private string ScheduleText => !TaskOptions.IsEnable
        ? "签到已关闭"
        : TaskSchedulePlan.TryParse(TaskOptions.Cron, out var plan)
            ? plan.Summary
            : TaskOptions.Cron ?? "未设置执行时间";

    protected override Task OnInitializedAsync() => LoadAccounts();

    protected override Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
            _ = MonitorAsync(_lifetime.Token);
        return Task.CompletedTask;
    }

    private async Task MonitorAsync(CancellationToken token)
    {
        var finished = RunState.FinishedAt;
        var pending = RunState.IsPending;
        try
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(RunState.IsPending ? 1000 : 5000, token);
                if (!RunState.IsRunning && RunState.FinishedAt == finished && RunState.IsPending == pending)
                    continue;

                finished = RunState.FinishedAt;
                pending = RunState.IsPending;
                await InvokeAsync(StateHasChanged);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async Task LoadAccounts()
    {
        _loading = true;
        _loadError = null;
        try
        {
            _accounts = await Workflow.GetAllAccountsAsync();
            _probes.Clear();
        }
        catch (Exception ex)
        {
            _loadError = $"读取贴吧账号失败：{ex.Message}";
        }
        finally
        {
            _loading = false;
        }
    }

    private async Task RunNowAsync()
    {
        if (Busy || !TaskOptions.IsEnable || _accounts.Count == 0)
            return;

        _running = true;
        StateHasChanged();
        try
        {
            var queued = await Workflow.RunNowAsync(_lifetime.Token);
            if (_lifetime.IsCancellationRequested)
                return;
            Snackbar.Add(queued ? "已加入签到队列，执行记录可在计划与日志中查看" : "已有贴吧签到任务正在排队或运行", Severity.Info);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Snackbar.Add($"签到失败：{ex.Message}", Severity.Error);
        }
        finally
        {
            _running = false;
        }
    }

    private async Task ProbeOneAsync(TiebaAccountDto account)
    {
        _probePending.Add(account.Index);
        StateHasChanged();
        try
        {
            _probes[account.Index] = await Workflow.ProbeAsync(account.CookieStr);
        }
        catch (Exception ex)
        {
            _probes[account.Index] = new TiebaAccountProbeResult(false, $"检测失败：{ex.Message}");
        }
        finally
        {
            _probePending.Remove(account.Index);
            StateHasChanged();
        }
    }

    private async Task OpenQrLoginAsync()
    {
        if (Busy)
            return;
        _qrLoginOpen = true;
        try
        {
            var dialog = await DialogService.ShowAsync<TiebaQrLoginDialog>(
                "贴吧扫码登录",
                new DialogOptions
                {
                    BackdropClick = false,
                    CloseOnEscapeKey = false,
                    CloseOnNavigation = true,
                    FullWidth = true,
                    MaxWidth = MaxWidth.Small,
                }
            );
            if (await dialog.Result is { Canceled: false } && !_lifetime.IsCancellationRequested)
            {
                Snackbar.Add("贴吧账号已保存", Severity.Success);
                await LoadAccounts();
            }
        }
        finally
        {
            _qrLoginOpen = false;
        }
    }

    private async Task OpenAccountDialog(TiebaAccountDto? account = null)
    {
        var parameters = new DialogParameters<AccountCookieDialog>
        {
            { editor => editor.IsTieba, true },
            { editor => editor.CookieStr, account?.CookieStr },
        };
        var dialog = await DialogService.ShowAsync<AccountCookieDialog>(
            account is null ? "添加贴吧账号" : "编辑贴吧账号", parameters, AccountActions.Options
        );
        if (await dialog.Result is not { Canceled: false, Data: string cookie })
            return;

        if (account is null)
            await SaveAsync("账号已添加", () => Workflow.AddAsync(cookie));
        else
            await SaveAsync("账号已更新", () => Workflow.UpdateAsync(account.Index, cookie));
    }

    private Task DeleteAccount(TiebaAccountDto account) =>
        SaveAsync("账号已删除", () => Workflow.DeleteAsync(account.Index));

    private async Task MoveUp(TiebaAccountDto account) =>
        await SaveAsync("账号已上移", () => Workflow.ReorderAsync(account.Index, account.Index - 1));

    private async Task MoveDown(TiebaAccountDto account) =>
        await SaveAsync("账号已下移", () => Workflow.ReorderAsync(account.Index, account.Index + 1));

    private async Task SaveAsync(string successMessage, Func<Task> action)
    {
        if (Busy)
            return;

        _saving = true;
        try
        {
            await action();
            Snackbar.Add(successMessage, Severity.Success);
            await LoadAccounts();
        }
        catch (Exception ex)
        {
            Snackbar.Add(ex.Message, Severity.Error);
        }
        finally
        {
            _saving = false;
        }
    }

    private static string FormatTime(DateTimeOffset? value) =>
        value?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "—";

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero)
            duration = TimeSpan.Zero;
        if (duration.TotalHours >= 1)
            return $"{(int)duration.TotalHours} 小时 {duration.Minutes} 分 {duration.Seconds} 秒";
        if (duration.TotalMinutes >= 1)
            return $"{duration.Minutes} 分 {duration.Seconds} 秒";
        return $"{duration.Seconds} 秒";
    }

    private static Color StatusColor(string status) =>
        status switch
        {
            "success" => Color.Success,
            "already" => Color.Info,
            "blocked" => Color.Warning,
            _ => Color.Error,
        };

    private static string StatusText(string status) =>
        status switch
        {
            "success" => "签到成功",
            "already" => "今日已签到",
            "blocked" => "已屏蔽",
            _ => "签到失败",
        };

    public void Dispose()
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
