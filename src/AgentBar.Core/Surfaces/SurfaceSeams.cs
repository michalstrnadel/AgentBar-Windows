using AgentBar.Core.Requests;
using AgentBar.Core.Sessions;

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

/// TODO(port/decisions): `BlastRadius` — `Chips(request, cwd)` and `Severity(chips)`.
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

/// TODO(port/decisions): `DecisionLedger` — the record of every answer, and what it says
/// about a prompt. `Record` is called only once an answer reached disk.
public interface IDecisionLedger
{
    void Record(string decision, ApprovalRequest request, Session? session, string via);
    ApprovalPast Past(ApprovalRequest request, string cwd, bool hasRule);
    /// "18 answered · 3 by your rules · they waited 34m on you" for today, or null.
    string? WaitingLine(DateTimeOffset now);
}

/// TODO(port/decisions): `DemoApproval` — "Try an approval". It answers nothing because
/// nothing waits on it; `Finish` only learns how it was answered.
public interface IDemoApproval
{
    bool IsDemo(Session session);
    bool IsDemo(ApprovalRequest request);
    void Finish(string behavior);
}

/// One finished session in today's digest.
public sealed record HistoryLine(string AgentId, string AgentName, string Text, string Cwd, bool Failed);

/// TODO(port/recap): `HistoryStore` + `HistoryDigest` — "what finished today".
public interface IHistoryDigest
{
    /// The headline ("4 sessions · 2h 10m") and the lines behind it, newest first.
    (string Headline, IReadOnlyList<HistoryLine> Entries) Today();
    /// The provider of the last session that ended, for the quota line at rest.
    string? LastUsedProvider();
}

/// One provider's quota, as the meter draws it (macOS `UsageCenter.Reading`).
public sealed record UsageReading(string Provider, string Label, double Fraction, string Detail,
                                  string? ResetsIn = null, bool Stale = false, uint Tint = 0);

/// TODO(port/recap): `UsageCenter` — what each provider has left.
public interface IUsageCenter
{
    IReadOnlyList<UsageReading> Readings();
    /// The provider an agent bills against ("claude" → "anthropic"), null for none.
    string? ProviderForAgent(string agentId);
    /// Only the providers in use (and, at rest, the last one used).
    IReadOnlyList<UsageReading> Relevant(IReadOnlyList<UsageReading> all, IReadOnlySet<string> active, string? lastUsed);
}

/// TODO(port/recap): `ReplayTurn` — a row's "Replay Last Turn…", opened only from that
/// click, inside the Your Day window.
public interface IReplay
{
    bool CanReplay(Session session);
    void ReplayLastTurn(Session session);
    /// "Your Day…": the recap window, from a menu row.
    void OpenYourDay();
}

/// The later-wave windows and services. Every member is a click's consequence.
/// TODO(later wave): Settings, Welcome, Notifier, Sounds, PhoneRelay, Launcher, RuleSheet.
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

/// TODO(later wave): `SoundCenter`.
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

/// Allow every pending request that asks exactly the same thing, in one click.
///
/// Three agents waiting on the same `npm test` are one decision the person has to make
/// three times. This makes it one — and stays a click, not a rule: it answers only what
/// is on screen when the click lands, never what arrives afterwards, and every request
/// it answers is written to the ledger as its own decision, made by the person
/// (CLAUDE.md rule 3).
///
/// "The same thing" is strict: the same tool, the **whole** input byte for byte, and the
/// same directory, because a command that is routine in one checkout can be the opposite
/// in another. Plans and questions never batch.
public static class ApprovalBatch
{
    /// What two requests must share to be answered together; null when `r` never batches.
    public static string? Key(ApprovalRequest r, string sessionCwd = "")
    {
        if (r.IsPlanRequest || r.Questions is not null || r.ToolName.Length == 0) return null;
        var input = r.ToolInputPretty.Length == 0 ? r.Display : r.ToolInputPretty;
        if (input.Length == 0) return null;
        var cwd = r.Cwd.Length == 0 ? sessionCwd : r.Cwd;
        if (cwd.Length == 0) return null;
        return string.Join("\0", r.ToolName, cwd, input);
    }

    /// Every pending request that asks what `r` asks, `r` included, oldest first — or
    /// just `[r]` when nothing else does.
    public static IReadOnlyList<ApprovalRequest> Alike(ApprovalRequest r, IReadOnlyList<ApprovalRequest> pending,
                                                       Func<ApprovalRequest, string>? cwd = null)
    {
        cwd ??= _ => "";
        if (Key(r, cwd(r)) is not { } k) return new[] { r };
        var same = pending.Where(q => Key(q, cwd(q)) == k).ToList();
        var all = same.Any(q => q.Identity == r.Identity) ? same : new[] { r }.Concat(same).ToList();
        return all.OrderBy(q => q.Ts).ToList();
    }

    /// The requests to answer when the click lands: those that were on screen and are
    /// still waiting. A request that arrived after the button was drawn was never seen.
    public static IReadOnlyList<ApprovalRequest> StillPending(IEnumerable<string> shown, IReadOnlyList<ApprovalRequest> pending)
    {
        var ids = shown.ToHashSet();
        return pending.Where(q => ids.Contains(q.Identity)).ToList();
    }

    /// "Allow all 3".
    public static string Title(int count) => $"Allow all {count}";
}
