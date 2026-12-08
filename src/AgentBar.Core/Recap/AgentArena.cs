using System.Globalization;
using AgentBar.Core.Agents;

namespace AgentBar.Core.Recap;

/// Agent Arena: the agents on this PC side by side, over a span — the same four
/// numbers for each, from the per-day aggregates (`DayLog`).
///
/// A comparison, not a verdict. Each figure is something AgentBar measured, and an
/// agent with too little behind it is listed but not ranked: a median of three
/// turns is an anecdote. The order is turns finished — how much each one did here —
/// and nothing on the card says better or worse; the numbers do that or nothing does.
///
/// - **Median turn**: a turn is one working stretch (`WorkSpans`), so this is how
///   long a typical run of thinking and tools lasted before it stopped.
/// - **Waited on you**: the share of turns during which, or right after which, one
///   of its requests sat waiting for your answer. Only for the agents whose
///   permission prompts pass through AgentBar; for the rest nobody can know.
/// - **Ended in error**: sessions the agent itself reported as failed.
/// - **Cost per working hour**: where a cost was kept (`costUsd`), that cost over
///   the working time of the same sessions. Absent when nothing was measured.
public sealed partial class AgentArena : IEquatable<AgentArena>
{
    /// Fewer turns than this and an agent is listed, not ranked.
    public const int MinTurns = 10;
    /// Less measured working time than this and a cost per hour is not quoted:
    /// five minutes at $1 is not "$12 an hour".
    public const double MinCostSeconds = 10 * 60;
    /// The agents whose permission requests reach AgentBar (`requests.d`) — the only
    /// ones for which "waited on you" is a measurement rather than a zero.
    public static readonly IReadOnlySet<string> AsksThroughAgentBar =
        new HashSet<string>(StringComparer.Ordinal) { "claude", "codex", "copilot" };

    public sealed record Entry(string Id, string Name)
    {
        public int Turns { get; set; }
        public int Sessions { get; set; }
        public double Seconds { get; set; }
        public double? MedianTurn { get; set; }
        /// 0…1, null when it cannot be known for this agent.
        public double? WaitedShare { get; set; }
        public int Errors { get; set; }
        public double? CostPerHour { get; set; }
        public int CostSessions { get; set; }
    }

    /// Enough data, most turns first.
    public IReadOnlyList<Entry> Ranked { get; set; } = Array.Empty<Entry>();
    /// Too little to compare, most turns first.
    public IReadOnlyList<Entry> Unranked { get; set; } = Array.Empty<Entry>();

    public bool IsEmpty => Ranked.Count == 0 && Unranked.Count == 0;

    private sealed class Acc
    {
        public string Name = "";
        public List<int> Turns = new();
        public int Waited, Sessions, Errors, CostSessions;
        public double Seconds, Cost, CostSeconds;
    }

    public static AgentArena Make(IEnumerable<DayLog.Day> days)
    {
        var by = new Dictionary<string, Acc>(StringComparer.Ordinal);
        foreach (var d in days)
        {
            foreach (var (id, a) in d.Agents)
            {
                if (!by.TryGetValue(id, out var x)) by[id] = x = new Acc();
                if (x.Name.Length == 0) x.Name = a.Name;
                x.Turns.AddRange(a.Turns);
                x.Waited += a.WaitedTurns;
                x.Sessions += a.Sessions;
                x.Seconds += a.Seconds;
                x.Errors += a.Errors;
                x.Cost += a.Cost;
                x.CostSessions += a.CostSessions;
                x.CostSeconds += a.CostSeconds;
            }
        }
        var entries = new List<Entry>();
        foreach (var (id, x) in by)
        {
            if (x.Sessions <= 0) continue;
            var e = new Entry(id, Agent.ById(id, x.Name).Name)
            {
                Turns = x.Turns.Count,
                Sessions = x.Sessions,
                Seconds = x.Seconds,
                MedianTurn = Median(x.Turns),
                Errors = x.Errors,
            };
            if (AsksThroughAgentBar.Contains(id) && x.Turns.Count > 0)
                e.WaitedShare = (double)Math.Min(x.Waited, x.Turns.Count) / x.Turns.Count;
            if (x.CostSessions > 0 && x.CostSeconds >= MinCostSeconds)
            {
                e.CostPerHour = x.Cost / (x.CostSeconds / 3_600);
                e.CostSessions = x.CostSessions;
            }
            entries.Add(e);
        }
        static IOrderedEnumerable<Entry> Order(IEnumerable<Entry> xs) =>
            xs.OrderByDescending(e => e.Turns).ThenByDescending(e => e.Sessions).ThenBy(e => e.Id, StringComparer.Ordinal);
        return new AgentArena
        {
            Ranked = Order(entries.Where(e => e.Turns >= MinTurns)).ToList(),
            Unranked = Order(entries.Where(e => e.Turns < MinTurns)).ToList(),
        };
    }

    /// The middle value; the mean of the two middle ones for an even count.
    public static double? Median(IReadOnlyList<int> xs)
    {
        if (xs.Count == 0) return null;
        var s = xs.OrderBy(x => x).ToList();
        var mid = s.Count / 2;
        return s.Count % 2 == 1 ? s[mid] : (s[mid - 1] + s[mid]) / 2.0;
    }

    // MARK: - Words

    /// "4m 12s", "38s", "1h 5m" — a turn is short enough that seconds matter.
    public static string TurnLength(double s)
    {
        var n = RecapTime.Round(s);
        if (n < 60) return $"{Math.Max(1, n)}s";
        if (n < 3_600) return n % 60 == 0 ? $"{n / 60}m" : $"{n / 60}m {n % 60}s";
        return HistoryDigest.Duration(s);
    }

    public static string Percent(double x) => $"{RecapTime.Round(x * 100)} %";

    public static string Dollars(double x) =>
        "$" + x.ToString(x >= 100 ? "F0" : "F2", CultureInfo.InvariantCulture);

    /// "Gemini (6 turns), Cursor (2 turns)".
    public static string NotEnough(IEnumerable<Entry> entries) =>
        string.Join(", ", entries.Select(e => $"{e.Name} ({e.Turns} turn{(e.Turns == 1 ? "" : "s")})"));

    /// What the card says about one agent, as a sentence — for screen readers and tests.
    public static string Spoken(Entry e)
    {
        var parts = new List<string> { $"{e.Name}: {e.Turns} turns" };
        if (e.MedianTurn is { } m) parts.Add($"median turn {TurnLength(m)}");
        if (e.WaitedShare is { } w) parts.Add($"{Percent(w)} waited on you");
        parts.Add($"{e.Errors} ended in error");
        if (e.CostPerHour is { } c) parts.Add($"{Dollars(c)} per working hour");
        return string.Join(", ", parts);
    }

    // MARK: - Equality (the Swift struct's `==`)

    public bool Equals(AgentArena? o) =>
        o is not null && Ranked.SequenceEqual(o.Ranked) && Unranked.SequenceEqual(o.Unranked);

    public override bool Equals(object? obj) => Equals(obj as AgentArena);
    public override int GetHashCode() => HashCode.Combine(Ranked.Count, Unranked.Count);
}
