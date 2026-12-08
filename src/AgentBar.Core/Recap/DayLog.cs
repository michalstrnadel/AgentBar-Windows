using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using AgentBar.Core.Home;
using AgentBar.Core.Json;
using AgentBar.Core.Sessions;
using AgentBar.Core.Text;

namespace AgentBar.Core.Recap;

/// One line per day, kept for as long as a year-in-review needs: `days.jsonl`.
///
/// `history.jsonl` and `decisions.jsonl` keep thirty days — long enough for "what
/// did I do this sprint", and the right length for files that carry prompts and
/// command lines. A year needs something else: the totals of each day, and nothing
/// a stranger should not read. So the app writes one aggregate line per local day,
/// once that day is over, from the same history and ledger Your Day reads:
///
/// - **What goes in**: counts and seconds per agent, the length of each turn, how
///   many of them waited on you, errors, cost where it was measured; seconds per
///   project *name*; your decisions as counts and how long each one kept an agent
///   waiting. No prompt, label, command, path, session id or model.
/// - **What it is**: a cache of numbers that were already on disk. Losing the file
///   loses the past, not anything that can be recomputed; it is back-filled from
///   whatever the thirty-day journals still hold, and every day it covers is a day
///   those journals covered whole.
///
/// A day is written while it is going on too (it changes as sessions end), and is
/// left alone once it is more than a day old: by then nothing can end in it any more.
/// Only the desktop app writes it, by an atomic replace (`docs/protocol.md`).
public static class DayLog
{
    public static string FilePath(string? home = null) => AgentBarHome.PathOf("days.jsonl", home);

    /// About two years and two months: a "this year" in late December and the whole
    /// of the year before it, with room to spare.
    public const int MaxDays = 800;
    /// A working stretch shorter than this is a state flickering, not a turn.
    public const double MinTurn = 5;
    /// The most turn lengths or answer waits one line keeps per list: a bound on a
    /// line's size for a day that went very wrong. A median over 400 is the median.
    public const int MaxListed = 400;
    /// A request asked within this long after a stretch ended was that turn stopping
    /// to wait for you.
    public const double AskedAfter = 60;

    /// One agent's day.
    public sealed class AgentDay : IEquatable<AgentDay>
    {
        /// What a generic agent called itself (`HistoryStore.Record.AgentName`).
        public string Name { get; set; } = "";
        public int Sessions { get; set; }
        /// Working seconds, from the stretches (`WorkSpans`), clipped to the day.
        public double Seconds { get; set; }
        /// Each turn's length in whole seconds: a working stretch of `MinTurn` or more.
        public List<int> Turns { get; set; } = new();
        /// Turns during which, or right after which, a request of theirs waited on you.
        public int WaitedTurns { get; set; }
        /// Sessions that ended in `error` — the agent's own report, never a decayed row.
        public int Errors { get; set; }
        /// What the sessions that ended today had cost, where a number was kept
        /// (`CostUsd`), and the working seconds of exactly those sessions.
        public double Cost { get; set; }
        public int CostSessions { get; set; }
        public double CostSeconds { get; set; }

        public AgentDay Copy() => new()
        {
            Name = Name, Sessions = Sessions, Seconds = Seconds, Turns = Turns.ToList(), WaitedTurns = WaitedTurns,
            Errors = Errors, Cost = Cost, CostSessions = CostSessions, CostSeconds = CostSeconds,
        };

        public bool Equals(AgentDay? o) => o is not null && Name == o.Name && Sessions == o.Sessions
            && Seconds.Equals(o.Seconds) && Turns.SequenceEqual(o.Turns) && WaitedTurns == o.WaitedTurns
            && Errors == o.Errors && Cost.Equals(o.Cost) && CostSessions == o.CostSessions && CostSeconds.Equals(o.CostSeconds);
        public override bool Equals(object? obj) => Equals(obj as AgentDay);
        public override int GetHashCode() => HashCode.Combine(Name, Sessions, Seconds, Turns.Count, Errors);

        public SortedDictionary<string, object> Json()
        {
            var o = new SortedDictionary<string, object>(StringComparer.Ordinal)
            {
                ["sessions"] = Sessions, ["seconds"] = RecapTime.Round(Seconds), ["turns"] = Turns,
                ["waitedTurns"] = WaitedTurns, ["errors"] = Errors,
            };
            if (Name.Length > 0) o["name"] = Name;
            // Absent rather than zero: nobody measured it.
            if (CostSessions > 0)
            {
                o["cost"] = Math.Round(Cost * 10_000, MidpointRounding.AwayFromZero) / 10_000;
                o["costSessions"] = CostSessions;
                o["costSeconds"] = RecapTime.Round(CostSeconds);
            }
            return o;
        }

        public static AgentDay FromJson(JsonElement o)
        {
            int Int(string k) => (int)Math.Max(0, JsonRead.NSNumberIntValue(JsonRead.Get(o, k)) ?? 0);
            var a = new AgentDay
            {
                Name = Session.DisplayName(JsonRead.Get(o, "name")),
                Sessions = Int("sessions"),
                Seconds = Int("seconds"),
                Turns = JsonRead.Array(JsonRead.Get(o, "turns"))
                    .Select(e => JsonRead.NSNumberIntValue(e)).Where(n => n is > 0).Select(n => (int)n!.Value)
                    .Take(MaxListed).ToList(),
                Errors = Int("errors"),
            };
            a.WaitedTurns = Math.Min(Int("waitedTurns"), a.Turns.Count);
            if (JsonRead.AsNSNumber(JsonRead.Get(o, "cost")) is { } c && double.IsFinite(c) && c >= 0 && c < 1e6)
            {
                a.Cost = c;
                a.CostSessions = Int("costSessions");
                a.CostSeconds = Int("costSeconds");
            }
            return a;
        }
    }

    public sealed class Day : IEquatable<Day>
    {
        /// "2026-12-01", local.
        public string Key { get; set; }
        /// Local midnight that began it.
        public double Start { get; set; }
        public int Sessions { get; set; }
        public int Timed { get; set; }
        public int Failed { get; set; }
        public int Prompts { get; set; }
        public int Comebacks { get; set; }
        public double AgentSeconds { get; set; }
        public double BusySeconds { get; set; }
        public Dictionary<string, AgentDay> Agents { get; set; } = new(StringComparer.Ordinal);
        /// Working seconds by project name; a project whose sessions had no stretches is 0.
        public Dictionary<string, double> Projects { get; set; } = new(StringComparer.Ordinal);
        /// Your own answers, and what your rules and auto mode decided.
        public int Answered { get; set; }
        public int Allowed { get; set; }
        public int Denied { get; set; }
        public int ByRules { get; set; }
        public int AutoRefused { get; set; }
        /// Seconds agents sat blocked on your answers, in all and one by one.
        public double Waited { get; set; }
        public List<int> Waits { get; set; } = new();
        public double Night { get; set; }
        public double NightTogether { get; set; }
        public int NightPeak { get; set; }
        public int Peak { get; set; }
        public double PeakAt { get; set; }
        /// The day's longest stretch with nothing from you, and when it began; the
        /// work done more than ten minutes after you last touched anything, and the
        /// busy time that is measured against (`DayWrap.HandsOff`).
        public double HandsOff { get; set; }
        public double HandsOffAt { get; set; }
        public double HandsOffAway { get; set; }
        public double HandsOffOf { get; set; }
        /// The longest single working stretch, and whose.
        public double Longest { get; set; }
        public string LongestAgent { get; set; } = "";

        public Day(string day, double start) { Key = day; Start = start; }

        public bool IsEmpty => Sessions == 0 && Answered == 0 && ByRules == 0 && AutoRefused == 0;

        public Day Copy()
        {
            var d = (Day)MemberwiseClone();
            d.Agents = Agents.ToDictionary(kv => kv.Key, kv => kv.Value.Copy(), StringComparer.Ordinal);
            d.Projects = new Dictionary<string, double>(Projects, StringComparer.Ordinal);
            d.Waits = Waits.ToList();
            return d;
        }

        public bool Equals(Day? o) => o is not null && Key == o.Key && Start.Equals(o.Start) && Sessions == o.Sessions
            && Timed == o.Timed && Failed == o.Failed && Prompts == o.Prompts && Comebacks == o.Comebacks
            && AgentSeconds.Equals(o.AgentSeconds) && BusySeconds.Equals(o.BusySeconds)
            && Agents.Count == o.Agents.Count && Agents.All(kv => o.Agents.TryGetValue(kv.Key, out var v) && kv.Value.Equals(v))
            && Projects.Count == o.Projects.Count && Projects.All(kv => o.Projects.TryGetValue(kv.Key, out var v) && kv.Value.Equals(v))
            && Answered == o.Answered && Allowed == o.Allowed && Denied == o.Denied && ByRules == o.ByRules
            && AutoRefused == o.AutoRefused && Waited.Equals(o.Waited) && Waits.SequenceEqual(o.Waits)
            && Night.Equals(o.Night) && NightTogether.Equals(o.NightTogether) && NightPeak == o.NightPeak
            && Peak == o.Peak && PeakAt.Equals(o.PeakAt) && HandsOff.Equals(o.HandsOff) && HandsOffAt.Equals(o.HandsOffAt)
            && HandsOffAway.Equals(o.HandsOffAway) && HandsOffOf.Equals(o.HandsOffOf) && Longest.Equals(o.Longest)
            && LongestAgent == o.LongestAgent;
        public override bool Equals(object? obj) => Equals(obj as Day);
        public override int GetHashCode() => HashCode.Combine(Key, Start, Sessions, AgentSeconds);

        public SortedDictionary<string, object> Json()
        {
            var o = new SortedDictionary<string, object>(StringComparer.Ordinal)
            {
                ["v"] = 1, ["day"] = Key, ["start"] = (long)Start,
                ["sessions"] = Sessions, ["timed"] = Timed, ["failed"] = Failed, ["prompts"] = Prompts,
                ["comebacks"] = Comebacks,
                ["agentSeconds"] = RecapTime.Round(AgentSeconds), ["busySeconds"] = RecapTime.Round(BusySeconds),
                ["agents"] = new SortedDictionary<string, object>(Agents.ToDictionary(kv => kv.Key, kv => (object)kv.Value.Json()),
                                                                StringComparer.Ordinal),
                ["projects"] = new SortedDictionary<string, int>(Projects.ToDictionary(kv => kv.Key, kv => RecapTime.Round(kv.Value)),
                                                                StringComparer.Ordinal),
                ["answered"] = Answered, ["allowed"] = Allowed, ["denied"] = Denied, ["byRules"] = ByRules,
                ["autoRefused"] = AutoRefused, ["waited"] = RecapTime.Round(Waited), ["waits"] = Waits,
                ["night"] = RecapTime.Round(Night), ["nightTogether"] = RecapTime.Round(NightTogether), ["nightPeak"] = NightPeak,
                ["peak"] = Peak, ["peakAt"] = (long)PeakAt,
                ["handsOff"] = RecapTime.Round(HandsOff), ["handsOffAt"] = (long)HandsOffAt,
                ["handsOffAway"] = RecapTime.Round(HandsOffAway), ["handsOffOf"] = RecapTime.Round(HandsOffOf),
                ["longest"] = RecapTime.Round(Longest),
            };
            if (LongestAgent.Length > 0) o["longestAgent"] = LongestAgent;
            return o;
        }

        /// The line as the file holds it: sorted keys, no spaces.
        public string JsonLine() => JsonSerializer.Serialize(Json(), LineOptions);

        public static Day? FromJsonLine(string jsonLine)
        {
            JsonDocument doc;
            try { doc = JsonDocument.Parse(jsonLine); }
            catch (JsonException) { return null; }
            using (doc)
            {
                var o = doc.RootElement;
                if (o.ValueKind != JsonValueKind.Object) return null;
                if (JsonRead.AsString(JsonRead.Get(o, "day")) is not { } day || Chars.Count(day) != 10) return null;
                if (JsonRead.AsNSNumber(JsonRead.Get(o, "start")) is not { } start) return null;
                int Int(string k) => (int)Math.Max(0, JsonRead.NSNumberIntValue(JsonRead.Get(o, k)) ?? 0);
                double Secs(string k) => Int(k);
                var d = new Day(day, start)
                {
                    Sessions = Int("sessions"), Timed = Int("timed"), Failed = Int("failed"),
                    Prompts = Int("prompts"), Comebacks = Int("comebacks"),
                    AgentSeconds = Secs("agentSeconds"), BusySeconds = Secs("busySeconds"),
                    Answered = Int("answered"), Allowed = Int("allowed"), Denied = Int("denied"),
                    ByRules = Int("byRules"), AutoRefused = Int("autoRefused"), Waited = Secs("waited"),
                    Night = Secs("night"), NightTogether = Secs("nightTogether"), NightPeak = Int("nightPeak"),
                    Peak = Int("peak"), PeakAt = Secs("peakAt"),
                    HandsOff = Secs("handsOff"), HandsOffAt = Secs("handsOffAt"),
                    HandsOffAway = Secs("handsOffAway"), HandsOffOf = Secs("handsOffOf"),
                    Longest = Secs("longest"),
                    LongestAgent = JsonRead.AsString(JsonRead.Get(o, "longestAgent")) ?? "",
                };
                if (JsonRead.Get(o, "agents") is { ValueKind: JsonValueKind.Object } agents)
                    foreach (var p in agents.EnumerateObject())
                    {
                        if (p.Value.ValueKind != JsonValueKind.Object || p.Name.Length == 0) continue;
                        d.Agents[p.Name] = AgentDay.FromJson(p.Value);
                    }
                if (JsonRead.Get(o, "projects") is { ValueKind: JsonValueKind.Object } projects)
                    foreach (var p in projects.EnumerateObject())
                        if (p.Name.Length > 0) d.Projects[p.Name] = Math.Max(0, JsonRead.AsNSNumber(p.Value) ?? 0);
                d.Waits = JsonRead.Array(JsonRead.Get(o, "waits"))
                    .Select(e => JsonRead.NSNumberIntValue(e)).Where(n => n is > 0).Select(n => (int)n!.Value).ToList();
                return d;
            }
        }
    }

    private static readonly JsonSerializerOptions LineOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // MARK: - Computing a day (pure)

    /// The day that began at `dayStart` and ends at `dayEnd`, from the journals as
    /// Your Day reads them: the sessions that ended in it, their stretches clipped
    /// to it, and the decisions made in it.
    public static Day Compute(double dayStart, double dayEnd, IReadOnlyList<HistoryStore.Record> history,
                              IReadOnlyList<LedgerEntry> ledger,
                              IReadOnlyDictionary<string, WorkSpans.Read>? work = null, TimeZoneInfo? zone = null)
    {
        var z = zone ?? TimeZoneInfo.Local;
        work ??= new Dictionary<string, WorkSpans.Read>();
        // Your Day's own sums, for a day that ends at `dayEnd`: one source of truth
        // for the night shift, the hands-off stretch and the peak.
        var w = DayWrap.Make(WrapRange.Today, history, ledger, work, now: dayEnd, zone: z);
        var d = new Day(Key(dayStart, z), dayStart)
        {
            Sessions = w.Sessions, Timed = w.Timed, Failed = w.Failed, Prompts = w.Prompts, Comebacks = w.Comebacks,
            AgentSeconds = w.AgentSeconds, BusySeconds = w.BusySeconds,
            Answered = w.Waits.Answered, Allowed = w.Receipt.Approvals, Denied = w.Receipt.Denials,
            ByRules = w.Waits.ByRules, AutoRefused = w.Waits.AutoRefused.Count, Waited = w.Waits.Waited,
            Night = w.NightSeconds, NightTogether = w.NightTogether, NightPeak = w.NightPeak,
            Peak = w.Peak, PeakAt = w.PeakAt,
            HandsOff = w.HandsOffLongest, HandsOffAt = w.HandsOffAt, HandsOffAway = w.HandsOffSeconds, HandsOffOf = w.HandsOffOf,
        };
        if (w.Longest is { } l) { d.Longest = l.Seconds; d.LongestAgent = l.Agent; }

        double start = w.Start, end = w.End;
        var decisions = ledger.Where(r => r.Ts >= start && r.Ts <= end).ToList();
        d.Waits = decisions.Where(r => r.IsPersonal).Select(r => RecapTime.Round(r.Waited)).Where(x => x > 0)
            .Take(MaxListed).ToList();
        // When each of your answers was asked for, by session: what tells a turn that
        // stopped to wait on you from one that simply finished.
        var asked = new Dictionary<string, List<double>>(StringComparer.Ordinal);
        foreach (var r in ledger)
        {
            if (!r.IsPersonal || r.SessionId.Length == 0) continue;
            if (!asked.TryGetValue(r.SessionId, out var list)) asked[r.SessionId] = list = new();
            list.Add(r.Ts - Math.Max(0, r.Waited));
        }

        foreach (var r in history)
        {
            if (!(r.EndedAt >= start && r.EndedAt <= end)) continue;
            var a = d.Agents.TryGetValue(r.Agent, out var had) ? had : new AgentDay { Name = r.AgentName };
            a.Sessions += 1;
            if (r.State == "error" && !r.Decayed) a.Errors += 1;
            IReadOnlyList<WorkSpans.Span> known = work.TryGetValue(r.SessionId, out var read) ? read.Spans
                : r.Spans ?? (IReadOnlyList<WorkSpans.Span>)Array.Empty<WorkSpans.Span>();
            var spans = WorkSpans.Clipped(known, start, end);
            var seconds = spans.Sum(s => s.Seconds);
            a.Seconds += seconds;
            var questions = asked.TryGetValue(r.SessionId, out var q) ? q : new List<double>();
            foreach (var s in spans)
            {
                if (!(s.Seconds >= MinTurn)) continue;
                if (a.Turns.Count < MaxListed) a.Turns.Add(RecapTime.Round(s.Seconds));
                if (questions.Any(t => t >= s.Start - 5 && t <= s.End + AskedAfter)) a.WaitedTurns += 1;
            }
            if (r.CostUsd is { } c)
            {
                a.Cost += c;
                a.CostSessions += 1;
                a.CostSeconds += seconds;
            }
            d.Agents[r.Agent] = a;
            var name = r.Project.Length == 0 ? PathText.LastComponent(r.Cwd) : r.Project;
            if (name.Length > 0) d.Projects[name] = d.Projects.GetValueOrDefault(name) + seconds;
        }
        return d;
    }

    /// Every local day from the one holding `from` to the one holding `to`, each
    /// computed whole (the last one up to `to`).
    public static List<Day> Days(double from, double to, IReadOnlyList<HistoryStore.Record> history,
                                 IReadOnlyList<LedgerEntry> ledger,
                                 IReadOnlyDictionary<string, WorkSpans.Read>? work = null, TimeZoneInfo? zone = null)
    {
        var z = zone ?? TimeZoneInfo.Local;
        var out_ = new List<Day>();
        var day = RecapTime.StartOfDay(from, z);
        while (day <= to)
        {
            var next = RecapTime.AddDays(day, 1, z);
            var end = Math.Min(next - 0.001, to);
            out_.Add(Compute(day, end, history, ledger, work, z));
            day = next;
        }
        return out_;
    }

    /// "2026-12-01" for the local day holding `t`.
    public static string Key(double t, TimeZoneInfo? zone = null) =>
        RecapTime.Local(t, zone ?? TimeZoneInfo.Local).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // MARK: - Keeping the file

    /// The days to (re)compute now, and the ones to leave as they are: a day already
    /// in the file is left alone once it is two days old; a missing one is filled in
    /// as long as the journals cover it whole — from the first midnight after their
    /// thirty days began. Returns local midnights, oldest first.
    public static List<double> Due(IReadOnlySet<string> existing, double now, TimeZoneInfo? zone = null,
                                   double keep = HistoryStore.MaxAge)
    {
        var z = zone ?? TimeZoneInfo.Local;
        var today = RecapTime.StartOfDay(now, z);
        var yesterday = RecapTime.AddDays(today, -1, z);
        var oldest = RecapTime.StartOfDay(now - keep, z);
        var day = RecapTime.AddDays(oldest, 1, z);
        var out_ = new List<double>();
        while (day <= today)
        {
            if (day >= yesterday || !existing.Contains(Key(day, z))) out_.Add(day);
            day = RecapTime.AddDays(day, 1, z);
        }
        return out_;
    }

    /// The file's days merged with freshly computed ones: a computed day replaces
    /// the line it shares a date with; an empty computed day adds nothing. Oldest
    /// first, at most `MaxDays`.
    public static List<Day> Merged(IReadOnlyList<Day> existing, IReadOnlyList<Day> fresh)
    {
        var byDay = new Dictionary<string, Day>(StringComparer.Ordinal);
        foreach (var d in existing) byDay[d.Key] = d;
        foreach (var d in fresh) if (!d.IsEmpty) byDay[d.Key] = d;
        var all = byDay.Values.OrderBy(d => d.Key, StringComparer.Ordinal).ToList();
        return all.Skip(Math.Max(0, all.Count - MaxDays)).ToList();
    }

    /// Every line that parses, one per date (the last line for a date wins), oldest first.
    public static List<Day> Read(string? path = null)
    {
        string text;
        try { text = File.ReadAllText(path ?? FilePath(), Encoding.UTF8); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
                                      or NotSupportedException) { return new(); }
        var byDay = new Dictionary<string, Day>(StringComparer.Ordinal);
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            if (Day.FromJsonLine(line) is { } d) byDay[d.Key] = d;
        return byDay.Values.OrderBy(d => d.Key, StringComparer.Ordinal).ToList();
    }

    /// The whole file, replaced in one step: written beside it, then moved over it.
    public static void Write(IReadOnlyList<Day> days, string? path = null)
    {
        var file = path ?? FilePath();
        var body = string.Join("\n", days.Select(d => d.JsonLine()));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var tmp = file + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(tmp, body.Length == 0 ? "" : body + "\n", new UTF8Encoding(false));
            File.Move(tmp, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static readonly object Gate = new();

    /// Brings the file up to date from this PC's journals and returns every day in
    /// it. Reads the transcripts of the sessions behind the days it computes — off
    /// the UI thread. `transcripts` is injectable so tests read no home directory;
    /// `ledger` is the decision ledger's rows, mapped by the host (read only when a
    /// day is due — pass a function so an up-to-date file costs nothing).
    public static List<Day> Refresh(string? path = null, double? now = null, TimeZoneInfo? zone = null,
                                    IReadOnlyList<HistoryStore.Record>? history = null,
                                    Func<IReadOnlyList<LedgerEntry>>? ledger = null,
                                    Func<HistoryStore.Record, WorkSpans.Read?>? transcripts = null,
                                    string? home = null)
    {
        var z = zone ?? TimeZoneInfo.Local;
        var t = now ?? Session.UnixNow();
        var file = path ?? FilePath(home);
        lock (Gate)
        {
            var existing = Read(file);
            var due = Due(existing.Select(d => d.Key).ToHashSet(StringComparer.Ordinal), t, z);
            if (due.Count == 0) return existing;
            var all_ = history ?? HistoryStore.Read(HistoryStore.FilePath(home));
            var rows = ledger?.Invoke() ?? Array.Empty<LedgerEntry>();
            var read = transcripts ?? (r => Transcript(r, home));
            var fresh = new List<Day>();
            foreach (var start in due)
            {
                var next = RecapTime.AddDays(start, 1, z);
                var end = Math.Min(next - 0.001, t);
                var records = all_.Where(r => r.EndedAt >= start && r.EndedAt <= end).ToList();
                var work = new Dictionary<string, WorkSpans.Read>(StringComparer.Ordinal);
                foreach (var r in records) if (read(r) is { } w) work[r.SessionId] = w;
                fresh.Add(Compute(start, end, records, rows, work, z));
            }
            var merged = Merged(existing, fresh);
            if (!merged.SequenceEqual(existing)) Write(merged, file);
            return merged;
        }
    }

    /// A Claude session's stretches from its transcript, the way Your Day reads them.
    public static WorkSpans.Read? Transcript(HistoryStore.Record r, string? home = null) =>
        r.Agent == "claude" ? WorkSpans.Claude(r.SessionId, r.Cwd, home) : null;
}
