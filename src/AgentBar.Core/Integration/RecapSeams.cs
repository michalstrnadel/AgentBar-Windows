using AgentBar.Core.Blast;
using AgentBar.Core.Ledger;
using AgentBar.Core.Recap;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;
using AgentBar.Core.Usage;

namespace AgentBar.Core.Integration;

// The recap and usage units, plugged into the surfaces' seams (`Seams.History`,
// `Seams.Usage`) and into each other (the ledger feeds Your Day, BlastRadius names the
// riskiest command on its receipt). Adapters and nothing more: none of them opens,
// answers or writes anything.

/// "What finished today" for the menu's Today row, the island's ⋯ menu and the day
/// strip: `HistoryDigest` over `history.jsonl`.
public sealed class HistoryDigestSeam : IHistoryDigest
{
    private readonly Func<IReadOnlyList<HistoryStore.Record>> _records;
    private readonly Func<double> _now;

    public HistoryDigestSeam(Func<IReadOnlyList<HistoryStore.Record>>? records = null, Func<double>? now = null)
    {
        _records = records ?? (() => HistoryStore.Cached());
        _now = now ?? Session.UnixNow;
    }

    public (string Headline, IReadOnlyList<HistoryLine> Entries) Today()
    {
        var (summary, entries) = HistoryDigest.Today(_records(), _now());
        var lines = entries.Select(e => new HistoryLine(
            e.Agent, e.AgentName.Length > 0 ? e.AgentName : e.ResolvedAgent.Name,
            HistoryDigest.Line(e), e.Cwd, e.Failed, e.Worked)).ToList();
        return (HistoryDigest.Headline(summary), lines);
    }

    /// The provider of the session that ended last, for the quota line at rest: the line
    /// keeps showing what was just in use rather than blinking out (`UsageCenter.Relevant`).
    public string? LastUsedProvider()
    {
        var last = _records().Where(r => UsageCenter.Provider(r.Agent) is not null)
                             .MaxBy(r => r.EndedAt);
        return last is null ? null : UsageCenter.Provider(last.Agent);
    }
}

/// What each provider has left, in the meter's rows: `UsageMeterRows.Rows` over
/// `UsageCenter`'s readings, one seam row per meter row. A row with no meter (a provider
/// that publishes no ceiling, a note, the pace sentence) carries its words and no bar.
public sealed class UsageCenterSeam : IUsageCenter
{
    private readonly Func<IReadOnlyList<UsageCenter.Reading>> _readings;

    public UsageCenterSeam(Func<IReadOnlyList<UsageCenter.Reading>>? readings = null)
    {
        _readings = readings ?? (() => UsageCenter.Shared.Readings);
    }

    public IReadOnlyList<UsageReading> Readings() => Convert(_readings());

    public static IReadOnlyList<UsageReading> Convert(IReadOnlyList<UsageCenter.Reading> readings, UsagePace? pace = null)
    {
        var outp = new List<UsageReading>();
        foreach (var r in readings)
        {
            foreach (var row in UsageMeterRows.Rows(new[] { r }, pace))
            {
                var label = string.Join(" ", new[] { row.Provider, row.Window }.Where(x => x.Length > 0));
                var tint = row.Warn ? Palette.AmberDot
                    : row.Used is { } u ? UsageMeterRows.FillFor(u) switch
                    {
                        UsageMeterRows.MeterFill.Red => Palette.SoftRed,
                        UsageMeterRows.MeterFill.Amber => Palette.AmberDot,
                        _ => 0u,
                    } : 0u;
                outp.Add(new UsageReading(r.Provider, label, (row.Used ?? 0) / 100.0, row.Trailing,
                                          Tint: tint, HasMeter: row.Used is not null));
            }
        }
        return outp;
    }

    public string? ProviderForAgent(string agentId) => UsageCenter.Provider(agentId);

    /// `UsageCenter.Relevant` decides which providers: the ones running, any about to
    /// run out, and at rest the last one used. Every row of a chosen provider stays.
    public IReadOnlyList<UsageReading> Relevant(IReadOnlyList<UsageReading> all, IReadOnlySet<string> active, string? lastUsed)
    {
        var keep = UsageCenter.Relevant(_readings(), active, lastUsed).Select(r => r.Provider).ToHashSet(StringComparer.Ordinal);
        return all.Where(r => keep.Contains(r.Provider)).ToList();
    }
}

/// The decision ledger as Your Day reads it, and BlastRadius as its receipt does.
public static class RecapLedger
{
    /// Every ledger row, mapped to the fields the recap reads (the names are the same).
    public static IReadOnlyList<LedgerEntry> Entries(IReadOnlyList<DecisionLedger.Record>? records = null) =>
        (records ?? DecisionLedger.Cached()).Select(Entry).ToList();

    public static LedgerEntry Entry(DecisionLedger.Record r) => new()
    {
        Ts = r.Ts, Agent = r.Agent, SessionId = r.SessionId, Cwd = r.Cwd, Tool = r.Tool,
        Shape = r.Shape, Display = r.Display, Decision = r.Decision, Waited = r.Waited,
        Via = r.Via, By = r.By,
    };

    /// What a stopped command could reach, most severe first, without the "cut off"
    /// chip — a receipt names what the command does, not how much of it was shown.
    public static IReadOnlyList<Reach> Reach(string command, string cwd) =>
        BlastRadius.Ordered(BlastRadius.CommandChips(command, cwd))
            .Where(c => c.Kind != BlastRadius.Kind.Truncated)
            .Select(c => new Reach(c.Label, (ReachSeverity)(int)c.Severity))
            .ToList();

    /// The ledger's chain head at the period's end and how it verifies, for the Trust
    /// Receipt. Reads and checks the file; never writes it.
    public static LedgerStamp? Stamp(double start, double end)
    {
        var report = LedgerSeal.Shared.Verify(DecisionLedger.FileUrl);
        return LedgerVerify.StampOf(report, start, end) is { } s
            ? new LedgerStamp((LedgerStatus)(int)s.Status, s.Head, s.Rows, s.Sealed, s.BrokenAt)
            : null;
    }

    /// Plugs the ledger into the recap: Your Day's decisions, its receipt's riskiest
    /// command and the year's day lines.
    public static void Wire()
    {
        DayWrap.DefaultReach = Reach;
        RecapWiring.Ledger = () => Entries();
    }
}
