using Ray.BiliBiliTool.Agent.BiliBiliAgent.Dtos.ApiApi.Video;
using Ray.BiliBiliTool.Domain.Exceptions;
using Ray.BiliBiliTool.Domain.Tasks;

namespace Ray.BiliBiliTool.DomainService.Enhancements;

public sealed class RankingVideoCache(TimeProvider? clock = null) : IDisposable
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private RankingInfo[]? _videos;
    private string? _failure;
    private DateTimeOffset _expiresAt;

    public async Task<IReadOnlyList<RankingInfo>> GetOrLoadAsync(
        Func<CancellationToken, Task<IReadOnlyList<RankingInfo>>> loader,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_clock.GetUtcNow() < _expiresAt)
            {
                if (_failure is not null) throw new BiliBusinessException(_failure);
                if (_videos is not null) return _videos.Select(Clone).ToArray();
            }

            try
            {
                var loaded = await loader(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                var videos = loaded?.Where(video => video is not null && video.Aid > 0
                    && !string.IsNullOrWhiteSpace(video.Bvid)).Take(1000).Select(Clone).ToArray();
                if (videos is not { Length: > 0 })
                    throw new BiliBusinessException("排行榜没有有效视频，暂时停止重复查询");
                _videos = videos;
                _failure = null;
                _expiresAt = _clock.GetUtcNow().AddMinutes(5);
                return _videos.Select(Clone).ToArray();
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception exception)
            {
                _videos = null;
                _failure = exception is BiliBusinessException
                    ? TaskStepAccumulator.CleanText(exception.Message, 120)
                    : "排行榜请求失败，短暂冷却后可重新查询";
                _expiresAt = _clock.GetUtcNow().AddSeconds(30);
                throw new BiliBusinessException(_failure);
            }
        }
        finally { _gate.Release(); }
    }

    public void Dispose() => _gate.Dispose();

    private static RankingInfo Clone(RankingInfo video) => new()
    {
        Aid = video.Aid, Bvid = video.Bvid, Cid = video.Cid, Title = video.Title,
        Copyright = video.Copyright, Duration = video.Duration,
    };
}
