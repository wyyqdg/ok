namespace Ray.BiliBiliTool.Web.Services.ControlCenter;

/// <summary>
/// 签到总控的后台启动器。总控执行时间较长，启动后立即返回，
/// 由调用方轮询 <see cref="ControlCenterState"/> 获取进度与结果。
/// </summary>
public sealed class ControlCenterService(
    ControlCenterState state,
    IServiceScopeFactory scopeFactory,
    ILogger<ControlCenterService> logger
)
{
    public ControlCenterState State => state;

    /// <summary>启动一次总控；若已在运行则返回 false。force 表示忽略「今日已完成」判定强制重跑。</summary>
    public bool TryStart(bool force = false)
    {
        if (!state.TryBegin())
        {
            return false;
        }

        _ = RunInBackgroundAsync(force);
        return true;
    }

    private async Task RunInBackgroundAsync(bool force)
    {
        // 请求作用域会随接口返回而释放，这里必须新开一个作用域承载长任务。
        try
        {
            using var scope = scopeFactory.CreateScope();
            var center = scope.ServiceProvider.GetRequiredService<SignInControlCenter>();
            var report = await center.RunAsync(force, CancellationToken.None);
            state.Complete(report);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "签到总控执行失败");
            state.Fail(ex.Message);
        }
    }
}
