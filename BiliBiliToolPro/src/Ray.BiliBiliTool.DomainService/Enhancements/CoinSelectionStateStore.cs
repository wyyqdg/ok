using System.Collections.Concurrent;
using System.Text.Json;
using Ray.BiliBiliTool.Domain.Exceptions;

namespace Ray.BiliBiliTool.DomainService.Enhancements;

public sealed record CoinScanCursor(DateOnly Day, int Page = 1, int Offset = 0)
{
    public long[] VisitedAids { get; init; } = [];
    public bool Exhausted { get; init; }
    public int? VideoCount { get; init; }
    public int? ScanThroughPage { get; init; }
    public bool OldestFirst { get; init; }
    public bool HasUnconfirmedCandidates { get; init; }
    public long[] TerminalAids { get; init; } = [];
}

public sealed class CoinSelectionStateStore(string? stateFilePath = null, TimeProvider? clock = null)
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> ScanGates = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _path = Path.GetFullPath(stateFilePath ?? Path.Combine(AppContext.BaseDirectory, "config", "coin-selection.json"));
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public DateOnly Today => DateOnly.FromDateTime(_clock.GetUtcNow().ToOffset(TimeSpan.FromHours(8)).DateTime);

    internal async Task<IDisposable> EnterScanAsync(CancellationToken cancellationToken)
    {
        var gate = ScanGates.GetOrAdd(_path, _ => new(1, 1));
        await gate.WaitAsync(cancellationToken);
        return new ScanLease(gate);
    }

    public async Task<CoinScanCursor> GetAsync(string userId, long upId, CancellationToken cancellationToken)
    {
        Validate(userId, upId);
        var gate = Gates.GetOrAdd(_path, _ => new(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var document = await LoadAsync(cancellationToken);
            return document.TryGetValue($"{userId}:{upId}", out var cursor) ? cursor : new(Today);
        }
        finally { gate.Release(); }
    }

    public async Task SetAsync(string userId, long upId, CoinScanCursor cursor, CancellationToken cancellationToken)
    {
        Validate(userId, upId);
        if (!IsValid(cursor))
            throw new ArgumentOutOfRangeException(nameof(cursor));
        var gate = Gates.GetOrAdd(_path, _ => new(1, 1));
        await gate.WaitAsync(cancellationToken);
        string? temporary = null;
        try
        {
            var document = await LoadAsync(cancellationToken);
            document = document.Where(entry => entry.Value.Day >= Today.AddDays(-30)).ToDictionary(entry => entry.Key, entry => entry.Value);
            if (document.Count >= 5000 && !document.ContainsKey($"{userId}:{upId}"))
                throw new BiliBusinessException("投币扫描状态数量超过上限，请检查账号与 UP 配置");
            document[$"{userId}:{upId}"] = cursor;
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var serialized = JsonSerializer.Serialize(document);
            if (System.Text.Encoding.UTF8.GetByteCount(serialized) > 2_000_000)
                throw new BiliBusinessException("投币扫描状态超过大小限制，未覆盖原文件");
            await File.WriteAllTextAsync(temporary, serialized, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, _path, true);
        }
        finally
        {
            try
            {
                if (temporary is not null && File.Exists(temporary)) File.Delete(temporary);
            }
            finally { gate.Release(); }
        }
    }

    private async Task<Dictionary<string, CoinScanCursor>> LoadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_path)) return [];
        try
        {
            if (new FileInfo(_path).Length > 2_000_000) throw new JsonException();
            await using var stream = File.OpenRead(_path);
            var document = await JsonSerializer.DeserializeAsync<Dictionary<string, CoinScanCursor>>(stream, cancellationToken: cancellationToken);
            if (document is null || document.Count > 5000 || document.Values.Any(cursor => !IsValid(cursor)))
                throw new JsonException();
            return document;
        }
        catch (JsonException) { throw new BiliBusinessException("投币扫描状态损坏，已停止扫描且未覆盖文件；请备份后重置 config/coin-selection.json"); }
    }

    private static bool IsValid(CoinScanCursor? cursor) => cursor is not null && cursor.Day != default
        && cursor.Page >= 1 && cursor.Offset is >= 0 and <= 30 && cursor.VideoCount is not < 0
        && cursor.ScanThroughPage is not < 1 && cursor.VisitedAids is { Length: <= 500 }
        && cursor.TerminalAids is { Length: <= 500 }
        && cursor.VisitedAids.All(identifier => identifier > 0) && cursor.TerminalAids.All(identifier => identifier > 0);

    private static void Validate(string userId, long upId)
    {
        if (!long.TryParse(userId, out var accountId) || accountId <= 0 || upId <= 0)
            throw new ArgumentException("投币账号或 UP UID 无效");
    }

    private sealed class ScanLease(SemaphoreSlim gate) : IDisposable
    {
        private int _released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) gate.Release();
        }
    }
}
