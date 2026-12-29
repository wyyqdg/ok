using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Quartz;
using Ray.BiliBiliTool.Agent.Tieba;
using Ray.BiliBiliTool.Application.Contracts.Tieba;
using Ray.BiliBiliTool.Config.Options;
using Ray.BiliBiliTool.Config.SQLite;
using Ray.BiliBiliTool.DomainService.Dtos.Tieba;
using Ray.BiliBiliTool.DomainService.Interfaces;
using Ray.BiliBiliTool.Web.Jobs;

namespace Ray.BiliBiliTool.Web.Services.Pages.Tieba;

/// <summary>
/// 贴吧签到页面工作流。账号与 B 站账号共用同一套存储机制（SQLite 配置表的
/// <c>TiebaCookies:{index}</c> 键），上游脚本版本信息保存在 <c>TiebaUpstream:*</c> 键。
/// </summary>
public class TiebaAccountPageWorkflow(
    IConfiguration configuration,
    ITiebaDomainService tiebaDomainService,
    ITiebaUpstreamDomainService tiebaUpstreamDomainService,
    ISchedulerFactory schedulerFactory,
    TiebaRunState runState,
    IOptionsMonitor<TiebaTaskOptions> tiebaTaskOptions,
    IHostEnvironment hostEnvironment,
    ILogger<TiebaAccountPageWorkflow>? logger = null
) : ITiebaAccountPageWorkflow
{
    private const string CookieSectionName = "TiebaCookies";
    private const string UpstreamSectionName = "TiebaUpstream";
    private const string LocalShaKey = $"{UpstreamSectionName}:LocalSha256";
    private const string UpstreamShaKey = $"{UpstreamSectionName}:UpstreamSha256";
    private const string CommitShaKey = $"{UpstreamSectionName}:CommitSha";
    private const string CommitTitleKey = $"{UpstreamSectionName}:CommitTitle";
    private const string CommitDateKey = $"{UpstreamSectionName}:CommitDate";
    private const string CheckedAtKey = $"{UpstreamSectionName}:LastCheckedAt";
    private const string LocalPathKey = $"{UpstreamSectionName}:LocalScriptPath";
    private const string ScriptContentKey = $"{UpstreamSectionName}:ScriptContent";

    private readonly IConfigurationRoot _configurationRoot =
        configuration as IConfigurationRoot
        ?? throw new InvalidOperationException(
            "IConfigurationRoot not available — cannot access Providers or Reload()"
        );

    public Task<List<TiebaAccountDto>> GetAllAccountsAsync()
    {
        var cookies = GetCookies();
        var accounts = cookies
            .Select((cookie, index) => new TiebaAccountDto(index, $"贴吧账号{index + 1}", cookie))
            .ToList();
        return Task.FromResult(accounts);
    }

    public Task AddAsync(string cookieStr)
    {
        var provider = GetSqliteProvider();
        var currentCount = GetCookies().Count;
        provider.Set($"{CookieSectionName}:{currentCount}", cookieStr);
        ReloadConfiguration();
        return Task.CompletedTask;
    }

    public Task UpdateAsync(int index, string cookieStr)
    {
        var provider = GetSqliteProvider();
        var cookies = GetCookies();
        if (index < 0 || index >= cookies.Count)
            throw new ArgumentOutOfRangeException(nameof(index));

        provider.Set($"{CookieSectionName}:{index}", cookieStr);
        ReloadConfiguration();
        return Task.CompletedTask;
    }

    public Task AddOrUpdateQrLoginAsync(string cookieStr)
    {
        if (runState.IsPending)
            throw new InvalidOperationException("贴吧签到正在排队或运行，请在结束后重试保存");
        var bduss = TiebaApi.ReadCookieValue(cookieStr, "BDUSS");
        if (string.IsNullOrWhiteSpace(bduss))
            throw new InvalidOperationException("扫码结果缺少 BDUSS，请重新扫码");
        var index = GetCookies().FindIndex(cookie =>
            string.Equals(TiebaApi.ReadCookieValue(cookie, "BDUSS"), bduss, StringComparison.Ordinal));
        return index >= 0 ? UpdateAsync(index, cookieStr) : AddAsync(cookieStr);
    }

    public Task DeleteAsync(int index)
    {
        var provider = GetSqliteProvider();
        var cookies = GetCookies();
        if (index < 0 || index >= cookies.Count)
            throw new ArgumentOutOfRangeException(nameof(index));

        var newCount = cookies.Count - 1;
        var rekey = new Dictionary<string, string>();
        for (var i = index + 1; i < cookies.Count; i++)
            rekey[$"{CookieSectionName}:{i - 1}"] = cookies[i];

        provider.BatchSet(rekey, [$"{CookieSectionName}:{newCount}"]);
        ReloadConfiguration();
        return Task.CompletedTask;
    }

    public Task ReorderAsync(int fromIndex, int toIndex)
    {
        var provider = GetSqliteProvider();
        var cookies = GetCookies();
        if (fromIndex < 0 || fromIndex >= cookies.Count)
            throw new ArgumentOutOfRangeException(nameof(fromIndex));
        if (toIndex < 0 || toIndex >= cookies.Count)
            throw new ArgumentOutOfRangeException(nameof(toIndex));
        if (fromIndex == toIndex)
            return Task.CompletedTask;

        provider.BatchSet(
            new Dictionary<string, string>
            {
                [$"{CookieSectionName}:{fromIndex}"] = cookies[toIndex],
                [$"{CookieSectionName}:{toIndex}"] = cookies[fromIndex],
            }
        );
        ReloadConfiguration();
        return Task.CompletedTask;
    }

    public async Task<TiebaAccountProbeResult> ProbeAsync(string cookieStr)
    {
        var probe = await tiebaDomainService.ProbeAsync(cookieStr, CancellationToken.None);
        return new TiebaAccountProbeResult(probe.Success, probe.Message);
    }

    public async Task<bool> RunNowAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!tiebaTaskOptions.CurrentValue.IsEnable)
            throw new InvalidOperationException("贴吧签到已关闭，请先启用任务");
        if (!GetCookies().Any(cookie => !string.IsNullOrWhiteSpace(cookie)))
            throw new InvalidOperationException("未配置贴吧账号");
        if (!runState.TryQueue())
            return false;

        try
        {
            var scheduler = await schedulerFactory.GetScheduler(cancellationToken);
            if (await scheduler.GetStatus(cancellationToken) != SchedulerStatus.Running)
                throw new InvalidOperationException("任务调度器尚未运行，请稍后重试");
            await scheduler.TriggerJob(TiebaJob.Key, cancellationToken: cancellationToken);
            return true;
        }
        catch
        {
            runState.CancelQueue();
            throw;
        }
    }

    public Task<TiebaUpstreamState> GetUpstreamStateAsync()
    {
        var options = tiebaTaskOptions.CurrentValue;
        return Task.FromResult(
            new TiebaUpstreamState
            {
                Repo = options.UpstreamRepo,
                Branch = options.UpstreamBranch,
                File = options.UpstreamFile,
                UpstreamSha256 = GetValue(UpstreamShaKey),
                LocalSha256 = GetValue(LocalShaKey),
                CommitSha = NullIfEmpty(GetValue(CommitShaKey)),
                CommitTitle = NullIfEmpty(GetValue(CommitTitleKey)),
                CommitDate = NullIfEmpty(GetValue(CommitDateKey)),
                LastCheckedAt = NullIfEmpty(GetValue(CheckedAtKey)),
                LocalScriptPath = NullIfEmpty(GetValue(LocalPathKey)),
                ScriptContent = GetValue(ScriptContentKey),
            }
        );
    }

    public async Task<TiebaUpstreamState> SyncUpstreamAsync(
        CancellationToken cancellationToken = default
    )
    {
        var options = tiebaTaskOptions.CurrentValue;
        var snapshot = await FetchSnapshotAsync(
            options.UpstreamRepo,
            options.UpstreamBranch,
            options.UpstreamFile,
            cancellationToken
        );

        var localPath = SaveLocalScript(
            Path.GetFileName(options.UpstreamFile),
            snapshot.ScriptContent
        );

        PersistSnapshot(snapshot, localPath, syncLocalCopy: true);

        logger?.LogInformation(
            "已同步上游脚本 {repo}/{branch}/{file}，SHA256={sha}",
            snapshot.Repo,
            snapshot.Branch,
            snapshot.File,
            snapshot.ScriptSha256
        );

        return await GetUpstreamStateAsync();
    }

    public async Task<TiebaUpstreamState> CheckUpstreamAsync(
        CancellationToken cancellationToken = default
    )
    {
        var options = tiebaTaskOptions.CurrentValue;
        var snapshot = await FetchSnapshotAsync(
            options.UpstreamRepo,
            options.UpstreamBranch,
            options.UpstreamFile,
            cancellationToken
        );

        PersistSnapshot(snapshot, localPath: null, syncLocalCopy: false);

        logger?.LogInformation(
            "已检查上游脚本 {repo}/{branch}/{file}，SHA256={sha}",
            snapshot.Repo,
            snapshot.Branch,
            snapshot.File,
            snapshot.ScriptSha256
        );

        return await GetUpstreamStateAsync();
    }

    private async Task<TiebaUpstreamSnapshot> FetchSnapshotAsync(
        string repo,
        string branch,
        string file,
        CancellationToken cancellationToken
    )
    {
        Exception? lastError = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                return await tiebaUpstreamDomainService.FetchAsync(
                    repo,
                    branch,
                    file,
                    cancellationToken
                );
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                lastError = ex;
                logger?.LogWarning(
                    ex,
                    "拉取贴吧上游脚本失败（第 {attempt}/3 次）",
                    attempt
                );
                if (attempt < 3)
                    await Task.Delay(TimeSpan.FromMilliseconds(400 * attempt), cancellationToken);
            }
        }

        throw new InvalidOperationException(
            $"拉取贴吧上游脚本失败，请稍后重试：{lastError?.Message ?? "未知错误"}",
            lastError
        );
    }

    private void PersistSnapshot(
        TiebaUpstreamSnapshot snapshot,
        string? localPath,
        bool syncLocalCopy
    )
    {
        var values = new Dictionary<string, string>
        {
            [UpstreamShaKey] = snapshot.ScriptSha256,
            [CommitShaKey] = snapshot.CommitSha ?? "",
            [CommitTitleKey] = snapshot.CommitTitle ?? "",
            [CommitDateKey] = snapshot.CommitDate ?? "",
            [CheckedAtKey] = snapshot.CheckedAt.ToString("O"),
            [ScriptContentKey] = snapshot.ScriptContent,
        };
        if (syncLocalCopy)
        {
            values[LocalShaKey] = snapshot.ScriptSha256;
            values[LocalPathKey] = localPath ?? "";
        }

        GetSqliteProvider().BatchSet(values);
        ReloadConfiguration();
    }

    private string SaveLocalScript(string fileName, string content)
    {
        var relativePath = Path.Combine("config", "tieba-upstream", fileName);
        var fullPath = Path.Combine(hostEnvironment.ContentRootPath, relativePath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        File.WriteAllText(fullPath, content);
        return relativePath;
    }

    private List<string> GetCookies() =>
        _configurationRoot.GetSection(CookieSectionName).Get<List<string>>() ?? [];

    /// <summary>
    /// 规整已保存的贴吧账号索引：删除空值并把索引压紧到 0..n-1，
    /// 与 B 站账号的存储规整方式保持一致。
    /// </summary>
    public static void CompactStoredAccounts(IConfigurationRoot configuration)
    {
        var provider = configuration
            .Providers.OfType<SqliteConfigurationProvider>()
            .FirstOrDefault();
        if (provider is null)
            return;

        var indices = provider
            .GetChildKeys([], CookieSectionName)
            .Select(key => int.TryParse(key, out var index) ? index : -1)
            .Where(index => index >= 0)
            .Order()
            .ToList();
        var cookies = indices
            .Select(index =>
            {
                provider.TryGet($"{CookieSectionName}:{index}", out var value);
                return value;
            })
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToList();

        if (
            indices.Count == cookies.Count
            && indices.SequenceEqual(Enumerable.Range(0, cookies.Count))
        )
            return;

        var values = cookies
            .Select((value, index) => new { Key = $"{CookieSectionName}:{index}", Value = value! })
            .ToDictionary(item => item.Key, item => item.Value);
        var keysToDelete = indices
            .Where(index => index >= cookies.Count)
            .Select(index => $"{CookieSectionName}:{index}")
            .ToList();
        provider.BatchSet(values, keysToDelete);
        configuration.Reload();
    }

    private string GetValue(string key) => _configurationRoot[key] ?? string.Empty;

    private static string? NullIfEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    private SqliteConfigurationProvider GetSqliteProvider()
    {
        foreach (var provider in _configurationRoot.Providers)
        {
            if (provider is SqliteConfigurationProvider sqliteProvider)
                return sqliteProvider;
        }

        throw new InvalidOperationException("SqliteConfigurationProvider not found");
    }

    private void ReloadConfiguration() => _configurationRoot.Reload();
}
