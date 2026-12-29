using Ray.BiliBiliTool.Application.Contracts.Tieba;
using Xunit;

namespace Ray.BiliBiliTool.Web.ComponentTests;

public class TiebaRunStateTests
{
    [Fact]
    public void Complete_SavesAndRestoresAReportWithoutRestoringARunningJob()
    {
        var store = new RecordingStore();
        var state = new TiebaRunState(store);
        Assert.True(state.TryBegin());
        var summary = Summary(2, 1, 1, 0, 0);

        state.Complete(summary);
        var restored = new TiebaRunState(store);

        Assert.True(state.IsReportPersisted);
        Assert.Same(summary, restored.Summary);
        Assert.Equal(state.FinishedAt, restored.FinishedAt);
        Assert.True(restored.LastReport!.IsComplete());
        Assert.Equal(2, restored.LastReport.GetTotals().Signed);
        Assert.False(restored.IsPending);
        Assert.True(restored.IsReportPersisted);
    }

    [Fact]
    public void NewAttempt_KeepsThePreviousReportUntilTheNextAttemptCompletes()
    {
        var store = new RecordingStore();
        var state = new TiebaRunState(store);
        Assert.True(state.TryBegin());
        state.Complete(Summary(2, 1, 1, 0, 0));
        var previous = state.LastReport;

        Assert.True(state.TryQueue());
        Assert.Same(previous, state.LastReport);
        Assert.Null(state.Summary);
        Assert.True(state.TryBegin());
        Assert.Same(previous, state.LastReport);
        state.Complete(Summary(2, 0, 2, 0, 0));

        Assert.NotSame(previous, state.LastReport);
        Assert.Equal(2, state.LastReport!.GetTotals().Signed);
        Assert.Equal(0, state.LastReport.GetTotals().NewSigned);
        Assert.Equal(2, store.Saves);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedPersistence_DoesNotHideTheResultOrKeepTheJobLocked(bool throws)
    {
        var state = new TiebaRunState(new RecordingStore { RejectSave = true, ThrowOnSave = throws });
        Assert.True(state.TryBegin());

        state.Complete(Summary(2, 1, 0, 1, 0));

        Assert.False(state.IsPending);
        Assert.False(state.IsReportPersisted);
        Assert.Equal(1, state.LastReport!.GetTotals().Failed);
        Assert.True(state.TryBegin());
    }

    [Fact]
    public void InterruptedReport_CannotClaimAllAccountsCompleted()
    {
        var state = new TiebaRunState();
        Assert.True(state.TryBegin());

        state.Complete(Summary(2, 2, 0, 0, 0), interrupted: true);

        Assert.True(state.LastReport!.Interrupted);
        Assert.False(state.LastReport.IsComplete());
        Assert.Equal(2, state.LastReport.GetTotals().Signed);
    }

    [Theory]
    [InlineData("2026-12-29T15:59:59+00:00", "2026-12-29")]
    [InlineData("2026-12-29T16:00:00+00:00", "2026-12-30")]
    public void Today_UsesBeijingMidnightRatherThanTheServersLocalZone(string timestamp, string expected)
    {
        Assert.Equal(expected, TiebaRunReport.GetBeijingDate(DateTimeOffset.Parse(timestamp)).ToString("yyyy-MM-dd"));
    }

    [Fact]
    public void CrossMidnightReport_DoesNotClaimThatAllForumsWereSignedToday()
    {
        var report = new TiebaRunReport(DateTimeOffset.Parse("2026-12-29T15:59:59Z"),
            DateTimeOffset.Parse("2026-12-29T16:00:01Z"), Summary(2, 2, 0, 0, 0));

        Assert.True(report.CrossesDayBoundary());
        Assert.True(report.IsToday(DateTimeOffset.Parse("2026-12-29T17:00:00Z")));
        Assert.False(report.IsComplete());
    }

    [Fact]
    public void Totals_SeparateFailuresBlockedForumsAndUnverifiedAccounts()
    {
        var summary = new TiebaRunSummary([
            new(0, "fixture", true, "fixture", 5, 1, 1, 1, 1, []),
            new(1, "unverified", false, "未登录", 0, 0, 0, 0, 0, []),
        ], true, "fixture");
        var now = DateTimeOffset.UtcNow;
        var report = new TiebaRunReport(now, now, summary);

        var totals = report.GetTotals();

        Assert.Equal(5, totals.Total);
        Assert.Equal(2, totals.Signed);
        Assert.Equal(1, totals.Failed);
        Assert.Equal(1, totals.Blocked);
        Assert.Equal(1, totals.Unknown);
        Assert.Equal(1, totals.UnverifiedAccounts);
        Assert.Equal(2, totals.IncompleteAccounts);
        Assert.False(report.IsComplete());
    }

    private static TiebaRunSummary Summary(int total, int success, int already, int failed, int blocked) =>
        new([new(0, "fixture", true, "fixture", total, success, already, blocked, failed, [])], true, "fixture");

    private sealed class RecordingStore : ITiebaRunReportStore
    {
        private TiebaRunReport? _report;
        public bool RejectSave { get; init; }
        public bool ThrowOnSave { get; init; }
        public int Saves { get; private set; }
        public TiebaRunReport? Load() => _report;
        public bool Save(TiebaRunReport report)
        {
            Saves++;
            if (ThrowOnSave)
                throw new InvalidOperationException();
            if (RejectSave)
                return false;
            _report = report;
            return true;
        }
    }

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
