using AgentBar.Core.Ledger;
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

    /// The ledger rows the day lines count (`Integration.RecapLedger.Wire` sets it).
    /// Empty until set.
    public static Func<IReadOnlyList<LedgerEntry>> Ledger { get; set; } = () => Array.Empty<LedgerEntry>();

    private static Timer? _housekeeping;

    /// The version the ledger's verification is recorded under (`LedgerSeal.VerifyAndRecord`).
    public static string AppVersion { get; set; } = "dev";

    /// `main.swift`'s housekeeping: the year's day lines first, from the thirty days the
    /// prunes are about to start forgetting (`DayLog`), then the history's and the
    /// ledger's prunes, then the ledger's check, whose verdict `agentbar ledger verify`
    /// reads — at launch and every six hours, off the UI thread. A tray app runs for
    /// weeks, and the Claude Code mod writes a ledger row per tool call, so the ceilings
    /// only held across a restart without the timer.
    public static void StartHousekeeping()
    {
        _housekeeping ??= new Timer(_ => Housekeep(), null, TimeSpan.Zero, TimeSpan.FromHours(6));
    }

    public static void Housekeep()
    {
        try
        {
            // The seal's key first, waited for here and never on the approval path: the
            // prune re-seals what it keeps, and an unloaded key would leave it unsealed.
            LedgerSeal.Shared.Warm();
            DayLog.Refresh(ledger: Ledger);
            HistoryStore.Prune();
            DecisionLedger.Prune();
            LedgerSeal.Shared.VerifyAndRecord(DecisionLedger.FileUrl, AppVersion);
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
