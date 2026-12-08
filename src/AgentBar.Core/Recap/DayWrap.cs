using System.Globalization;
using AgentBar.Core.Awake;
using AgentBar.Core.Sessions;
using AgentBar.Core.Text;
using AgentBar.Core.Usage;

namespace AgentBar.Core.Recap;

/// Which recap: Swift's `DayWrap.Range`. A top-level enum here because C# cannot have a
/// nested type and a property both called `Range` on one class.
public enum WrapRange { Today, Week, Month }

public static class WrapRanges
{
    /// The three the window's range control offers, in its order.
    public static readonly IReadOnlyList<WrapRange> All = new[] { WrapRange.Today, WrapRange.Week, WrapRange.Month };

    public static string Title(this WrapRange r) => r switch
    {
        WrapRange.Today => "Your day",
        WrapRange.Week => "Your week",
        _ => "Your month",
    };

    /// How many days it covers, ending today.
    public static int Days(this WrapRange r) => r switch { WrapRange.Today => 1, WrapRange.Week => 7, _ => 30 };

    /// "today", "this week", "this month" — the end of a persona's sentence.
    public static string Phrase(this WrapRange r) => r switch
    {
        WrapRange.Today => "today",
        WrapRange.Week => "this week",
        _ => "this month",
    };

    /// Swift's `rawValue`: "today", "week", "month".
    public static string RawValue(this WrapRange r) => r switch
    {
        WrapRange.Today => "today",
        WrapRange.Week => "week",
        _ => "month",
    };

    /// The recap an `agentbar://day|week|month` link names (`URLCommands`); null for
    /// any other host. `year` is Wrapped, not a range, and is not answered here.
    public static WrapRange? FromLinkHost(string host) => host switch
    {
        "day" => WrapRange.Today,
        "week" => WrapRange.Week,
        "month" => WrapRange.Month,
        _ => null,
    };
}

/// `BlastRadius.Severity`, for the receipt's riskiest stopped command. Kept here so the
/// recap does not depend on the BlastRadius port; the host maps one to the other.
public enum ReachSeverity { Low = 0, Medium = 1, High = 2 }

/// One `BlastRadius.Chip` as the recap needs it: its label and severity.
public readonly record struct Reach(string Label, ReachSeverity Severity);

/// What a Bash command could reach: `BlastRadius.ordered(BlastRadius.commandChips(command,
/// cwd))` without the `.truncated` chip, most severe first. The host wires this to the
/// BlastRadius port (`DayWrap.DefaultReach`); with none wired, no command is called risky.
public delegate IReadOnlyList<Reach> ReachOf(string command, string cwd);

/// One `DecisionLedger.Record`, with only the fields the recap reads. The host maps the
/// ledger's rows into these (the field names are the same), so this unit does not depend
/// on the ledger port.
public sealed record LedgerEntry
{
    public double Ts { get; init; }
    public string Agent { get; init; } = "";
    public string SessionId { get; init; } = "";
    public string Cwd { get; init; } = "";
    public string Tool { get; init; } = "";
    public string Shape { get; init; } = "";
    public string Display { get; init; } = "";
    /// allow | always | deny | defer | answer | watch
    public string Decision { get; init; } = "";
    public double Waited { get; init; }
    /// app | cli | rule | claude
    public string Via { get; init; } = "";
    /// For a `claude` row: rule | mode | hook | auto.
    public string By { get; init; } = "";

    /// Whether a person made this decision (`DecisionLedger.Record.isPersonal`).
    public bool IsPersonal => Via != "rule" && Via != "claude";

    /// A call Claude Code's auto mode refused.
    public bool IsAutoRefusal => Via == "claude" && By == "auto" && Decision == "deny";

    /// How many decisions in a span were made by a rule rather than by a person
    /// (`DecisionLedger.byRules`).
    public static int ByRules(IEnumerable<LedgerEntry> records, double since, double until) =>
        records.Count(r => r.Ts >= since && r.Ts <= until && r.Via == "rule" && r.Decision != "watch");

    /// What auto mode refused over a span (`DecisionLedger.autoRefusals`).
    public static AutoRefusals AutoRefusalsIn(IEnumerable<LedgerEntry> records, double since, double until)
    {
        var count = 0;
        var shapes = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var r in records)
        {
            if (!(r.Ts >= since && r.Ts <= until && r.IsAutoRefusal)) continue;
            count++;
            if (r.Shape.Length > 0) shapes[r.Shape] = shapes.GetValueOrDefault(r.Shape) + 1;
        }
        var out_ = new AutoRefusals { Count = count };
        // The most, and of equals the first by name.
        if (shapes.Count > 0)
        {
            var best = shapes.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).First();
            out_ = out_ with { Top = best.Key, TopCount = best.Value };
        }
        return out_;
    }
}

/// What auto mode refused over a span: how many, and the shape it refused most with its
/// count. Counted beside your answers and your rules' and never inside either.
public record struct AutoRefusals
{
    public int Count { get; set; }
    public string Top { get; set; }
    public int TopCount { get; set; }

    public AutoRefusals() { Count = 0; Top = ""; TopCount = 0; }

    /// "auto mode refused 14 (curl 12×)", or "" when it refused nothing.
    public readonly string Phrase
    {
        get
        {
            if (Count <= 0) return "";
            var most = TopCount > 1 && Top.Length > 0 ? $" ({Readable(Top)} {TopCount}×)" : "";
            return $"auto mode refused {Count}" + most;
        }
    }

    /// `RulesView.readable`: "bash:curl" reads "curl", "edit:foo" reads "edit foo".
    public static string Readable(string shape)
    {
        var colon = shape.IndexOf(':');
        if (colon < 0) return shape;
        var kind = shape[..colon];
        var rest = shape[(colon + 1)..];
        return kind == "bash" ? rest : $"{kind} {rest}";
    }
}

/// `LedgerVerify.Status`.
public enum LedgerStatus { Empty, Intact, Partial, Broken }

/// `LedgerVerify.Stamp`: the decision record's chain head at the period's end and how it
/// verifies, for the Trust Receipt. The host maps the LedgerVerify port's stamp to this.
public sealed record LedgerStamp(LedgerStatus Status, string Head, int Rows, int Sealed, int? BrokenAt);

/// Local-calendar arithmetic over Unix seconds, the way the Swift used `Calendar`.
public static class RecapTime
{
    public static DateTimeOffset FromUnix(double t) =>
        DateTimeOffset.UnixEpoch.AddTicks((long)Math.Round(t * TimeSpan.TicksPerSecond));

    public static double Unix(DateTimeOffset d) =>
        (d.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / (double)TimeSpan.TicksPerSecond;

    /// `t` on the wall clock of `zone`.
    public static DateTimeOffset Local(double t, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(FromUnix(t), zone);

    /// `calendar.startOfDay(for:)`.
    public static double StartOfDay(double t, TimeZoneInfo zone) =>
        Unix(WeightReader.DayBounds(FromUnix(t), zone).Start);

    /// `calendar.date(byAdding: .day, value: n, to: startOfDay(t))`.
    public static double AddDays(double t, int n, TimeZoneInfo zone) =>
        Unix(WeightReader.AtLocal(Local(t, zone).DateTime.Date.AddDays(n), zone));

    /// The local wall time `wall` in `zone`, as Unix seconds.
    public static double At(DateTime wall, TimeZoneInfo zone) => Unix(WeightReader.AtLocal(wall, zone));

    public static int Hour(double t, TimeZoneInfo zone) => Local(t, zone).Hour;

    /// Where the local hour holding `t` ends (`calendar.dateInterval(of: .hour, for:)`).
    public static double HourEnd(double t, TimeZoneInfo zone)
    {
        var l = Local(t, zone);
        var into = l.Minute * 60 + l.Second + (l.Ticks % TimeSpan.TicksPerSecond) / (double)TimeSpan.TicksPerSecond;
        return t - into + 3_600;
    }

    /// English date text, like a `DateFormatter` with `en_US` (`EEEE`, `d MMM`, …).
    public static string Format(double t, string format, TimeZoneInfo zone) =>
        Local(t, zone).ToString(format, En);

    public static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-US");

    /// Swift's `x.rounded()`: half away from zero.
    public static int Round(double x) => (int)Math.Round(x, MidpointRounding.AwayFromZero);
}

/// Your day — or week — with your agents, as a handful of facts on one card.
///
/// The recap's model, and only that: pure functions over records already loaded
/// from `history.jsonl` and `decisions.jsonl`, so every number on the cards can be
/// tested and none of them is computed in a view. It follows `HistoryDigest`'s
/// rules, because a recap is the place a number is most likely to be quoted:
/// a figure measured on some sessions says so ("across 4"), a fact with nothing
/// behind it gets no row, and nothing is ever estimated to fill a gap.
///
/// A value type in Swift; here a record whose copy (`with { }` or `Copy()`) is
/// independent of the original, and whose equality is the Swift `==`.
public sealed record DayWrap
{
    public sealed record AgentShare(string Id, string Name, double Seconds, int Sessions);

    public sealed record ProjectShare(string Name, double Seconds, int Sessions);

    public sealed record LongestRun(string Agent, string Project, string Task, double Seconds)
    {
        /// The prompt the run started from, or its last label — "" when neither: `Task`.
        /// Which session, and when the stretch began — for going back to it.
        public string SessionId { get; init; } = "";
        public double From { get; init; }
        public string Cwd { get; init; } = "";
    }

    public record struct WaitStats
    {
        /// Decisions you made yourself, and how long agents sat waiting on them.
        public int Answered { get; set; }
        public double Waited { get; set; }
        /// Decisions a rule you wrote made for you.
        public int ByRules { get; set; }
        /// What Claude Code's auto mode refused. Neither yours nor your rules'.
        public AutoRefusals AutoRefused { get; set; }
        public double? Fastest { get; set; }
        public double? Median { get; set; }

        public WaitStats() { Answered = 0; Waited = 0; ByRules = 0; AutoRefused = new AutoRefusals(); Fastest = null; Median = null; }
    }

    public sealed record ToolCount(string Name, int Count);

    /// A stopped Bash command and what `BlastRadius` says it could reach. Read off
    /// the ledger's `display`, which is cut at about 60 characters, so the reach
    /// is a lower bound: the part that was cut could only have reached further.
    public sealed record Riskiest
    {
        public string Command { get; init; } = "";
        /// `BlastRadius` labels, most severe first: "pipes into a shell", "network".
        public IReadOnlyList<string> Reaches { get; init; } = Array.Empty<string>();
        public ReachSeverity Severity { get; init; }
        /// The ledger kept only the start of the command.
        public bool Cut { get; init; }
        /// Who stopped it: "you", "your rule", "auto mode", "a Claude Code rule", "a hook", "Claude Code".
        public string By { get; init; } = "";
        public double Ts { get; init; }

        public bool Equals(Riskiest? o) => o is not null && Command == o.Command && Reaches.SequenceEqual(o.Reaches)
            && Severity == o.Severity && Cut == o.Cut && By == o.By && Ts.Equals(o.Ts);
        public override int GetHashCode() => HashCode.Combine(Command, Severity, Cut, By, Ts);
    }

    /// The Trust Receipt: what the agents did and what was decided about it, as
    /// a till would print it. Every count is measured or absent, like the card's.
    public sealed record ReceiptData
    {
        /// Tool calls by name, most first — from the sessions whose transcript
        /// says (`ToolsMeasured`), never estimated for the rest.
        public IReadOnlyList<ToolCount> Tools { get; init; } = Array.Empty<ToolCount>();
        public int ToolCalls { get; init; }
        public int ToolsMeasured { get; init; }
        /// What the sessions cost at API prices, summed over the `CostMeasured`
        /// ones that carry a number (`HistoryStore.Record.CostUsd`).
        public double Cost { get; init; }
        public int CostMeasured { get; init; }
        /// Your own answers: yes (`allow`, `always`) and no.
        public int Approvals { get; init; }
        public int Denials { get; init; }
        /// What Claude Code refused by its own settings — a deny rule, the mode —
        /// before anybody was asked. Auto mode's refusals are `Waits.AutoRefused`.
        public int ClaudeStopped { get; init; }
        /// The most far-reaching command that was stopped — by you, a rule, or
        /// auto mode. Null when nothing stopped reached anything.
        public Riskiest? Riskiest { get; init; }

        public bool Equals(ReceiptData? o) => o is not null && Tools.SequenceEqual(o.Tools) && ToolCalls == o.ToolCalls
            && ToolsMeasured == o.ToolsMeasured && Cost.Equals(o.Cost) && CostMeasured == o.CostMeasured
            && Approvals == o.Approvals && Denials == o.Denials && ClaudeStopped == o.ClaudeStopped
            && Equals(Riskiest, o.Riskiest);
        public override int GetHashCode() => HashCode.Combine(ToolCalls, Cost, Approvals, Denials, ClaudeStopped);
    }

    /// One agent's share of a day, for the skyline's stacked columns.
    public sealed record Slice(string Agent, double Seconds);

    /// `Symbol` is the SF Symbol name the Mac card carried; kept as an identifier the
    /// WPF side may map to a glyph of its own.
    public sealed record PersonaLine(string Title, string Reason, string Symbol);

    public sealed record Moment(double Ts, double Waited, bool ByRule);

    public WrapRange Range { get; set; }
    public double Start { get; set; }
    public double End { get; set; }
    /// The zone the recap's days and clocks are read in. The Mac's renderers read the
    /// system's current zone; here the card uses the zone the recap was made in, which
    /// is the same thing in the app and a fixed one in tests.
    public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Local;

    public int Sessions { get; set; }
    public int Failed { get; set; }
    /// Time agents spent working ("agent time"), summed over the `Timed` sessions
    /// whose working stretches are known (`WorkSpans`) — not how long their windows
    /// were open. Two agents working for an hour each is two hours of it.
    public double AgentSeconds { get; set; }
    public int Timed { get; set; }
    /// Wall-clock time with at least one agent running — the union of the spans.
    public double BusySeconds { get; set; }
    public long Tokens { get; set; }
    public int TokensMeasured { get; set; }
    /// How long Keep PC Awake held the PC up in the range (`AwakeLog`), and how
    /// much of that was "while agents work".
    public double KeptAwake { get; set; }
    public double KeptAwakeForAgents { get; set; }

    /// Agent time per bin: 24 hours for a day, 7 days for a week. Equal length.
    public IReadOnlyList<double> Bins { get; set; } = Array.Empty<double>();
    /// The agent with the most time in each bin, "" for an empty one.
    public IReadOnlyList<string> BinAgents { get; set; } = Array.Empty<string>();
    /// What *you* did in each bin: prompts typed and requests answered.
    public IReadOnlyList<int> YouBins { get; set; } = Array.Empty<int>();
    /// Prompts typed in the range, where the agent records them (Claude Code).
    public int Prompts { get; set; }

    /// The bin with the most agent work; null when empty.
    public int? BusiestBin => FirstMax(Bins.Select(b => b).ToList());
    /// The bin with the most of you; null when empty.
    public int? YourBin => FirstMax(YouBins.Select(b => (double)b).ToList());

    private static int? FirstMax(IReadOnlyList<double> xs)
    {
        if (xs.Count == 0) return null;
        var best = 0;
        for (var i = 1; i < xs.Count; i++) if (xs[best] < xs[i]) best = i;
        return xs[best] > 0 ? best : null;
    }

    public IReadOnlyList<AgentShare> Agents { get; set; } = Array.Empty<AgentShare>();
    public IReadOnlyList<ProjectShare> Projects { get; set; } = Array.Empty<ProjectShare>();
    public LongestRun? Longest { get; set; }

    public int FilesChanged { get; set; }
    public int LinesAdded { get; set; }
    public int LinesRemoved { get; set; }
    /// How many sessions the line counts come from.
    public int ChangeMeasured { get; set; }

    public WaitStats Waits { get; set; } = new();
    /// Every decision in the range, as a moment on the day: when, how long it had
    /// waited, and whether a rule made it. Not drawn; the card's "you" dots come
    /// from `YouBins`.
    public IReadOnlyList<Moment> Moments { get; set; } = Array.Empty<Moment>();
    /// Two sessions that edited one file minutes apart (`Flyby`), oldest first.
    public IReadOnlyList<Flyby.Crossing> Crossings { get; set; } = Array.Empty<Flyby.Crossing>();
    public ReceiptData Receipt { get; set; } = new();
    /// The decision record's chain head at the period's end and how it verifies,
    /// for the Trust Receipt. Null when nothing in the ledger is linked yet, and in
    /// every recap made from rows rather than from the file.
    public LedgerStamp? Ledger { get; set; }
    /// Each bin's agent time by agent, in the order of `Agents` — the skyline's
    /// stacks. Empty bins are empty lists.
    public IReadOnlyList<IReadOnlyList<Slice>> Stacks { get; set; } = Array.Empty<IReadOnlyList<Slice>>();
    /// Agent time between 22:00 and 05:00 local, and how much of it had two or
    /// more agents at work at once (`NightPeak` at most).
    public double NightSeconds { get; set; }
    public double NightTogether { get; set; }
    public int NightPeak { get; set; }
    /// Of the sessions whose prompts are known (Claude Code's transcript): the
    /// longest stretch agents worked with no prompt or answer from you, and all
    /// the work done more than ten minutes after you last touched anything.
    public double HandsOffLongest { get; set; }
    public double HandsOffAt { get; set; }
    public double HandsOffSeconds { get; set; }
    /// The busy time those figures are measured against.
    public double HandsOffOf { get; set; }
    /// Test runs that went green after a red one, and pull requests opened —
    /// each session's own count (`comebacks`), summed.
    public int Comebacks { get; set; }
    /// The most sessions running at once, and the first moment it happened.
    public int Peak { get; set; }
    public double PeakAt { get; set; }
    public double FirstStart { get; set; }
    public double LastEnd { get; set; }

    /// Week and month: the day with the most agent time.
    public (double Start, double Seconds)? BestDay
    {
        get
        {
            if (Range == WrapRange.Today || Bins.Count == 0) return null;
            var i = 0;
            for (var j = 1; j < Bins.Count; j++) if (Bins[i] < Bins[j]) i = j;
            return Bins[i] > 0 ? (BinStart(i), Bins[i]) : null;
        }
    }

    public PersonaLine Persona { get; set; } = new("The Builder", "", "hammer.fill");

    public bool IsEmpty => Sessions == 0;
    /// Still being added up. A card that is drawn before the numbers are in must
    /// say so — drawn as an empty recap it read "A quiet day" under the date of
    /// 1 January 1970 for as long as a long transcript took to read.
    public bool Pending { get; set; }

    public AgentShare? TopAgent => Agents.Count > 0 ? Agents[0] : null;

    public DayWrap() { }

    /// A copy that shares nothing mutable with this one.
    private DayWrap(DayWrap o)
    {
        Range = o.Range; Start = o.Start; End = o.End; Zone = o.Zone;
        Sessions = o.Sessions; Failed = o.Failed; AgentSeconds = o.AgentSeconds; Timed = o.Timed;
        BusySeconds = o.BusySeconds; Tokens = o.Tokens; TokensMeasured = o.TokensMeasured;
        KeptAwake = o.KeptAwake; KeptAwakeForAgents = o.KeptAwakeForAgents;
        Bins = o.Bins.ToList(); BinAgents = o.BinAgents.ToList(); YouBins = o.YouBins.ToList(); Prompts = o.Prompts;
        Agents = o.Agents.ToList(); Projects = o.Projects.ToList(); Longest = o.Longest;
        FilesChanged = o.FilesChanged; LinesAdded = o.LinesAdded; LinesRemoved = o.LinesRemoved;
        ChangeMeasured = o.ChangeMeasured; Waits = o.Waits; Moments = o.Moments.ToList(); Crossings = o.Crossings.ToList();
        Receipt = o.Receipt; Ledger = o.Ledger; Stacks = o.Stacks.Select(s => (IReadOnlyList<Slice>)s.ToList()).ToList();
        NightSeconds = o.NightSeconds; NightTogether = o.NightTogether; NightPeak = o.NightPeak;
        HandsOffLongest = o.HandsOffLongest; HandsOffAt = o.HandsOffAt; HandsOffSeconds = o.HandsOffSeconds;
        HandsOffOf = o.HandsOffOf; Comebacks = o.Comebacks; Peak = o.Peak; PeakAt = o.PeakAt;
        FirstStart = o.FirstStart; LastEnd = o.LastEnd; Persona = o.Persona; Pending = o.Pending;
    }

    public DayWrap Copy() => new(this);

    /// The Swift `==`: the fields a card shows.
    public bool Equals(DayWrap? b)
    {
        if (b is null) return false;
        if (ReferenceEquals(this, b)) return true;
        return Range == b.Range && Start.Equals(b.Start) && End.Equals(b.End) && Sessions == b.Sessions
            && AgentSeconds.Equals(b.AgentSeconds) && Agents.SequenceEqual(b.Agents) && Projects.SequenceEqual(b.Projects)
            && Equals(Longest, b.Longest) && Waits.Equals(b.Waits) && Peak == b.Peak
            && Persona == b.Persona && Bins.SequenceEqual(b.Bins) && KeptAwake.Equals(b.KeptAwake)
            && Receipt == b.Receipt && Crossings.SequenceEqual(b.Crossings)
            && Stacks.Count == b.Stacks.Count && Stacks.Zip(b.Stacks).All(p => p.First.SequenceEqual(p.Second))
            && NightSeconds.Equals(b.NightSeconds) && NightTogether.Equals(b.NightTogether)
            && HandsOffLongest.Equals(b.HandsOffLongest) && HandsOffSeconds.Equals(b.HandsOffSeconds)
            && Comebacks == b.Comebacks;
    }

    public override int GetHashCode() => HashCode.Combine(Range, Start, End, Sessions, AgentSeconds, Peak);

    /// The card shown while the real one is read: the right dates, no numbers.
    public static DayWrap Placeholder(WrapRange range, double? now = null, TimeZoneInfo? zone = null)
    {
        var z = zone ?? TimeZoneInfo.Local;
        var (start, end) = Span(range, now ?? Session.UnixNow(), z);
        return new DayWrap { Range = range, Start = start, End = end, Zone = z, Pending = true };
    }

    /// Where bin `i` starts.
    public double BinStart(int i) => Start + i * BinLength;

    public double BinLength => Range == WrapRange.Today ? 3_600 : 86_400;

    /// What every `Make` without an explicit `reach` reads a stopped command's reach
    /// with. The host sets it once, to the BlastRadius port; null says nothing is risky.
    public static ReachOf? DefaultReach { get; set; }

    // MARK: - Building

    /// The span a range covers: today from local midnight, a week as the seven days
    /// ending today, a month as the thirty. All end at `now` — a recap is of what
    /// has happened.
    public static (double Start, double End) Span(WrapRange range, double now, TimeZoneInfo? zone = null)
    {
        var z = zone ?? TimeZoneInfo.Local;
        var midnight = RecapTime.StartOfDay(now, z);
        return range == WrapRange.Today ? (midnight, now) : (RecapTime.AddDays(midnight, -(range.Days() - 1), z), now);
    }

    private readonly record struct SpanOf(HistoryStore.Record R, double From, double To);

    public static DayWrap Make(WrapRange range,
                               IReadOnlyList<HistoryStore.Record> history,
                               IReadOnlyList<LedgerEntry> ledger,
                               IReadOnlyDictionary<string, WorkSpans.Read>? work = null,
                               IReadOnlyDictionary<string, IReadOnlyList<WorkSpans.Edit>>? edits = null,
                               IReadOnlyList<AwakeLog.Stretch>? awake = null,
                               double? now = null,
                               TimeZoneInfo? zone = null,
                               ReachOf? reach = null)
    {
        var z = zone ?? TimeZoneInfo.Local;
        work ??= new Dictionary<string, WorkSpans.Read>();
        edits ??= new Dictionary<string, IReadOnlyList<WorkSpans.Edit>>();
        var (start, end) = Span(range, now ?? Session.UnixNow(), z);
        var w = new DayWrap { Range = range, Start = start, End = end, Zone = z };
        var held = AwakeLog.Total(awake ?? Array.Empty<AwakeLog.Stretch>(), RecapTime.FromUnix(start),
                                  RecapTime.FromUnix(Math.Max(start, end)));
        w.KeptAwake = held.All;
        w.KeptAwakeForAgents = held.Agents;
        var records = history.Where(r => r.EndedAt >= start && r.EndedAt <= end).ToList();
        var (summary, _) = HistoryDigest.Digest(records, start, end);
        w.Sessions = summary.Sessions;
        w.Failed = summary.Failed;
        w.Tokens = summary.Tokens;
        w.TokensMeasured = summary.TokensMeasured;

        // The stretches each session was actually working, clipped to the range:
        // the transcript's when there is one, else what AgentBar saw. A session
        // with neither is counted but untimed — never given its window's span.
        var spans = new List<SpanOf>();
        var timedIDs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in records)
        {
            IReadOnlyList<WorkSpans.Span>? known = work.TryGetValue(r.SessionId, out var read) ? read.Spans : r.Spans;
            if (known is null) continue;
            timedIDs.Add(r.SessionId);
            foreach (var s in WorkSpans.Clipped(known, start, end)) spans.Add(new SpanOf(r, s.Start, s.End));
        }
        w.Timed = timedIDs.Count;
        w.AgentSeconds = spans.Sum(s => s.To - s.From);
        w.FirstStart = spans.Count > 0 ? spans.Min(s => s.From) : 0;
        w.LastEnd = records.Count > 0 ? records.Max(r => r.EndedAt) : 0;

        // The union, and the peak, in one sweep over the edges.
        var edges = new List<(double T, int D)>();
        foreach (var s in spans) { edges.Add((s.From, 1)); edges.Add((s.To, -1)); }
        // An end before a start at the same instant: back-to-back is not overlap.
        edges.Sort((a, b) => a.T == b.T ? a.D.CompareTo(b.D) : a.T.CompareTo(b.T));
        int running = 0;
        double openedAt = 0, last = 0;
        foreach (var (t, d) in edges)
        {
            // Between two edges the count holds: two or more at night is the
            // night shift, and it counts only the night part of the stretch.
            if (running >= 2 && t > last)
            {
                var night = NightSecondsOf(last, t, z);
                if (night > 0) { w.NightTogether += night; w.NightPeak = Math.Max(w.NightPeak, running); }
            }
            last = t;
            if (running == 0 && d > 0) openedAt = t;
            running += d;
            if (running > w.Peak) { w.Peak = running; w.PeakAt = t; }
            if (running == 0) w.BusySeconds += t - openedAt;
        }
        w.NightSeconds = spans.Sum(s => NightSecondsOf(s.From, s.To, z));

        // Bins, with each one's dominant agent.
        var count = range == WrapRange.Today ? 24 : range.Days();
        var bins = new double[count];
        var perBin = Enumerable.Range(0, count).Select(_ => new Dictionary<string, double>(StringComparer.Ordinal)).ToArray();
        foreach (var s in spans)
        {
            for (var i = 0; i < count; i++)
            {
                double b0 = w.BinStart(i), b1 = b0 + w.BinLength;
                var overlap = Math.Min(s.To, b1) - Math.Max(s.From, b0);
                if (!(overlap > 0)) continue;
                bins[i] += overlap;
                perBin[i][s.R.Agent] = perBin[i].GetValueOrDefault(s.R.Agent) + overlap;
            }
        }
        w.Bins = bins;
        // Of equal shares the first by id, so a tie draws the same colour every time.
        w.BinAgents = perBin.Select(b => b.Count == 0 ? ""
            : b.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).First().Key).ToList();

        // Who and where. Sessions without a span still count as sessions.
        var byAgent = new Dictionary<string, (string Name, double Seconds, int Sessions)>(StringComparer.Ordinal);
        var byProject = new Dictionary<string, (double Seconds, int Sessions)>(StringComparer.Ordinal);
        foreach (var r in records)
        {
            var a = byAgent.TryGetValue(r.Agent, out var x) ? x : (r.ResolvedAgent.Name, 0.0, 0);
            byAgent[r.Agent] = (a.Item1, a.Item2, a.Item3 + 1);
            var name = ProjectName(r);
            if (name.Length > 0)
            {
                var p = byProject.GetValueOrDefault(name);
                byProject[name] = (p.Seconds, p.Sessions + 1);
            }
        }
        foreach (var s in spans)
        {
            if (byAgent.TryGetValue(s.R.Agent, out var a)) byAgent[s.R.Agent] = (a.Name, a.Seconds + s.To - s.From, a.Sessions);
            var name = ProjectName(s.R);
            if (name.Length > 0 && byProject.TryGetValue(name, out var p)) byProject[name] = (p.Seconds + s.To - s.From, p.Sessions);
        }
        w.Agents = byAgent.Select(kv => new AgentShare(kv.Key, kv.Value.Name, kv.Value.Seconds, kv.Value.Sessions))
            .OrderByDescending(a => a.Seconds).ThenByDescending(a => a.Sessions).ThenBy(a => a.Id, StringComparer.Ordinal)
            .ToList();
        w.Projects = byProject.Select(kv => new ProjectShare(kv.Key, kv.Value.Seconds, kv.Value.Sessions))
            .OrderByDescending(p => p.Seconds).ThenByDescending(p => p.Sessions).ThenBy(p => p.Name, StringComparer.Ordinal)
            .Take(3).ToList();
        // The skyline's stacks, each bin in the order of the agents above, so a
        // colour sits at the same height in every column.
        var rank = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < w.Agents.Count; i++) rank[w.Agents[i].Id] = i;
        w.Stacks = perBin.Select(bin => (IReadOnlyList<Slice>)bin.Where(kv => kv.Value > 0)
                .OrderBy(kv => rank.TryGetValue(kv.Key, out var k) ? k : int.MaxValue)
                .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => new Slice(kv.Key, kv.Value)).ToList())
            .ToList();

        // The longest single stretch of work, not the longest-open window.
        if (spans.Count > 0)
        {
            var s = spans[0];
            foreach (var x in spans) if ((s.To - s.From) < (x.To - x.From)) s = x;
            var task = s.R.Prompt.Length > 0 ? s.R.Prompt : s.R.Label;
            w.Longest = new LongestRun(s.R.Agent, s.R.Project, OneLine(task), s.To - s.From)
            {
                SessionId = s.R.SessionId, From = s.From, Cwd = s.R.Cwd,
            };
        }

        foreach (var r in records)
        {
            if (r.Change is not { } c) continue;
            w.FilesChanged += c.Files;
            w.LinesAdded += c.Added;
            w.LinesRemoved += c.Removed;
            w.ChangeMeasured += 1;
        }

        // Your side of it, from the ledger: the person's own clicks, and the rules
        // they wrote. Claude Code's own decisions and a watching rule's notes are
        // neither, and stay out.
        var inRange = ledger.Where(r => r.Ts >= start && r.Ts <= end).ToList();
        var mine = inRange.Where(r => r.IsPersonal).ToList();
        var sorted = mine.Select(r => r.Waited).Where(x => x > 0).OrderBy(x => x).ToList();
        w.Waits = new WaitStats
        {
            Answered = mine.Count,
            Waited = mine.Sum(r => r.Waited),
            ByRules = LedgerEntry.ByRules(inRange, start, end),
            AutoRefused = LedgerEntry.AutoRefusalsIn(inRange, start, end),
            Fastest = sorted.Count > 0 ? sorted[0] : null,
            Median = sorted.Count > 0 ? sorted[sorted.Count / 2] : null,
        };
        w.Moments = inRange.Select(r =>
            r.IsPersonal ? new Moment(r.Ts, r.Waited, false)
            : r.Via == "rule" && r.Decision != "watch" ? new Moment(r.Ts, 0, true)
            : null).OfType<Moment>().ToList();

        // You, by the hour: every prompt you typed (where the agent keeps them) and
        // every request you answered yourself.
        var youBins = new int[count];
        int? Bin(double t)
        {
            if (!(t >= start && t <= end)) return null;
            var i = (int)((t - start) / w.BinLength);
            return i >= 0 && i < count ? i : null;
        }
        var ids = new HashSet<string>(records.Select(r => r.SessionId), StringComparer.Ordinal);
        foreach (var (id, read) in work)
        {
            if (!ids.Contains(id)) continue;
            foreach (var t in read.Prompts) if (Bin(t) is { } i) { youBins[i] += 1; w.Prompts += 1; }
        }
        foreach (var r in mine) if (Bin(r.Ts) is { } i) youBins[i] += 1;
        w.YouBins = youBins;

        // Hands off: only where your side is known — the sessions whose transcript
        // has your prompts — or a Codex day would read as a day you were away.
        var knownSpans = spans.Where(s => work.ContainsKey(s.R.SessionId)).ToList();
        var touches = mine.Select(r => r.Ts).Where(t => t >= start && t <= end).ToList();
        foreach (var (id, read) in work)
            if (ids.Contains(id)) touches.AddRange(read.Prompts.Where(t => t >= start && t <= end));
        if (knownSpans.Count > 0 && touches.Count > 0)
        {
            var h = HandsOff(WorkSpans.Joined(knownSpans.Select(s => new WorkSpans.Span(s.From, s.To)), 0),
                             touches.OrderBy(t => t).ToList());
            (w.HandsOffLongest, w.HandsOffAt, w.HandsOffSeconds, w.HandsOffOf) = h;
        }

        w.Receipt = ReceiptOf(records, inRange, mine, work, reach ?? DefaultReach);
        var events = new List<Flyby.EditEvent>();
        foreach (var r in records)
        {
            var all = (work.TryGetValue(r.SessionId, out var rd) ? rd.Edits : new List<WorkSpans.Edit>())
                .Concat(edits.TryGetValue(r.SessionId, out var ed) ? ed : Array.Empty<WorkSpans.Edit>());
            foreach (var e in all)
                if (e.Ts >= start && e.Ts <= end) events.Add(new Flyby.EditEvent(e.Ts, e.Path, r.SessionId, r.Agent));
        }
        w.Crossings = Flyby.Pairs(events);

        // A session's count only grows, so its newest line holds the whole of it.
        var comebacks = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var r in records)
            if (r.Comebacks is { } c) comebacks[r.SessionId] = Math.Max(comebacks.GetValueOrDefault(r.SessionId, int.MinValue), c);
        w.Comebacks = comebacks.Values.Sum();
        w.Persona = PersonaFor(w, z);
        return w;
    }

    private static string ProjectName(HistoryStore.Record r) => r.Project.Length == 0 ? PathText.LastComponent(r.Cwd) : r.Project;

    /// How long you can be gone before the work is yours no more: ten minutes
    /// after your last prompt or answer, the agents are on their own.
    public const double AwayAfter = 10 * 60;

    /// The longest stretch of `busy` with no touch inside it (and where it began),
    /// the busy time more than `AwayAfter` past the last touch, and all the busy time.
    public static (double Longest, double At, double Away, double Of) HandsOff(IReadOnlyList<WorkSpans.Span> busy,
                                                                               IReadOnlyList<double> touches)
    {
        double longest = 0, at = 0, away = 0, of = 0;
        foreach (var b in busy)
        {
            of += b.Seconds;
            // Cut the stretch at every touch inside it.
            var cuts = new[] { b.Start }.Concat(touches.Where(t => t > b.Start && t < b.End)).Append(b.End)
                .Distinct().OrderBy(t => t).ToList();
            for (var i = 0; i + 1 < cuts.Count; i++)
            {
                double p0 = cuts[i], p1 = cuts[i + 1];
                if (p1 - p0 > longest) { longest = p1 - p0; at = p0; }
                double? lastTouch = null;
                foreach (var t in touches) if (t <= p0) lastTouch = t;
                var from = lastTouch is { } lt ? Math.Max(p0, lt + AwayAfter) : p0;
                away += Math.Max(0, p1 - from);
            }
        }
        return (longest, at, away, of);
    }

    /// The receipt's lines, from the records and the ledger already in range.
    public static ReceiptData ReceiptOf(IReadOnlyList<HistoryStore.Record> records, IReadOnlyList<LedgerEntry> inRange,
                                        IReadOnlyList<LedgerEntry> mine,
                                        IReadOnlyDictionary<string, WorkSpans.Read> work, ReachOf? reach)
    {
        var tools = new Dictionary<string, int>(StringComparer.Ordinal);
        var measured = 0;
        foreach (var rec in records)
        {
            if (!work.TryGetValue(rec.SessionId, out var read) || read.Tools.Count == 0) continue;
            measured += 1;
            foreach (var (k, v) in read.Tools) tools[k] = tools.GetValueOrDefault(k) + v;
        }
        double cost = 0;
        var costMeasured = 0;
        foreach (var rec in records) if (rec.CostUsd is { } c) { cost += c; costMeasured += 1; }
        return new ReceiptData
        {
            Tools = tools.Select(kv => new ToolCount(kv.Key, kv.Value))
                .OrderByDescending(t => t.Count).ThenBy(t => t.Name, StringComparer.Ordinal).ToList(),
            ToolCalls = tools.Values.Sum(),
            ToolsMeasured = measured,
            Cost = cost,
            CostMeasured = costMeasured,
            Approvals = mine.Count(r => r.Decision == "allow" || r.Decision == "always"),
            Denials = mine.Count(r => r.Decision == "deny"),
            ClaudeStopped = inRange.Count(r => r.Via == "claude" && r.Decision == "deny" && !r.IsAutoRefusal),
            Riskiest = RiskiestOf(inRange, reach),
        };
    }

    /// The stopped Bash command that reached furthest: highest `BlastRadius`
    /// severity, then the most kinds of reach, then the earliest. Only a command
    /// that reached something — a stopped `ls` is not a risk.
    public static Riskiest? RiskiestOf(IReadOnlyList<LedgerEntry> ledger, ReachOf? reach)
    {
        if (reach is null) return null;
        (Riskiest R, int N)? best = null;
        foreach (var r in ledger)
        {
            if (r.Decision != "deny") continue;
            if (!(r.Tool == "Bash" || r.Display.StartsWith("Bash: ", StringComparison.Ordinal))) continue;
            var command = r.Display.StartsWith("Bash: ", StringComparison.Ordinal) ? r.Display[6..] : r.Display;
            var cut = command.EndsWith('…') || Chars.Count(r.Display) >= 60;
            if (command.EndsWith('…')) command = command[..^1];
            command = Chars.TrimSpaces(command);
            if (command.Length == 0) continue;
            // The cut-off chip says the ledger was short, not that the command was —
            // `reach` leaves it out.
            var chips = reach(command, r.Cwd);
            if (chips.Count == 0) continue;
            var by = r.IsAutoRefusal ? "auto mode" : r.Via == "rule" ? "your rule"
                : r.Via == "claude" ? (r.By == "hook" ? "a hook" : r.By == "rule" ? "a Claude Code rule" : "Claude Code")
                : "you";
            var found = new Riskiest
            {
                Command = command, Reaches = chips.Select(c => c.Label).ToList(),
                Severity = chips.Max(c => c.Severity), Cut = cut, By = by, Ts = r.Ts,
            };
            if (best is { } b)
            {
                var cmp = found.Severity != b.R.Severity ? found.Severity.CompareTo(b.R.Severity) : chips.Count.CompareTo(b.N);
                if (cmp < 0) continue;
                if (cmp == 0 && found.Ts >= b.R.Ts) continue;
            }
            best = (found, chips.Count);
        }
        return best?.R;
    }

    /// The part of `[from, to]` between 22:00 and 05:00 local.
    public static double NightSecondsOf(double from, double to, TimeZoneInfo zone)
    {
        if (!(to > from)) return 0;
        double total = 0, t = from;
        while (t < to)
        {
            var hour = RecapTime.Hour(t, zone);
            var next = RecapTime.HourEnd(t, zone);
            var upto = Math.Min(to, Math.Max(next, t + 1));
            if (hour >= 22 || hour < 5) total += upto - t;
            t = upto;
        }
        return total;
    }

    /// This PC's recap: the history and the ledger, plus each Claude session's
    /// transcript for when it was really working. Reads files — off the UI thread.
    /// `ledger` is the decision ledger's rows (mapped to `LedgerEntry` by the host),
    /// and `stamp` the LedgerVerify stamp for `[start, end]`, when the host has one.
    public static DayWrap Load(WrapRange range, IReadOnlyList<LedgerEntry> ledger,
                               Func<double, double, LedgerStamp?>? stamp = null,
                               double? now = null, TimeZoneInfo? zone = null, string? home = null,
                               string? codexBase = null, string? awakePath = null, ReachOf? reach = null)
    {
        var z = zone ?? TimeZoneInfo.Local;
        var t = now ?? Session.UnixNow();
        var history = HistoryStore.Read(home is null ? null : HistoryStore.FilePath(home));
        var (start, end) = Span(range, t, z);
        var work = new Dictionary<string, WorkSpans.Read>(StringComparer.Ordinal);
        var edits = new Dictionary<string, IReadOnlyList<WorkSpans.Edit>>(StringComparer.Ordinal);
        foreach (var r in history)
        {
            if (!(r.EndedAt >= start && r.EndedAt <= end)) continue;
            switch (r.Agent)
            {
                case "claude":
                    if (WorkSpans.Claude(r.SessionId, r.Cwd, home) is { } read) work[r.SessionId] = read;
                    break;
                case "codex":
                    var e = CodexFeed.Edits(r.SessionId, r.Cwd, codexBase);
                    if (e.Count > 0) edits[r.SessionId] = e;
                    break;
            }
        }
        var w = Make(range, history, ledger, work, edits, AwakeLog.Read(awakePath), t, z, reach);
        w.Ledger = stamp?.Invoke(w.Start, w.End);
        return w;
    }

    // MARK: - Persona

    /// Who you were today, by the first rule in this table that holds. Ordered from
    /// the rarest to the most ordinary, so a remarkable day is never called ordinary;
    /// each reason quotes the number that earned it.
    public static PersonaLine PersonaFor(DayWrap w, TimeZoneInfo? zone = null, string? phrase = null)
    {
        var z = zone ?? w.Zone;
        var day = phrase ?? w.Range.Phrase();
        if (w.Peak >= 3)
            return new PersonaLine("The Orchestrator",
                $"{w.Peak} agents working at once at {Clock(w.PeakAt, z)}"
                + (w.Range != WrapRange.Today ? $" on {Weekday(w.PeakAt, z)}." : "."),
                "square.stack.3d.up.fill");
        if (w.NightTogether >= 30 * 60 && w.NightSeconds >= 3_600)
            return new PersonaLine("The Night-Shift Conductor",
                $"{w.NightPeak} agents at once after 10 pm, for {HistoryDigest.Duration(w.NightTogether)}.",
                "moon.fill");
        if (w.Longest is { } l && l.Seconds >= 2 * 3_600)
            return new PersonaLine("The Marathoner", $"One run went {HistoryDigest.Duration(l.Seconds)} without stopping.",
                               "figure.run");
        var decided = w.Waits.Answered + w.Waits.ByRules;
        if (w.Waits.ByRules >= 5 && w.Waits.ByRules >= 0.4 * decided)
            return new PersonaLine("The Delegator", $"Your rules answered {w.Waits.ByRules} of {decided} questions {day}.",
                               "checkmark.seal.fill");
        if (w.HandsOffSeconds >= 3_600 && w.HandsOffSeconds >= 0.5 * w.HandsOffOf)
            return new PersonaLine("Hands-Off",
                $"Agents worked {HistoryDigest.Duration(w.HandsOffSeconds)} of it with nothing from you.",
                "hand.raised.slash.fill");
        if (w.Comebacks >= 3)
            return new PersonaLine("The Comeback Kid",
                $"Tests went from red to green, or a pull request went up, {w.Comebacks} times {day}.",
                "arrow.uturn.up.circle.fill");
        var night = NightShare(w);
        if (w.AgentSeconds >= 1_800 && night >= 0.3)
            return new PersonaLine("The Night Owl", $"{RecapTime.Round(night * 100)} % of the agent time was after 10 pm.",
                               "moon.stars.fill");
        if (w.Waits.Answered >= 5 && w.Waits.Median is { } m && m < 10)
            return new PersonaLine("The Quick Draw", $"Half your answers came within {Math.Max(1, RecapTime.Round(m))} s.",
                               "bolt.fill");
        if (w.Agents.Count >= 3)
            return new PersonaLine("The Polyglot", $"{w.Agents.Count} different agents at work {day}.", "globe");
        if (w.Range == WrapRange.Today && w.FirstStart > 0 && RecapTime.Hour(w.FirstStart, z) < 7)
            return new PersonaLine("The Early Bird", $"The first run started at {Clock(w.FirstStart, z)}.", "sunrise.fill");
        var time = w.Timed > 0 ? $" and {HistoryDigest.Duration(w.AgentSeconds)} of agent time" : "";
        return new PersonaLine("The Builder", $"{w.Sessions} session{(w.Sessions == 1 ? "" : "s")}{time} {day}.", "hammer.fill");
    }

    /// The share of agent time between 22:00 and 05:00 local.
    public static double NightShare(DayWrap w)
    {
        if (!(w.AgentSeconds > 0) || w.Range != WrapRange.Today) return 0;
        double night = 0;
        for (var i = 0; i < w.Bins.Count; i++) if (i >= 22 || i < 5) night += w.Bins[i];
        return night / w.AgentSeconds;
    }

    /// "Tuesday".
    public static string Weekday(double t, TimeZoneInfo? zone = null) =>
        RecapTime.Format(t, "dddd", zone ?? TimeZoneInfo.Local);

    /// "9:05".
    public static string Clock(double t, TimeZoneInfo? zone = null)
    {
        var l = RecapTime.Local(t, zone ?? TimeZoneInfo.Local);
        return string.Create(CultureInfo.InvariantCulture, $"{l.Hour}:{l.Minute:00}");
    }

    /// What Swift's `isNewline` splits on.
    private static readonly char[] Newlines = { '\n', '\r', '\u000B', '\u000C', '\u0085', '\u2028', '\u2029' };

    /// The first non-empty line, trimmed, at most `max` characters.
    public static string OneLine(string s, int max = 80)
    {
        var line = s.Split(Newlines, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        var t = Chars.TrimSpaces(line);
        return Chars.Count(t) > max ? Chars.Prefix(t, max - 1) + "…" : t;
    }

    // MARK: - Sharing

    /// The same recap with every name a stranger should not read taken out: the
    /// projects, and the words of the tasks. Agents and numbers stay — they are
    /// the point of sharing it.
    public DayWrap ShareSafe()
    {
        var w = Copy();
        string[] names = { "Project A", "Project B", "Project C" };
        w.Projects = Projects.Select((p, i) => new ProjectShare(names[Math.Min(i, 2)], p.Seconds, p.Sessions)).ToList();
        if (Longest is { } l)
            w.Longest = new LongestRun(l.Agent, l.Project.Length == 0 ? "" : "a project", "", l.Seconds)
            {
                SessionId = l.SessionId, From = l.From, Cwd = l.Cwd,
            };
        // A command line and a file path both name things: the reach and the
        // agents stay, the words go.
        if (Receipt.Riskiest is { } k) w.Receipt = Receipt with { Riskiest = k with { Command = "" } };
        static Flyby.EditEvent Bare(Flyby.EditEvent e) => new(e.Ts, "", e.Session, e.Agent);
        w.Crossings = Crossings.Select(c => new Flyby.Crossing("", Bare(c.First), Bare(c.Second))).ToList();
        return w;
    }
}
