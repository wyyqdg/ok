using Microsoft.AspNetCore.Components;
using MudBlazor;
using Ray.BiliBiliTool.Agent.Tieba;
using Ray.BiliBiliTool.Web.Services.Pages.Tieba;

namespace Ray.BiliBiliTool.Web.Components.Pages.Tieba;

public partial class TiebaQrLoginDialog : ComponentBase, IDisposable
{
    [Inject] private ITiebaQrLoginSessionFactory SessionFactory { get; set; } = null!;
    [Inject] private ITiebaAccountPageWorkflow Workflow { get; set; } = null!;
    [CascadingParameter] private IMudDialogInstance MudDialog { get; set; } = null!;

    private enum LoginState { Generating, Waiting, Scanned, Saving, SaveFailed, Failed, Expired, Canceled }

    private readonly CancellationTokenSource _lifetime = new();
    private LoginState _state = LoginState.Generating;
    private string? _imageDataUri;
    private string? _pendingCookie;
    private string? _errorMessage;
    private string? _networkMessage;
    private bool _attemptRunning;
    private bool _disposed;

    protected override Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
            _ = StartAsync();
        return Task.CompletedTask;
    }

    private async Task StartAsync()
    {
        if (_disposed || _attemptRunning)
            return;
        _attemptRunning = true;
        var token = _lifetime.Token;
        _state = LoginState.Generating;
        _pendingCookie = null;
        _imageDataUri = null;
        _errorMessage = null;
        _networkMessage = null;
        StateHasChanged();
        try
        {
            using var session = SessionFactory.Create();
            var code = await session.GenerateAsync(token);
            token.ThrowIfCancellationRequested();
            _imageDataUri = code.ImageDataUri;
            _state = LoginState.Waiting;
            StateHasChanged();
            var failures = 0;
            while (!token.IsCancellationRequested)
            {
                TiebaQrLoginResult result;
                try
                {
                    result = await session.PollAsync(token);
                    token.ThrowIfCancellationRequested();
                    failures = 0;
                    _networkMessage = null;
                }
                catch (Exception error) when (
                    !token.IsCancellationRequested
                    && error is TiebaQrLoginException or OperationCanceledException
                    && ++failures < 3
                )
                {
                    _networkMessage = $"连接暂时中断，正在重试（{failures}/3）…";
                    StateHasChanged();
                    await Task.Delay(TimeSpan.FromSeconds(2), token);
                    continue;
                }

                switch (result.Status)
                {
                    case TiebaQrLoginStatus.Waiting:
                        break;
                    case TiebaQrLoginStatus.Scanned:
                        _state = LoginState.Scanned;
                        break;
                    case TiebaQrLoginStatus.Success:
                        if (string.IsNullOrWhiteSpace(result.Cookie))
                            throw new TiebaQrLoginException("百度未返回登录凭据，请刷新二维码");
                        _pendingCookie = result.Cookie;
                        _imageDataUri = null;
                        await SaveAsync();
                        return;
                    case TiebaQrLoginStatus.Expired:
                        _state = LoginState.Expired;
                        _errorMessage = "二维码已过期，请刷新后重新扫码";
                        return;
                    case TiebaQrLoginStatus.Canceled:
                        _state = LoginState.Canceled;
                        _errorMessage = "手机端已取消登录，可以刷新二维码重试";
                        return;
                    default:
                        _state = LoginState.Failed;
                        _errorMessage = result.Message ?? "百度未完成登录，请刷新二维码或导入 Cookie";
                        return;
                }
                StateHasChanged();
                await Task.Delay(TimeSpan.FromSeconds(2), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested)
            {
                _state = LoginState.Failed;
                _errorMessage = error is TiebaQrLoginException
                    ? error.Message
                    : "连接百度登录服务失败，请刷新二维码或导入 Cookie";
            }
        }
        finally
        {
            _attemptRunning = false;
            if (!_disposed && !token.IsCancellationRequested)
                StateHasChanged();
        }
    }

    private async Task SaveAsync()
    {
        if (_disposed || _state == LoginState.Saving || string.IsNullOrWhiteSpace(_pendingCookie))
            return;
        var token = _lifetime.Token;
        _state = LoginState.Saving;
        StateHasChanged();
        try
        {
            token.ThrowIfCancellationRequested();
            await Workflow.AddOrUpdateQrLoginAsync(_pendingCookie);
            _pendingCookie = null;
            if (!_disposed && !token.IsCancellationRequested)
                MudDialog.Close(DialogResult.Ok(true));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch
        {
            if (!_disposed && !token.IsCancellationRequested)
            {
                _state = LoginState.SaveFailed;
                _errorMessage = "登录已确认，但保存账号失败。若签到正在运行，请等结束后重试保存，无需再次扫码。";
                StateHasChanged();
            }
        }
    }

    private void Cancel()
    {
        _lifetime.Cancel();
        _pendingCookie = null;
        _imageDataUri = null;
        MudDialog.Cancel();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _lifetime.Cancel();
        _pendingCookie = null;
        _imageDataUri = null;
        _lifetime.Dispose();
    }
}
