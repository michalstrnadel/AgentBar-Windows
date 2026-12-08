using AgentBar.Core.Blast;
using AgentBar.Core.Ledger;
using AgentBar.Core.Requests;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;

namespace AgentBar.Core.Integration;

// The decisions area, plugged into the surfaces' seams (`Seams.*`). The island and the
// tray were ported against small interfaces with null objects behind them; these are the
// real units behind those interfaces, adapted and nothing more. None of them answers
// anything: they report (chips, the past, a line) or record what a click already did.

/// `BlastRadius.Chips`, in the surfaces' vocabulary: the kind as the macOS raw value
/// (`outsideRepo`), the severity as the seam's enum.
public sealed class BlastRadiusSeam : IBlastRadius
{
    public IReadOnlyList<BlastChip> Chips(ApprovalRequest request, string cwd) =>
        BlastRadius.Chips(request, cwd).Select(Convert).ToList();

    public static BlastChip Convert(BlastRadius.Chip c) =>
        new(RawKind(c.Kind), c.Label, (BlastSeverity)(int)c.Severity);

    /// `PipesToShell` → `pipesToShell`, the spelling the macOS `Kind` raw values use.
    public static string RawKind(BlastRadius.Kind k)
    {
        var name = k.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }
}

/// The decision ledger behind an approval card: `Record` after an answer reached disk,
/// `Past` for "Allowed 23× here", and the Today line's "18 answered · …".
public sealed class DecisionLedgerSeam : IDecisionLedger
{
    private readonly DecisionLedger _ledger;
    private readonly Func<IReadOnlyList<DecisionLedger.Record>> _records;

    public DecisionLedgerSeam(DecisionLedger? ledger = null, Func<IReadOnlyList<DecisionLedger.Record>>? records = null)
    {
        _ledger = ledger ?? DecisionLedger.Shared;
        _records = records ?? (() => DecisionLedger.Cached());
    }

    public void Record(string decision, ApprovalRequest request, Session? session, string via) =>
        _ledger.RecordDecision(decision, request, session, via);

    /// What you did about this exact prompt before (`IslandApprovalView` on macOS): the
    /// hint is absent below two, the Always nudge needs Claude Code's own rule and a
    /// clean record, and the rule offer is a link the person still has to follow.
    public ApprovalPast Past(ApprovalRequest request, string cwd, bool hasRule)
    {
        var shape = DecisionLedger.Shape(request);
        var s = DecisionLedger.SummaryOf(shape, cwd, _records());
        return new ApprovalPast(DecisionLedger.Hint(s),
                                DecisionLedger.ShouldPromoteAlways(s, hasRule),
                                DecisionLedger.RuleOffer(s, shape, cwd));
    }

    public string? WaitingLine(DateTimeOffset now) => WaitingLine(_records(), now, TimeZoneInfo.Local);

    /// "18 answered · 3 by your rules · they waited 34m on you" — null on a day with
    /// none, because a zero here is an absence and not a result.
    ///
    /// The two counts are kept apart rather than added up. "18 answered" that quietly
    /// included six a rule made would be the wrong number in the one place somebody
    /// would repeat it, and how much of a day AgentBar handled without asking is exactly
    /// the thing a person should be able to watch.
    public static string? WaitingLine(IReadOnlyList<DecisionLedger.Record> records, DateTimeOffset now, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var midnight = new DateTimeOffset(local.Date, local.Offset);
        var start = midnight.ToUnixTimeMilliseconds() / 1000.0;
        var until = now.ToUnixTimeMilliseconds() / 1000.0;
        var day = DecisionLedger.Waiting(records, start, until);
        var byRules = DecisionLedger.ByRules(records, start, until);
        if (day.Answered <= 0 && byRules <= 0) return null;
        var parts = new List<string>();
        if (day.Answered > 0) parts.Add($"{day.Answered} answered");
        if (byRules > 0) parts.Add($"{byRules} by your rules");
        var text = string.Join(" · ", parts);
        if (day.Waited >= 60) text += $" · they waited {Duration(day.Waited)} on you";
        return text;
    }

    /// "<1m", "34m", "2h", "2h 10m" — `HistoryDigest.duration` on macOS.
    public static string Duration(double seconds)
    {
        var s = (int)Math.Max(0, seconds);
        if (s < 60) return "<1m";
        if (s < 3600) return $"{s / 60}m";
        int h = s / 3600, m = s % 3600 / 60;
        return m == 0 ? $"{h}h" : $"{h}h {m}m";
    }
}

/// "Try an approval" behind the surfaces: `AgentActions` hands a demo answer here before
/// any answer path, so nothing is written and nothing runs.
public sealed class DemoApprovalSeam : IDemoApproval
{
    private readonly DemoApproval _demo;
    public DemoApprovalSeam(DemoApproval? demo = null) { _demo = demo ?? DemoApproval.Shared; }

    public bool IsDemo(Session session) => DemoApproval.IsDemo(session);
    public bool IsDemo(ApprovalRequest request) => DemoApproval.IsDemo(request);
    public void Finish(string behavior) => _demo.Finish(behavior);
}
