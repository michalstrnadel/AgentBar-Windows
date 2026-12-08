using AgentBar.Core.Recap;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Usage;

/// What `main.swift` does on macOS for the recap and usage units, in one call: plug the
/// store's seams (`CostBudget.isOver`, `ClaudeLiveQuota`, `CodexRolloutReader.merge`) and
/// feed every published session list to the units that keep their own history of it
/// (`SessionTimeline`, `ContextTrend`, `HistoryStore`, `WorkDiff`). The app calls it once
/// at launch, before `store.Start()`.
public static class RecapWiring
{
    /// The history writer the store feeds; one per app.
    public static HistoryStore History { get; } = new();

    public static void Wire(SessionStore store)
    {
        store.IsOverBudget = CostBudget.IsOver;
        store.LiveQuota = ClaudeLiveQuota.Shared.Observe;
        store.CodexMerge = CodexRolloutReader.SharedMerge;
        store.Changed += Observe;
    }

    /// The ledger rows the day lines count, supplied by the host (the ledger is ported
    /// elsewhere). Empty until set.
    public static Func<IReadOnlyList<LedgerEntry>> Ledger { get; set; } = () => Array.Empty<LedgerEntry>();

    private static Timer? _housekeeping;

    /// `main.swift`'s housekeeping: the year's day lines first, from the thirty days the
    /// prune is about to start forgetting (`DayLog`), then the prune — at launch and
    /// every six hours, off the UI thread. A tray app runs for weeks, so the ceilings
    /// only held across a restart without the timer.
    public static void StartHousekeeping()
    {
        _housekeeping ??= new Timer(_ => Housekeep(), null, TimeSpan.Zero, TimeSpan.FromHours(6));
    }

    public static void Housekeep()
    {
        try
        {
            DayLog.Refresh(ledger: Ledger);
            HistoryStore.Prune();
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// One store pass. Cheap: each unit diffs against what it saw last and does its file
    /// work off the calling thread.
    public static void Observe(IReadOnlyList<Session> sessions)
    {
        SessionTimeline.Shared.Observe(sessions);
        ContextTrend.Shared.Observe(sessions);
        _ = WorkDiff.Shared.Observe(sessions);
        History.Observe(sessions);
    }
}
