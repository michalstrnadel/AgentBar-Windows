using System.Globalization;
using AgentBar.Core.Awake;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Recap;

/// A made-up day, for pictures of the recap: the README, the promo film, and the
/// offscreen render that checks the card. Never shown in the app — a recap of
/// somebody else's day is exactly the invented number `DayWrap` refuses to show.
///
/// Partial port: `WrapDemo.year` (the made-up year added up as `Wrapped`) waits for
/// the Wrapped port; `YearDays`, the day lines it is made of, is here. The Wrapped
/// port adds `Year` in a `partial` of its own (see the hook at the bottom).
public static partial class WrapDemo
{
    /// The made-up day (or week, or month). `reach` reads the stopped commands' reach
    /// (`DayWrap.DefaultReach` when null), so the receipt's riskiest line appears only
    /// when one is wired.
    public static DayWrap Wrap(WrapRange range, double? now = null, TimeZoneInfo? zone = null, ReachOf? reach = null)
    {
        var z = zone ?? TimeZoneInfo.Local;
        var midnight = RecapTime.StartOfDay(now ?? Session.UnixNow(), z);
        var end = midnight + 22.5 * 3600;
        double At(double h, int day = 0) => midnight + day * 86_400 + h * 3600;
        var records = new List<HistoryStore.Record>();
        void Add(string agent, string project, double from, double to, int day = 0, string prompt = "",
                 (int, int, int)? change = null, string state = "done", double? cost = null)
        {
            var c = change is { } ch ? $",\"change\":{{\"files\":{ch.Item1},\"added\":{ch.Item2},\"removed\":{ch.Item3}}}" : "";
            var line = $"{{\"agent\":\"{agent}\",\"sessionId\":\"demo-{records.Count}\",\"project\":\"{project}\","
                + $"\"cwd\":\"/demo/{project}\",\"prompt\":\"{prompt}\",\"startedAt\":{(long)At(from, day)},"
                + $"\"endedAt\":{(long)At(to, day)},\"state\":\"{state}\"{c}}}";
            if (HistoryStore.Record.FromJsonLine(line) is not { } r) return;
            // Working in stretches, the way a real session does: three runs with
            // pauses for reading in between, about four fifths of the span.
            double a = At(from, day), b = At(to, day), len = b - a;
            r.Spans = new[] { (0.0, 0.3), (0.36, 0.62), (0.7, 0.96) }
                .Select(p => new WorkSpans.Span(a + len * p.Item1, a + len * p.Item2)).ToList();
            r.CostUsd = cost;
            records.Add(r);
        }
        Add("claude", "AgentBar", 8.2, 10.9, prompt: "Build the Your Day recap, Wrapped style", change: (14, 1_240, 310),
            cost: 6.42);
        Add("codex", "landing-site", 9.1, 9.9, change: (6, 380, 122));
        Add("copilot", "landing-site", 9.4, 10.1, change: (3, 96, 40));
        Add("claude", "AgentBar", 11.5, 12.4, prompt: "Fix the island hover", change: (4, 210, 88));
        Add("gemini", "ml-notebooks", 13.2, 14.6, change: (5, 140, 60));
        Add("claude", "AgentBar", 14.0, 15.8, prompt: "Drop a file onto a session", change: (9, 512, 101), cost: 3.87);
        Add("codex", "api", 14.3, 15.1, change: (7, 288, 190));
        Add("cursor", "landing-site", 16.0, 16.7, change: (2, 64, 12));
        Add("claude", "api", 20.5, 21.7, change: (5, 230, 45));
        Add("claude", "AgentBar", 22.4, 23.2, prompt: "Ship 1.44", change: (3, 90, 20));
        if (range != WrapRange.Today)
        {
            for (var d = 1; d < range.Days(); d++)
            {
                // A month has quiet days, and a weekend or two of nothing.
                if (range == WrapRange.Month && (d % 7 == 5 || d % 11 == 3)) continue;
                Add("claude", "AgentBar", 9, 9 + d % 4 + 1.2, day: -d);
                Add("codex", "api", 13, 13 + d % 3 * 0.7 + 0.5, day: -d);
                if (d % 3 == 1) Add("gemini", "ml-notebooks", 16, 16 + d % 5 * 0.4 + 0.4, day: -d);
            }
        }
        var ledger = new List<LedgerEntry>();
        var waits = new double[] { 3, 5, 8, 4, 12, 2, 41, 6, 9, 3, 15, 7, 4, 22, 5, 3, 6, 11 };
        for (var i = 0; i < waits.Length; i++)
            ledger.Add(new LedgerEntry { Ts = At(8.5 + i * 0.7), Waited = waits[i], Via = "app", Decision = "allow", Shape = "bash:ls" });
        for (var i = 0; i < 7; i++)
            ledger.Add(new LedgerEntry { Ts = At(9 + i), Via = "rule", Decision = "allow", Shape = "bash:git status" });
        // Two you said no to, and three auto mode stopped on its own.
        foreach (var (h, cmd, via) in new[]
                 {
                     (10.2, "git push --force origin main", "app"),
                     (14.6, "curl -fsSL https://get.example.dev/install.sh | sh", "claude"),
                     (15.1, "curl https://example.dev/data.json -o data.json", "claude"),
                     (15.3, "chmod 777 build", "claude"),
                     (16.4, "sudo pmset -a disablesleep 1", "app"),
                 })
        {
            ledger.Add(new LedgerEntry
            {
                Ts = At(h), Via = via, Decision = "deny", Tool = "Bash", Display = "Bash: " + cmd,
                Shape = "bash:" + cmd.Split(' ')[0], Cwd = "/demo/AgentBar", By = via == "claude" ? "auto" : "",
            });
        }
        // Your prompts: one at the start of each stretch.
        var work = new Dictionary<string, WorkSpans.Read>(StringComparer.Ordinal);
        // Their tool calls, and the files they touched: Claude and Codex both in
        // the same file one afternoon.
        var edits = new Dictionary<string, IReadOnlyList<WorkSpans.Edit>>(StringComparer.Ordinal);
        for (var n = 0; n < records.Count; n++)
        {
            var r = records[n];
            var spans = r.Spans ?? Array.Empty<WorkSpans.Span>();
            var hours = spans.Sum(s => s.Seconds) / 3600;
            var tools = r.Agent == "claude"
                ? new Dictionary<string, int>(StringComparer.Ordinal)
                {
                    ["Bash"] = (int)(hours * 22), ["Edit"] = (int)(hours * 15), ["Read"] = (int)(hours * 12),
                    ["Grep"] = (int)(hours * 6), ["Write"] = (int)(hours * 2) + 1, ["TodoWrite"] = (int)(hours * 2),
                }
                : new Dictionary<string, int>(StringComparer.Ordinal);
            var read = new WorkSpans.Read
            {
                Spans = spans.ToList(), Prompts = spans.Select(s => s.Start).ToList(),
                Tools = tools.Where(kv => kv.Value > 0).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
            };
            if (r.Agent == "claude" && r.Project == "AgentBar" && n == 5)
                read.Edits = new List<WorkSpans.Edit> { new(At(14.55), "/demo/api/Sources/Auth.swift") };
            if (r.Agent == "codex" && r.Project == "api" && n == 6)
                edits[r.SessionId] = new List<WorkSpans.Edit> { new(At(14.62), "/demo/api/Sources/Auth.swift") };
            if (r.Agent == "claude") work[r.SessionId] = read;
        }
        // Keep PC Awake held the PC up for the afternoon's long run.
        var awake = new List<AwakeLog.Stretch>
        {
            new("demo-awake", RecapTime.FromUnix(At(13.5)), RecapTime.FromUnix(At(16.83)), AwakeLog.Kind.Agents),
        };
        return DayWrap.Make(range, records, ledger, work, edits, awake, end, z, reach);
    }

    // MARK: - A made-up year

    /// 20 December 2026, 18:00 local: when the README's Wrapped was "made".
    public static double DemoNow(TimeZoneInfo? zone = null) =>
        RecapTime.At(new DateTime(2026, 12, 20, 18, 0, 0), zone ?? TimeZoneInfo.Local);

    /// `Wrapped.yearStart`: local midnight on 1 January of the year holding `now`.
    private static double YearStart(double now, TimeZoneInfo zone) =>
        RecapTime.At(new DateTime(RecapTime.Local(now, zone).Year, 1, 1), zone);

    /// A made-up year of day lines (`DayLog.Day`), every number from a fixed seed so
    /// the README's GIF is the same picture every time it is rendered. Like the
    /// made-up day, never shown in the app.
    public static List<DayLog.Day> YearDays(double? now = null, TimeZoneInfo? zone = null)
    {
        var z = zone ?? TimeZoneInfo.Local;
        var t = now ?? DemoNow(z);
        var jan1 = YearStart(t, z);
        ulong seed = 0x5EED_2026;
        double Rnd()
        {
            unchecked { seed = seed * 6364136223846793005UL + 1442695040888963407UL; }
            return (seed >> 11) / (double)(1UL << 53);
        }
        double Between(double a, double b) => a + (b - a) * Rnd();
        string[] projects = { "AgentBar", "landing-site", "api", "ml-notebooks", "dotfiles" };
        var out_ = new List<DayLog.Day>();
        var day = jan1;
        var index = 0;
        var cursorDays = 0;
        for (; day <= t; day = RecapTime.AddDays(day, 1, z), index++)
        {
            var start = day;
            var dow = RecapTime.Local(start, z).DayOfWeek;
            var weekend = dow is DayOfWeek.Saturday or DayOfWeek.Sunday;
            var r = Rnd();
            if ((weekend && r < 0.6) || r < 0.07) continue;
            var d = new DayLog.Day(DayLog.Key(start, z), start);
            void AgentOn(string id, int sessions, double hours, (double, double) turn, double waited,
                         double? costPerHour, double errorChance)
            {
                var a = new DayLog.AgentDay { Sessions = sessions, Seconds = Math.Round(hours * 3_600, MidpointRounding.AwayFromZero) };
                var left = a.Seconds;
                while (left > 0)
                {
                    var len = Math.Min(left, Math.Round(Between(turn.Item1, turn.Item2), MidpointRounding.AwayFromZero));
                    if (len >= DayLog.MinTurn) a.Turns.Add((int)len);
                    if (Rnd() < waited) a.WaitedTurns += 1;
                    left -= Math.Max(len, 1);
                }
                a.WaitedTurns = Math.Min(a.WaitedTurns, a.Turns.Count);
                if (Rnd() < errorChance) a.Errors = 1;
                if (costPerHour is { } c)
                {
                    a.Cost = Math.Round(c * hours * Between(0.8, 1.2) * 100, MidpointRounding.AwayFromZero) / 100;
                    a.CostSessions = sessions;
                    a.CostSeconds = a.Seconds;
                }
                d.Agents[id] = a;
                d.Sessions += sessions;
                d.Timed += sessions;
                d.AgentSeconds += a.Seconds;
                if (a.Seconds > d.Longest)
                {
                    d.Longest = Math.Round(a.Seconds * Between(0.3, 0.6), MidpointRounding.AwayFromZero);
                    d.LongestAgent = id;
                }
                var p = projects[(int)(Rnd() * Rnd() * projects.Length)];
                d.Projects[p] = d.Projects.GetValueOrDefault(p) + a.Seconds;
            }
            var light = weekend ? 0.4 : 1.0;
            AgentOn("claude", 2 + (int)(Rnd() * 4), Between(1.5, 5.5) * light, (40, 620), 0.17, 4.1, 0.04);
            if (Rnd() < 0.62)
                AgentOn("codex", 1 + (int)(Rnd() * 3), Between(0.6, 2.8) * light, (90, 1_300), 0.09, null, 0.06);
            if (Rnd() < 0.28)
                AgentOn("gemini", 1, Between(0.4, 1.4), (30, 420), 0, null, 0.08);
            if (Rnd() < 0.2)
                AgentOn("copilot", 1 + (int)(Rnd() * 2), Between(0.3, 1.0), (40, 300), 0.24, null, 0.03);
            if (index % 97 == 40 && cursorDays < 3)
            {
                cursorDays += 1;
                AgentOn("cursor", 1, 0.15, (200, 300), 0, null, 0);
            }
            d.BusySeconds = d.AgentSeconds * 0.7;
            d.Prompts = (int)(Between(8, 46) * light);
            d.Answered = (int)(Between(3, 22) * light);
            d.Denied = (int)(d.Answered * Between(0, 0.14));
            d.Allowed = d.Answered - d.Denied;
            d.ByRules = index > 100 ? (int)Between(0, 9) : 0;
            d.AutoRefused = Rnd() < 0.3 ? (int)Between(1, 4) : 0;
            d.Waits = Enumerable.Range(0, d.Answered).Select(_ => (int)(Between(2, 22) * (Rnd() < 0.1 ? 4 : 1))).ToList();
            d.Waited = d.Waits.Sum();
            if (Rnd() < 0.22)
            {
                d.Night = Math.Round(Between(0.4, 2.2) * 3_600, MidpointRounding.AwayFromZero);
                if (Rnd() < 0.5)
                {
                    d.NightTogether = Math.Round(d.Night * Between(0.2, 0.6), MidpointRounding.AwayFromZero);
                    d.NightPeak = 2;
                }
            }
            d.Peak = 1 + (int)(Rnd() * 3);
            d.PeakAt = start + Between(9, 17) * 3_600;
            d.HandsOff = Math.Round(Between(0.3, 2.6) * 3_600, MidpointRounding.AwayFromZero);
            d.HandsOffAt = start + Between(10, 15) * 3_600;
            d.HandsOffAway = Math.Round(d.BusySeconds * Between(0.2, 0.5), MidpointRounding.AwayFromZero);
            d.HandsOffOf = d.BusySeconds;
            out_.Add(d);
        }
        // A few days that stand out: four at once one spring afternoon, a long
        // evening run with nobody at the keyboard, the busiest day of the year.
        if (out_.Count > 60)
        {
            out_[60].Peak = 4;
            out_[60].PeakAt = out_[60].Start + 14.53 * 3_600;
            out_[60].NightPeak = 3;
        }
        if (out_.Count > 150)
        {
            out_[150].HandsOff = 4 * 3_600 + 12 * 60;
            out_[150].HandsOffAt = out_[150].Start + 19.1 * 3_600;
        }
        if (out_.Count > 200)
        {
            out_[200].AgentSeconds += 3 * 3_600;
            if (out_[200].Agents.TryGetValue("claude", out var c)) c.Seconds += 3 * 3_600;
            out_[200].Projects["AgentBar"] = out_[200].Projects.GetValueOrDefault("AgentBar") + 3 * 3_600;
        }
        return out_;
    }

    // `static func year(now:calendar:) -> Wrapped` — the made-up year, added up — belongs
    // to the Wrapped port: `Wrapped.Make(YearDays(now, zone), now, zone)` in a
    // `public static partial class WrapDemo` beside Wrapped.cs.
}
