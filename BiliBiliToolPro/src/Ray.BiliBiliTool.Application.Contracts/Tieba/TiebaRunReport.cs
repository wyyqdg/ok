namespace Ray.BiliBiliTool.Application.Contracts.Tieba;

public interface ITiebaRunReportStore
{
    TiebaRunReport? Load();
    bool Save(TiebaRunReport report);
}

public sealed record TiebaRunReport(
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    TiebaRunSummary Summary,
    bool Interrupted = false
)
{
    public static DateOnly GetBeijingDate(DateTimeOffset time) =>
        DateOnly.FromDateTime(time.ToOffset(TimeSpan.FromHours(8)).DateTime);

    public bool IsToday(DateTimeOffset now) => GetBeijingDate(FinishedAt) == GetBeijingDate(now);

    public bool CrossesDayBoundary() => GetBeijingDate(StartedAt) != GetBeijingDate(FinishedAt);

    public bool IsComplete() => !Interrupted && !CrossesDayBoundary() && Summary.Success && Summary.Accounts.Count > 0
        && Summary.Accounts.All(IsAccountComplete);

    public static bool IsAccountComplete(TiebaAccountRunResult account) => account.LoggedIn
        && account.Total > 0 && account.Success + account.AlreadySigned == account.Total
        && account.Failed == 0 && account.Blocked == 0;

    public TiebaRunTotals GetTotals() => new(
        Summary.Accounts.Sum(account => account.Total),
        Summary.Accounts.Sum(account => account.Success),
        Summary.Accounts.Sum(account => account.AlreadySigned),
        Summary.Accounts.Sum(account => account.Failed),
        Summary.Accounts.Sum(account => account.Blocked),
        Summary.Accounts.Sum(account => Math.Max(0,
            account.Total - account.Success - account.AlreadySigned - account.Failed - account.Blocked)),
        Summary.Accounts.Count,
        Summary.Accounts.Count(IsAccountComplete),
        Summary.Accounts.Count(account => !account.LoggedIn || account.Total <= 0)
    );
}

public sealed record TiebaRunTotals(
    int Total,
    int NewSigned,
    int AlreadySigned,
    int Failed,
    int Blocked,
    int Unknown,
    int Accounts,
    int CompletedAccounts,
    int UnverifiedAccounts
)
{
    public int Signed => NewSigned + AlreadySigned;
    public int IncompleteAccounts => Accounts - CompletedAccounts;
}
