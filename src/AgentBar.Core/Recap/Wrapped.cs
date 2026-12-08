using AgentBar.Core.Agents;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Recap;

/// AgentBar Wrapped: a year with your agents, as a handful of slides.
///
/// The model, and only that — pure sums over the per-day lines in `days.jsonl`
/// (`DayLog`), held to the rules `DayWrap` keeps: a figure with nothing behind it
/// gets no slide, nothing is estimated, and **the span is said out loud**. The
/// journals behind the day lines keep thirty days, so on a PC that started keeping
/// them in October the year begins in October, and the card says "since 14 Oct"
/// rather than letting ten weeks pass for twelve months.
public sealed class Wrapped : IEquatable<Wrapped>
{
    public int Year { get; set; }
    /// 1 January, local, and the moment it was added up.
    public double Start { get; set; }
    public double End { get; set; }
    /// The first day there is a line for; null when there is none.
    public double? Since { get; set; }
    /// The zone the year was added up in, so "since 14 Oct" names the same day
    /// the line is for wherever it is drawn (macOS 90fcb6f: CI in UTC printed
    /// "since 13 Oct" for a line that starts 14 Oct in Prague).
    public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Local;
    /// Days with any agent work or decision on them.
    public int ActiveDays { get; set; }

    public int Sessions { get; set; }
    public int Timed { get; set; }
    public int Failed { get; set; }
    public int Prompts { get; set; }
    public double AgentSeconds { get; set; }
    public IReadOnlyList<DayWrap.AgentShare> Agents { get; set; } = Array.Empty<DayWrap.AgentShare>();
    public IReadOnlyList<DayWrap.ProjectShare> Projects { get; set; } = Array.Empty<DayWrap.ProjectShare>();

    public int Answered { get; set; }
    public int Allowed { get; set; }
    public int Denied { get; set; }
    public int ByRules { get; set; }
    public int AutoRefused { get; set; }
    /// Seconds agents sat blocked on you, and the middle of your answer times.
    public double Waited { get; set; }
    public double? MedianWait { get; set; }

    public double HandsOff { get; set; }
    public double HandsOffAt { get; set; }
    public double HandsOffAway { get; set; }
    public double HandsOffOf { get; set; }
    public double Night { get; set; }
    public double NightTogether { get; set; }
    public int NightPeak { get; set; }
    public int Peak { get; set; }
    public double PeakAt { get; set; }
    public double Longest { get; set; }
    public string LongestAgent { get; set; } = "";
    public double BestDay { get; set; }
    public double BestDaySeconds { get; set; }
    /// Agent time per calendar month, January first. A month before the record
    /// began is null — not zero: nobody was counting.
    public double?[] Months { get; set; } = new double?[12];

    public DayWrap.PersonaLine Persona { get; set; } = new("The Builder", "", "hammer.fill");
    public AgentArena Arena { get; set; } = new();

    public bool Pending { get; set; }
    public bool IsEmpty => Sessions == 0;

    /// The record starts after the year did — a day's grace for a first line that
    /// is 1 January itself.
    public bool Partial => (Since ?? Start) >= Start + 86_400;

    public Wrapped() { }

    public Wrapped(int year, double start, double end) { Year = year; Start = start; End = end; }

    /// `Wrapped.yearStart`: the year holding `now`, and local midnight on its 1 January.
    public static (int Year, double Start) YearStart(double now, TimeZoneInfo? zone = null)
    {
        var z = zone ?? TimeZoneInfo.Local;
        var y = RecapTime.Local(now, z).Year;
        return (y, RecapTime.At(new DateTime(y, 1, 1), z));
    }

    public static Wrapped Placeholder(double? now = null, TimeZoneInfo? zone = null)
    {
        var z = zone ?? TimeZoneInfo.Local;
        var t = now ?? Session.UnixNow();
        var (y, s) = YearStart(t, z);
        return new Wrapped(y, s, t) { Zone = z, Pending = true };
    }

    // MARK: - Building (pure)

    public static Wrapped Make(IReadOnlyList<DayLog.Day> all, double? now = null, TimeZoneInfo? zone = null)
    {
        var z = zone ?? TimeZoneInfo.Local;
        var t = now ?? Session.UnixNow();
        var (y, s) = YearStart(t, z);
        var w = new Wrapped(y, s, t) { Zone = z };
        var days = all.Where(d => d.Start >= s && d.Start <= t).OrderBy(d => d.Start).ToList();
        w.Since = days.Count > 0 ? days[0].Start : null;
        w.ActiveDays = days.Count(d => !d.IsEmpty);

        var byAgent = new Dictionary<string, DayWrap.AgentShare>(StringComparer.Ordinal);
        var byProject = new Dictionary<string, DayWrap.ProjectShare>(StringComparer.Ordinal);
        var waits = new List<int>();
        if (w.Since is { } first)
        {
            var m0 = RecapTime.Local(first, z).Month - 1;
            var mNow = RecapTime.Local(t, z).Month - 1;
            for (var m = m0; m <= Math.Max(m0, mNow); m++) if (m < 12) w.Months[m] = 0;
        }
        foreach (var d in days)
        {
            var m = RecapTime.Local(d.Start, z).Month - 1;
            if (m is >= 0 and < 12) w.Months[m] = (w.Months[m] ?? 0) + d.AgentSeconds;
            w.Sessions += d.Sessions;
            w.Timed += d.Timed;
            w.Failed += d.Failed;
            w.Prompts += d.Prompts;
            w.AgentSeconds += d.AgentSeconds;
            w.Answered += d.Answered;
            w.Allowed += d.Allowed;
            w.Denied += d.Denied;
            w.ByRules += d.ByRules;
            w.AutoRefused += d.AutoRefused;
            w.Waited += d.Waited;
            waits.AddRange(d.Waits);
            w.HandsOffAway += d.HandsOffAway;
            w.HandsOffOf += d.HandsOffOf;
            if (d.HandsOff > w.HandsOff) { w.HandsOff = d.HandsOff; w.HandsOffAt = d.HandsOffAt; }
            w.Night += d.Night;
            w.NightTogether += d.NightTogether;
            w.NightPeak = Math.Max(w.NightPeak, d.NightPeak);
            if (d.Peak > w.Peak) { w.Peak = d.Peak; w.PeakAt = d.PeakAt; }
            if (d.Longest > w.Longest) { w.Longest = d.Longest; w.LongestAgent = d.LongestAgent; }
            if (d.AgentSeconds > w.BestDaySeconds) { w.BestDaySeconds = d.AgentSeconds; w.BestDay = d.Start; }
            foreach (var (id, a) in d.Agents)
            {
                var share = byAgent.TryGetValue(id, out var had) ? had
                    : new DayWrap.AgentShare(id, Agent.ById(id, a.Name).Name, 0, 0);
                byAgent[id] = share with { Seconds = share.Seconds + a.Seconds, Sessions = share.Sessions + a.Sessions };
            }
            foreach (var (name, secs) in d.Projects)
            {
                var p = byProject.TryGetValue(name, out var had) ? had : new DayWrap.ProjectShare(name, 0, 0);
                // Days it was worked on: a session per day is all a day line keeps.
                byProject[name] = p with { Seconds = p.Seconds + secs, Sessions = p.Sessions + 1 };
            }
        }
        var sorted = waits.OrderBy(x => x).ToList();
        if (sorted.Count > 0) w.MedianWait = sorted[sorted.Count / 2];
        w.Agents = byAgent.Values
            .OrderByDescending(a => a.Seconds).ThenByDescending(a => a.Sessions).ThenBy(a => a.Id, StringComparer.Ordinal)
            .ToList();
        w.Projects = byProject.Values
            .OrderByDescending(p => p.Seconds).ThenByDescending(p => p.Sessions).ThenBy(p => p.Name, StringComparer.Ordinal)
            .Take(5).ToList();
        w.Arena = AgentArena.Make(days);
        w.Persona = PersonaFor(w, z);
        return w;
    }

    /// Who you were this year — by `DayWrap`'s own table, read with the year's sums,
    /// so a persona means the same thing on every card.
    public static DayWrap.PersonaLine PersonaFor(Wrapped y, TimeZoneInfo? zone = null)
    {
        var z = zone ?? y.Zone;
        var d = new DayWrap
        {
            Range = WrapRange.Month, Start = y.Start, End = y.End, Zone = z,
            Sessions = y.Sessions, Timed = y.Timed, AgentSeconds = y.AgentSeconds,
            Peak = y.Peak, PeakAt = y.PeakAt,
            NightSeconds = y.Night, NightTogether = y.NightTogether, NightPeak = y.NightPeak,
            HandsOffSeconds = y.HandsOffAway, HandsOffOf = y.HandsOffOf,
            Agents = y.Agents,
        };
        if (y.Longest > 0) d.Longest = new DayWrap.LongestRun(y.LongestAgent, "", "", y.Longest);
        var waits = d.Waits;
        waits.Answered = y.Answered;
        waits.ByRules = y.ByRules;
        waits.Median = y.MedianWait;
        d.Waits = waits;
        var p = DayWrap.PersonaFor(d, z, "this year");
        if (p.Title == "The Orchestrator")
            p = new DayWrap.PersonaLine(p.Title,
                $"{y.Peak} agents working at once at {DayWrap.Clock(y.PeakAt, z)} on {WrapRenderer.DayName(y.PeakAt, z)}.",
                p.Symbol);
        return p;
    }

    /// This PC's year: the day lines brought up to date, then added up. Writes
    /// `days.jsonl` and reads transcripts — off the UI thread. `ledger` is the
    /// decision ledger's rows, mapped by the host (read only when a day is due).
    public static Wrapped Load(double? now = null, TimeZoneInfo? zone = null,
                               Func<IReadOnlyList<LedgerEntry>>? ledger = null, string? home = null)
    {
        var z = zone ?? TimeZoneInfo.Local;
        var t = now ?? Session.UnixNow();
        return Make(DayLog.Refresh(now: t, zone: z, ledger: ledger, home: home), t, z);
    }

    // MARK: - Sharing

    /// Without the project names, which a stranger should not read. Agents and
    /// numbers stay — they are the point of sharing it.
    public Wrapped ShareSafe()
    {
        var w = Copy();
        string[] letters = { "A", "B", "C", "D", "E" };
        w.Projects = Projects.Select((p, i) =>
            new DayWrap.ProjectShare($"Project {letters[Math.Min(i, letters.Length - 1)]}", p.Seconds, p.Sessions)).ToList();
        return w;
    }

    /// A copy that shares nothing mutable with this one.
    public Wrapped Copy()
    {
        var w = (Wrapped)MemberwiseClone();
        w.Agents = Agents.ToList();
        w.Projects = Projects.ToList();
        w.Months = (double?[])Months.Clone();
        return w;
    }

    // MARK: - Words

    /// "2026" or "2026 · since 14 Oct" — what the card's header says about its span.
    public string SpanLine => Partial && Since is { } since ? $"{Year} · since {ShortDate(since, Zone)}" : $"{Year}";

    /// "14 Oct", in `zone` (the year's own, not the drawing machine's).
    public static string ShortDate(double t, TimeZoneInfo? zone = null) =>
        RecapTime.Format(t, "d MMM", zone ?? TimeZoneInfo.Local);

    /// "1,284h" for a year's worth, "5h 42m" below a hundred hours.
    public static string Hours(double s) =>
        s >= 100 * 3_600 ? WrapStyle.Grouped(RecapTime.Round(s / 3_600)) + "h" : HistoryDigest.Duration(s);

    // MARK: - Equality (the Swift struct's `==`)

    public bool Equals(Wrapped? o)
    {
        if (o is null) return false;
        if (ReferenceEquals(this, o)) return true;
        return Year == o.Year && Start.Equals(o.Start) && End.Equals(o.End) && Since.Equals(o.Since)
            && Zone.Id == o.Zone.Id && ActiveDays == o.ActiveDays && Sessions == o.Sessions && Timed == o.Timed
            && Failed == o.Failed && Prompts == o.Prompts && AgentSeconds.Equals(o.AgentSeconds)
            && Agents.SequenceEqual(o.Agents) && Projects.SequenceEqual(o.Projects)
            && Answered == o.Answered && Allowed == o.Allowed && Denied == o.Denied && ByRules == o.ByRules
            && AutoRefused == o.AutoRefused && Waited.Equals(o.Waited) && MedianWait.Equals(o.MedianWait)
            && HandsOff.Equals(o.HandsOff) && HandsOffAt.Equals(o.HandsOffAt) && HandsOffAway.Equals(o.HandsOffAway)
            && HandsOffOf.Equals(o.HandsOffOf) && Night.Equals(o.Night) && NightTogether.Equals(o.NightTogether)
            && NightPeak == o.NightPeak && Peak == o.Peak && PeakAt.Equals(o.PeakAt) && Longest.Equals(o.Longest)
            && LongestAgent == o.LongestAgent && BestDay.Equals(o.BestDay) && BestDaySeconds.Equals(o.BestDaySeconds)
            && Months.SequenceEqual(o.Months) && Persona == o.Persona && Arena.Equals(o.Arena) && Pending == o.Pending;
    }

    public override bool Equals(object? obj) => Equals(obj as Wrapped);
    public override int GetHashCode() => HashCode.Combine(Year, Start, End, Sessions, AgentSeconds);
}

// MARK: - Arena over a recap's range

public sealed partial class AgentArena
{
    /// This PC's arena over the span a recap covers, from the journals directly —
    /// for a day, a week or a month, all still inside their thirty days. Reads
    /// transcripts: off the UI thread. `ledger` is the decision ledger's rows,
    /// mapped by the host.
    public static AgentArena Load(WrapRange range, IReadOnlyList<LedgerEntry> ledger, double? now = null,
                                  TimeZoneInfo? zone = null, string? home = null)
    {
        var z = zone ?? TimeZoneInfo.Local;
        var t = now ?? Session.UnixNow();
        var (start, end) = DayWrap.Span(range, t, z);
        var history = HistoryStore.Read(home is null ? null : HistoryStore.FilePath(home))
            .Where(r => r.EndedAt >= start && r.EndedAt <= end).ToList();
        var work = new Dictionary<string, WorkSpans.Read>(StringComparer.Ordinal);
        foreach (var r in history) if (DayLog.Transcript(r, home) is { } w) work[r.SessionId] = w;
        return Make(DayLog.Days(start, end, history, ledger, work, z));
    }
}
