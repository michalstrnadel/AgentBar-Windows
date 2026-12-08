using AgentBar.Core.Sessions;
using AgentBar.Core.Usage;

namespace AgentBar.Core.Recap;

/// What your agents did today, read back out of `history.jsonl`.
///
/// The menu answers "what is happening"; this answers "what happened", which
/// is the question you have at the end of a day and which nothing in AgentBar
/// could answer before — `state.d` deletes a session the moment its process dies.
///
/// Pure functions over already-loaded records: no file watching, no store, no
/// state. The menu reads it when it opens and the CLI when it is asked, which is
/// as often as a digest needs recomputing.
public static class HistoryDigest
{
    public sealed record Entry
    {
        public required string Agent { get; init; }
        public required string Project { get; init; }
        public required string Cwd { get; init; }
        public required string State { get; init; }
        /// Unix seconds.
        public double StartedAt { get; init; }
        public double EndedAt { get; init; }
        /// How long the session was working in the digest's range — its `spans`,
        /// clipped. Null when nobody recorded when it worked: older lines, and a
        /// writer that does not track it. Deliberately not `EndedAt − StartedAt`,
        /// which is how long the window was open — a session left open all day is
        /// not a day of work, and three of them are not seventy hours.
        public double? Worked { get; init; }
        public double? Duration => Worked;
        /// What the session cost, when its agent keeps a readable number. Null for the
        /// agents that keep none — and for the three that do, whenever the file was
        /// not there. Never zero standing in for "unknown".
        public Weight? Weight { get; init; }
        /// What moved in the repo while it ran. Null unless the whole span was
        /// observed — see `WorkDiff`, and note the wording it insists on.
        public RepoChange? Change { get; init; }
        /// The record's `agentName` — see `HistoryStore.Record`.
        public string AgentName { get; init; } = "";
        public global::AgentBar.Core.Agents.Agent ResolvedAgent =>
            global::AgentBar.Core.Agents.Agent.ById(Agent, AgentName);
        public bool Failed => State == "error";
    }

    public record struct Summary
    {
        public int Sessions { get; set; }
        public int Failed { get; set; }
        /// Summed over the entries that *have* a duration, and `Measured` says how
        /// many those were — "3h 40m" over 12 sessions when only 4 were timed would
        /// read as a total it is not.
        public double Seconds { get; set; }
        public int Measured { get; set; }
        /// Same pair again, for weight. Most days will have `TokensMeasured` lower
        /// than `Sessions`, because most agents publish nothing to measure.
        public long Tokens { get; set; }
        public int TokensMeasured { get; set; }

        public readonly bool IsEmpty => Sessions == 0;
    }

    /// Everything that ended since local midnight in `zone` (the machine's when null),
    /// newest first. `now` is Unix seconds (the current time when null).
    ///
    /// Local midnight, not "the last 24 hours": a digest called Today that starts
    /// counting from whenever you happen to look at it is not a day.
    public static (Summary Summary, List<Entry> Entries) Today(IEnumerable<HistoryStore.Record> records,
                                                               double? now = null, TimeZoneInfo? zone = null)
    {
        var t = now ?? Session.UnixNow();
        var at = DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(t * 1000));
        var midnight = WeightReader.DayBounds(at, zone ?? TimeZoneInfo.Local).Start.ToUnixTimeMilliseconds() / 1000.0;
        return Digest(records, midnight, t);
    }

    /// The records that ended in `[since, until]` (Unix seconds), newest first, and
    /// their totals.
    public static (Summary Summary, List<Entry> Entries) Digest(IEnumerable<HistoryStore.Record> records,
                                                                double since, double until)
    {
        var entries = records
            .Where(r => r.EndedAt >= since && r.EndedAt <= until)
            .OrderByDescending(r => r.EndedAt)
            .Select(r => new Entry
            {
                Agent = r.Agent, Project = r.Project, Cwd = r.Cwd, State = r.State,
                StartedAt = r.StartedAt, EndedAt = r.EndedAt,
                Worked = r.Spans is { } spans ? WorkSpans.Clipped(spans, since, until).Sum(s => s.Seconds) : null,
                Weight = r.Weight, Change = r.Change, AgentName = r.AgentName,
            })
            .ToList();

        var summary = new Summary { Sessions = entries.Count, Failed = entries.Count(e => e.Failed) };
        foreach (var e in entries)
        {
            if (e.Duration is { } d)
            {
                summary.Seconds += d;
                summary.Measured += 1;
            }
            if (e.Weight is { } w)
            {
                summary.Tokens += w.Total;
                summary.TokensMeasured += 1;
            }
        }
        return (summary, entries);
    }

    /// "12 sessions · 3h 40m · 1 failed" — the one line the menu row carries.
    /// Each clause is dropped when it would say nothing rather than shown as zero.
    public static string Headline(Summary s)
    {
        if (s.IsEmpty) return "Nothing finished yet today";
        var parts = new List<string> { $"{s.Sessions} session{(s.Sessions == 1 ? "" : "s")}" };
        // Only when every session was timed. A partial total presented as the day's
        // work is a number someone would quote.
        if (s.Measured == s.Sessions && s.Seconds > 0) parts.Add(Duration(s.Seconds));
        else if (s.Measured > 0) parts.Add($"{Duration(s.Seconds)} across {s.Measured}");
        // The same rule a third time. Only three of the ten agents publish a number
        // at all, so a partial total is the normal case here rather than the
        // exception — and quoting it as the day's spend would be wrong most days.
        if (s.TokensMeasured == s.Sessions && s.Tokens > 0)
            parts.Add($"{UsageCenter.Compact(s.Tokens)} tokens");
        else if (s.TokensMeasured > 0)
            parts.Add($"{UsageCenter.Compact(s.Tokens)} tokens across {s.TokensMeasured}");
        if (s.Failed > 0) parts.Add($"{s.Failed} failed");
        return string.Join(" · ", parts);
    }

    /// "3h 40m" / "12m" / "<1m" — the same vocabulary `Session.Elapsed` uses, so the
    /// live rows and the digest do not describe time two different ways.
    public static string Duration(double seconds)
    {
        var s = double.IsFinite(seconds) ? (long)Math.Clamp(Math.Truncate(seconds), -9.2e18, 9.2e18) : 0;
        if (s < 60) return "<1m";
        if (s < 3600) return $"{s / 60}m";
        long h = s / 3600, m = s % 3600 / 60;
        return m == 0 ? $"{h}h" : $"{h}h {m}m";
    }

    /// One row: "AgentBar · 34m · 1.2M · 7 files +210 −80".
    ///
    /// Every clause after the name is dropped when it is not known, so a row never
    /// pads itself out with zeroes to look complete.
    public static string Line(Entry e)
    {
        var parts = new List<string> { e.Project.Length == 0 ? e.ResolvedAgent.Name : e.Project };
        if (e.Duration is { } d) parts.Add(Duration(d));
        if (e.Weight is { } w && w.Total > 0) parts.Add(UsageCenter.Compact(w.Total));
        if (e.Change is { } c) parts.Add(WorkDiff.Describe(c));
        return string.Join(" · ", parts);
    }
}
