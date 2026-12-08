using AgentBar.Core.Requests;
using AgentBar.Core.Sessions;
using AgentBar.Core.Usage;

namespace AgentBar.Core.Surfaces;

// The places where the two surfaces reach into units other ports own. Each is a small
// interface with a null object, so the island and the tray run today with that part
// simply absent, and the unit that lands later plugs itself into `Seams` at startup.
// Nothing here may answer, approve or open anything on its own: a seam reports, or does
// what the click that called it asked for.

/// How far-reaching a request is (macOS `BlastRadius.Severity`). Sets how long Allow is
/// held on the island (`HoldClock`): low is a click, medium and high are held.
public enum BlastSeverity { Low = 0, Medium = 1, High = 2 }

public static class BlastSeverities
{
    /// How long Allow is held before it answers. Zero is a plain click.
    public static double Hold(this BlastSeverity s) => s switch
    {
        BlastSeverity.Medium => 0.6,
        BlastSeverity.High => 1.2,
        _ => 0,
    };
}

/// One "what this can reach" chip: `deletes`, `outside repo`, `network`.
public sealed record BlastChip(string Kind, string Label, BlastSeverity Severity);

/// `BlastRadius` — `Chips(request, cwd)`. Plugged in by `Integration.BlastRadiusSeam`.
public interface IBlastRadius
{
    IReadOnlyList<BlastChip> Chips(ApprovalRequest request, string cwd);
}

/// What the person did about this exact prompt before, at the moment they decide again.
/// `Hint`: "allowed 23× here"; `PromoteAlways`: enough repeats and never refused, so the
/// card may say "✓ Always stops the asking" (saying, not pressing); `RuleOffer`: "allow"
/// or "deny" when the habit is worth offering as a rule the person writes.
public sealed record ApprovalPast(string? Hint, bool PromoteAlways, string? RuleOffer)
{
    public static readonly ApprovalPast None = new(null, false, null);
}

/// `DecisionLedger` (`Integration.DecisionLedgerSeam`) — the record of every answer, and what it says
/// about a prompt. `Record` is called only once an answer reached disk.
public interface IDecisionLedger
{
    void Record(string decision, ApprovalRequest request, Session? session, string via);
    ApprovalPast Past(ApprovalRequest request, string cwd, bool hasRule);
    /// "18 answered · 3 by your rules · they waited 34m on you" for today, or null.
    string? WaitingLine(DateTimeOffset now);
}

/// `DemoApproval` (`Integration.DemoApprovalSeam`) — "Try an approval". It answers nothing because
/// nothing waits on it; `Finish` only learns how it was answered.
public interface IDemoApproval
{
    bool IsDemo(Session session);
    bool IsDemo(ApprovalRequest request);
    void Finish(string behavior);
}

/// One finished session in today's digest. `Worked` is how long it worked today, null
/// when nobody could time it (the day strip draws such a bar at its floor width).
public sealed record HistoryLine(string AgentId, string AgentName, string Text, string Cwd, bool Failed,
                                 double? Worked = null);

/// `HistoryStore` + `HistoryDigest` — "what finished today" (`Integration.HistoryDigestSeam`).
public interface IHistoryDigest
{
    /// The headline ("4 sessions · 2h 10m") and the lines behind it, newest first.
    (string Headline, IReadOnlyList<HistoryLine> Entries) Today();
    /// The provider of the last session that ended, for the quota line at rest.
    string? LastUsedProvider();
}

/// One line of the quota block, as the meter draws it (macOS `UsageMeterView`'s rows):
/// a window with its bar, or — `HasMeter` false — a provider's sentence with none.
public sealed record UsageReading(string Provider, string Label, double Fraction, string Detail,
                                  string? ResetsIn = null, bool Stale = false, uint Tint = 0, bool HasMeter = true);

/// `UsageCenter` — what each provider has left (`Integration.UsageCenterSeam`).
public interface IUsageCenter
{
    IReadOnlyList<UsageReading> Readings();
    /// The provider an agent bills against ("claude" → "anthropic"), null for none.
    string? ProviderForAgent(string agentId);
    /// Only the providers in use (and, at rest, the last one used).
    IReadOnlyList<UsageReading> Relevant(IReadOnlyList<UsageReading> all, IReadOnlySet<string> active, string? lastUsed);
}

/// `ReplayTurn` — a row's "Replay Last Turn…", opened only from that click, inside the
/// Your Day window (the app's `RecapReplay`).
public interface IReplay
{
    bool CanReplay(Session session);
    void ReplayLastTurn(Session session);
    /// "Your Day…": the recap window, from a menu row.
    void OpenYourDay();
}

/// The later-wave windows and services. Every member is a click's consequence.
/// Settings, Welcome and the rule sheet are the app's `AppWindows`; the launcher is the
/// extras' (`ExtrasHost.Windows` wraps the one with the other).
public interface IAppWindows
{
    void ShowSettings(string? page = null);
    void RefreshSettingsIfVisible();
    void ShowWelcome();
    void ShowLauncher();
    bool LauncherShortcutEnabled { get; }
    /// The rule sheet, prefilled from an approval card's offer. Opens a sheet; answers nothing.
    void AddRule(string decision, ApprovalRequest request, string cwd);
}

/// `SoundCenter` (the extras').
public interface ISounds
{
    bool Enabled { get; set; }
    void Preview();
    /// The tiny confirm tick for a decision that actually reached disk.
    void PlayAck();
    /// A click that did not land.
    void Beep();
}

/// Every seam, with nothing behind it until the unit that owns it plugs in.
public static class Seams
{
    public static IBlastRadius BlastRadius { get; set; } = new NoBlastRadius();
    public static IDecisionLedger Ledger { get; set; } = new NoLedger();
    public static IDemoApproval Demo { get; set; } = new NoDemo();
    public static IHistoryDigest History { get; set; } = new NoHistory();
    public static IUsageCenter Usage { get; set; } = new NoUsage();
    public static IReplay Replay { get; set; } = new NoReplay();
    public static IAppWindows Windows { get; set; } = new NoWindows();
    public static ISounds Sounds { get; set; } = new NoSounds();
    /// When this session's quota runs out at the current pace, if within half an hour
    /// (`Handoff.RunningOut` over `UsageCenter` and `UsagePace`). Null by default.
    public static Func<Session, UsagePace.Forecast?> RunningOut { get; set; } = _ => null;

    private sealed class NoBlastRadius : IBlastRadius
    {
        public IReadOnlyList<BlastChip> Chips(ApprovalRequest request, string cwd) => Array.Empty<BlastChip>();
    }

    private sealed class NoLedger : IDecisionLedger
    {
        public void Record(string decision, ApprovalRequest request, Session? session, string via) { }
        public ApprovalPast Past(ApprovalRequest request, string cwd, bool hasRule) => ApprovalPast.None;
        public string? WaitingLine(DateTimeOffset now) => null;
    }

    private sealed class NoDemo : IDemoApproval
    {
        public const string SessionId = "agentbar-demo";
        public bool IsDemo(Session session) => session.Id == SessionId;
        public bool IsDemo(ApprovalRequest request) => request.SessionId == SessionId;
        public void Finish(string behavior) { }
    }

    private sealed class NoHistory : IHistoryDigest
    {
        public (string Headline, IReadOnlyList<HistoryLine> Entries) Today() => ("", Array.Empty<HistoryLine>());
        public string? LastUsedProvider() => null;
    }

    private sealed class NoUsage : IUsageCenter
    {
        public IReadOnlyList<UsageReading> Readings() => Array.Empty<UsageReading>();
        public string? ProviderForAgent(string agentId) => null;
        public IReadOnlyList<UsageReading> Relevant(IReadOnlyList<UsageReading> all, IReadOnlySet<string> active, string? lastUsed)
            => all.Where(r => active.Contains(r.Provider) || r.Provider == lastUsed).ToList();
    }

    private sealed class NoReplay : IReplay
    {
        public bool CanReplay(Session session) => false;
        public void ReplayLastTurn(Session session) { }
        public void OpenYourDay() { }
    }

    private sealed class NoWindows : IAppWindows
    {
        public void ShowSettings(string? page = null) { }
        public void RefreshSettingsIfVisible() { }
        public void ShowWelcome() { }
        public void ShowLauncher() { }
        public bool LauncherShortcutEnabled => false;
        public void AddRule(string decision, ApprovalRequest request, string cwd) { }
    }

    private sealed class NoSounds : ISounds
    {
        public bool Enabled { get; set; }
        public void Preview() { }
        public void PlayAck() { }
        public void Beep() { }
    }
}
