using Ray.BiliBiliTool.DomainService.Interfaces;

namespace Ray.BiliBiliTool.DomainService.Enhancements;

public interface IEnhancementDelay : IDomainService
{
    Task WaitAsync(TimeSpan duration, CancellationToken cancellationToken);
}

public sealed class EnhancementDelay : IEnhancementDelay
{
    public Task WaitAsync(TimeSpan duration, CancellationToken cancellationToken) =>
        Task.Delay(duration, cancellationToken);
}
