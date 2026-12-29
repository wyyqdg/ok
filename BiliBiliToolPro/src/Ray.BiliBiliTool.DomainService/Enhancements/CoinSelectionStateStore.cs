using System.Collections.Concurrent;
using System.Text.Json;
using Ray.BiliBiliTool.Domain.Exceptions;

namespace Ray.BiliBiliTool.DomainService.Enhancements;

public sealed record CoinScanCursor(DateOnly Day, int Page = 1, int Offset = 0)
{
    public long[] VisitedAids { get; init; } = [];
    public bool Exhausted { get; init; }
}

public sealed class CoinSelectionStateStore(string? stateFilePath = null, TimeProvider? clock = null)
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _path = Path.GetFullPath(stateFilePath ?? Path.Combine(AppContext.BaseDirectory, "config", "coin-selection.json"));
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<CoinScanCursor> GetAsync(string userId, long upId, CancellationToken cancellationToken)
    {
        Validate(userId, upId);
        var gate = Gates.GetOrAdd(_path, _ => new(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var document = await LoadAsync(cancellationToken);
            return document.TryGetValue($"{userId}:{upId}", out var cursor) && cursor.Day == Today()
                ? cursor : new(Today());
        }
        finally { gate.Release(); }
    }

    public async Task SetAsync(string userId, long upId, CoinScanCursor cursor, CancellationToken cancellationToken)
    {
        Validate(userId, upId);
        if (cursor.Page < 1 || cursor.Offset is < 0 or > 30 || cursor.VisitedAids is null
            || cursor.VisitedAids.Length > 500 || cursor.VisitedAids.Any(identifier => identifier <= 0))
            throw new ArgumentOutOfRangeException(nameof(cursor));
        var gate = Gates.GetOrAdd(_path, _ => new(1, 1));
        await gate.WaitAsync(cancellationToken);
        string? temporary = null;
        try
        {
            var document = await LoadAsync(cancellationToken);
            document = document.Where(entry => entry.Value.Day == Today()).ToDictionary(entry => entry.Key, entry => entry.Value);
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
            if (document is null || document.Count > 5000 || document.Values.Any(cursor => cursor is null || cursor.Page < 1 || cursor.Offset is < 0 or > 30
                || cursor.VisitedAids is null || cursor.VisitedAids.Length > 500 || cursor.VisitedAids.Any(identifier => identifier <= 0)))
                throw new JsonException();
            return document;
        }
        catch (JsonException) { throw new BiliBusinessException("投币扫描状态损坏，已停止扫描且未覆盖文件；请备份后重置 config/coin-selection.json"); }
    }

    private DateOnly Today() => DateOnly.FromDateTime(_clock.GetUtcNow().ToOffset(TimeSpan.FromHours(8)).DateTime);

    private static void Validate(string userId, long upId)
    {
        if (!long.TryParse(userId, out var accountId) || accountId <= 0 || upId <= 0)
            throw new ArgumentException("投币账号或 UP UID 无效");
    }
}
