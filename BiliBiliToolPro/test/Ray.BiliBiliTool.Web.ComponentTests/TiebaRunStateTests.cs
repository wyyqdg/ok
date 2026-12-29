using Ray.BiliBiliTool.Application.Contracts.Tieba;
using Xunit;

namespace Ray.BiliBiliTool.Web.ComponentTests;

public class TiebaRunStateTests
{
    [Fact]
    public void Queue_RejectsDuplicateUntilTheOwnedRunCompletes()
    {
        var state = new TiebaRunState();
        Assert.True(state.TryQueue());
        Assert.True(state.IsQueued);
        Assert.True(state.IsPending);
        Assert.False(state.TryQueue());
        Assert.True(state.TryBegin());
        Assert.False(state.IsQueued);
        Assert.True(state.IsRunning);
        Assert.False(state.TryQueue());
        Assert.False(state.TryBegin());
        state.Complete(new TiebaRunSummary([], false, "fixture"));
        Assert.False(state.IsPending);
        Assert.True(state.TryQueue());
    }

    [Fact]
    public void CancelQueue_ReleasesReservationForRetry()
    {
        var state = new TiebaRunState();
        Assert.True(state.TryQueue());
        state.CancelQueue();
        Assert.False(state.IsPending);
        Assert.True(state.TryQueue());
    }

    [Fact]
    public void CancelQueue_DoesNotUnlockAnActiveRun()
    {
        var state = new TiebaRunState();
        Assert.True(state.TryBegin());
        state.CancelQueue();
        Assert.True(state.IsPending);
        Assert.False(state.TryQueue());
    }
}
