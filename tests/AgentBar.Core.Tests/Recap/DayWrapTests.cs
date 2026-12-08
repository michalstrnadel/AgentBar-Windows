using AgentBar.Core.Awake;
using AgentBar.Core.Recap;
using AgentBar.Core.Sessions;
using Xunit;

namespace AgentBar.Core.Tests.Recap;

/// A stand-in for the BlastRadius port, for the recap's tests only: the few commands
/// they stop, with the labels and severities BlastRadius gives them, most severe first.
internal static class FakeReach
{
    private static readonly string[] Order =
        { "sudo", "deletes", "force push", "git push", "pipes into a shell", "network", "permissions", "macOS settings" };

    public static IReadOnlyList<Reach> Of(string command, string cwd)
    {
        var found = new List<Reach>();
        var segments = command.Split('|');
        for (var i = 0; i < segments.Length; i++)
        {
            var words = segments[i].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var k = 0;
            if (words.Length > 0 && words[0] == "sudo") { found.Add(new("sudo", ReachSeverity.High)); k = 1; }
            if (k >= words.Length) continue;
            var head = words[k];
            if (i > 0 && head is "sh" or "bash" or "zsh") found.Add(new("pipes into a shell", ReachSeverity.High));
            if (head is "curl" or "wget") found.Add(new("network", ReachSeverity.Medium));
            if (head == "git" && words.Contains("push"))
                found.Add(words.Contains("--force") ? new("force push", ReachSeverity.High) : new("git push", ReachSeverity.Medium));
            if (head == "chmod" && words.Contains("777")) found.Add(new("permissions", ReachSeverity.Medium));
            if (head == "pmset") found.Add(new("macOS settings", ReachSeverity.Medium));
        }
        return found.DistinctBy(r => r.Label).OrderByDescending(r => r.Severity)
            .ThenBy(r => Array.IndexOf(Order, r.Label)).ToList();
    }
}

/// The recap's numbers. Every one is quotable, so every one is held to the same
/// rules as the Today digest: measured or absent, never guessed.
public sealed class DayWrapTests
{
    internal static readonly TimeZoneInfo Prague = TimeZoneInfo.FindSystemTimeZoneById("Europe/Prague");

    /// 2026-10-`day` at a given local hour:minute (day 0 is 30 September).
    internal static double At(int h, int m = 0, int day = 7) =>
        RecapTime.At(new DateTime(2026, 10, 1).AddDays(day - 1).AddHours(h).AddMinutes(m), Prague);

    /// A session that worked from `from` to `to` without a break, unless `spans`
    /// says when it really worked; `untimed` is a session with no stretches known.
    internal static HistoryStore.Record Record(string agent, string project, double from, double to,
                                               string state = "done", string prompt = "", string change = "",
                                               (double, double)[]? spans = null, bool untimed = false)
    {
        var c = change.Length == 0 ? "" : ",\"change\":" + change;
        var sp = "";
        if (!untimed)
        {
            var list = string.Join(",", (spans ?? new[] { (from, to) }).Select(s => $"[{(long)s.Item1},{(long)s.Item2}]"));
            sp = ",\"spans\":[" + list + "]";
        }
        var line = $"{{\"agent\":\"{agent}\",\"sessionId\":\"{Guid.NewGuid()}\",\"project\":\"{project}\",\"cwd\":\"/r/{project}\","
            + $"\"prompt\":\"{prompt}\",\"startedAt\":{(long)from},\"endedAt\":{(long)to},\"state\":\"{state}\"{c}{sp}}}";
        return HistoryStore.Record.FromJsonLine(line)!;
    }

    internal static LedgerEntry Decision(double ts, double waited, string via = "app") =>
        new() { Ts = ts, Waited = waited, Via = via, Decision = "allow", Shape = "bash:ls" };

    private static DayWrap Make(WrapRange range, IReadOnlyList<HistoryStore.Record> history, IReadOnlyList<LedgerEntry> ledger,
                                double now, Dictionary<string, WorkSpans.Read>? work = null,
                                Dictionary<string, IReadOnlyList<WorkSpans.Edit>>? edits = null,
                                IReadOnlyList<AwakeLog.Stretch>? awake = null) =>
        DayWrap.Make(range, history, ledger, work, edits, awake, now, Prague, FakeReach.Of);

    /// Keep PC Awake's stretches, cut at the day's edges: yesterday's evening
    /// that ran past midnight counts only from midnight.
    [Fact]
    public void KeptAwakeIsClippedToTheDay()
    {
        var awake = new List<AwakeLog.Stretch>
        {
            new("a", RecapTime.FromUnix(At(22, day: 6)), RecapTime.FromUnix(At(1)), AwakeLog.Kind.Indefinite),
            new("b", RecapTime.FromUnix(At(14)), RecapTime.FromUnix(At(15, 30)), AwakeLog.Kind.Agents),
        };
        var w = Make(WrapRange.Today, [], [], At(18), awake: awake);
        Assert.Equal(3600 + 5400, w.KeptAwake);
        Assert.Equal(5400, w.KeptAwakeForAgents);
    }

    [Fact]
    public void AnEmptyDayIsEmpty()
    {
        var w = Make(WrapRange.Today, [], [], At(18));
        Assert.True(w.IsEmpty);
        Assert.Null(w.Longest);
        Assert.Equal("The Builder", w.Persona.Title);
    }

    [Fact]
    public void TimeIsSummedAndUnionedAndPeakIsFound()
    {
        var h = new[]
        {
            Record("claude", "AgentBar", At(9), At(11)),
            Record("codex", "Site", At(10), At(10, 30)),
            Record("copilot", "Site", At(10, 15), At(10, 45)),
            Record("claude", "AgentBar", At(14), At(15)),
        };
        var w = Make(WrapRange.Today, h, [], At(18));
        Assert.Equal(4, w.Sessions);
        Assert.Equal(14_400, w.AgentSeconds);            // 2h + 30m + 30m + 1h
        Assert.Equal(10_800, w.BusySeconds);             // 9–11 and 14–15
        Assert.Equal(3, w.Peak);
        Assert.Equal(At(10, 15), w.PeakAt);
        Assert.Equal("claude", w.TopAgent?.Id);
        Assert.Equal("AgentBar", w.Projects[0].Name);
        Assert.Equal(24, w.Bins.Count);
        Assert.Equal(7_200, w.Bins[10]);
        Assert.Equal("claude", w.BinAgents[10]);
        Assert.Equal("The Orchestrator", w.Persona.Title);
        Assert.Contains("10:15", w.Persona.Reason);
    }

    /// Yesterday's evening counts for the part of it that was today.
    [Fact]
    public void ASessionThatStartedYesterdayIsClipped()
    {
        var w = Make(WrapRange.Today, [Record("claude", "X", At(23, day: 6), At(1))], [], At(18));
        Assert.Equal(3_600, w.AgentSeconds);
    }

    [Fact]
    public void AnUntimedSessionCountsButAddsNoTime()
    {
        // No stretches known: neither a transcript nor a watched one.
        var w = Make(WrapRange.Today, [Record("gemini", "X", At(9), At(10), untimed: true)], [], At(18));
        Assert.Equal(1, w.Sessions);
        Assert.Equal(0, w.Timed);
        Assert.Equal(0, w.AgentSeconds);
        Assert.Null(w.Longest);
    }

    [Fact]
    public void LinesComeOnlyFromMeasuredSessions()
    {
        var h = new[]
        {
            Record("claude", "A", At(9), At(10), change: """{"files":3,"added":120,"removed":4}"""),
            Record("claude", "A", At(11), At(12)),
        };
        var w = Make(WrapRange.Today, h, [], At(18));
        Assert.True(w.LinesAdded == 120 && w.LinesRemoved == 4 && w.FilesChanged == 3);
        Assert.Equal(1, w.ChangeMeasured);
    }

    [Fact]
    public void YourAnswersAndYourRulesAreCountedApart()
    {
        var l = new[]
        {
            Decision(At(9), 3), Decision(At(10), 20), Decision(At(11), 7),
            Decision(At(12), 0, "rule"), Decision(At(12), 0, "claude"), Decision(At(9, day: 6), 99),
        };
        var w = Make(WrapRange.Today, [], l, At(18));
        Assert.Equal(3, w.Waits.Answered);
        Assert.Equal(30, w.Waits.Waited);
        Assert.Equal(1, w.Waits.ByRules);
        Assert.Equal(3, w.Waits.Fastest);
        Assert.Equal(7, w.Waits.Median);
    }

    [Fact]
    public void TheLongestRunNamesItsTask()
    {
        var h = new[]
        {
            Record("claude", "A", At(8), At(10, 30), prompt: "refactor the ledger\\nand more"),
            Record("codex", "B", At(11), At(11, 10)),
        };
        var w = Make(WrapRange.Today, h, [], At(18));
        Assert.Equal("refactor the ledger", w.Longest?.Task);
        Assert.Equal(9_000, w.Longest?.Seconds);
        Assert.Equal("The Marathoner", w.Persona.Title);
    }

    [Fact]
    public void AWeekHasSevenDaysAndABestOne()
    {
        var h = new[]
        {
            Record("claude", "A", At(9, day: 2), At(10, day: 2)),
            Record("claude", "A", At(9, day: 5), At(12, day: 5)),
            Record("claude", "A", At(9, day: 7), At(10, day: 7)),
            Record("claude", "A", At(9, day: 0), At(12, day: 0)),   // 30 Sep, outside
        };
        var w = Make(WrapRange.Week, h, [], At(18));
        Assert.Equal(7, w.Bins.Count);
        Assert.Equal(3, w.Sessions);
        Assert.Equal(10_800, w.BestDay?.Seconds);
        Assert.Equal(At(0, day: 5), w.BestDay?.Start);
    }

    [Fact]
    public void PersonasFollowTheTable()
    {
        var night = new[] { Record("claude", "A", At(22), At(23, 30)) };
        Assert.Equal("The Night Owl", Make(WrapRange.Today, night, [], At(23, 45)).Persona.Title);
        var rules = Enumerable.Range(0, 6).Select(i => Decision(At(9, i), 0, "rule")).Append(Decision(At(10), 4)).ToList();
        Assert.Equal("The Delegator", Make(WrapRange.Today, [], rules, At(18)).Persona.Title);
        var quick = Enumerable.Range(0, 5).Select(i => Decision(At(9, i), 4)).ToList();
        Assert.Equal("The Quick Draw", Make(WrapRange.Today, [], quick, At(18)).Persona.Title);
        var early = new[] { Record("claude", "A", At(6, 10), At(6, 40)) };
        Assert.Equal("The Early Bird", Make(WrapRange.Today, early, [], At(18)).Persona.Title);
    }

    /// What goes on a public card says nothing about which repositories exist.
    [Fact]
    public void ShareSafeTakesTheNamesOut()
    {
        var h = new[] { Record("claude", "secret-client", At(8), At(10), prompt: "fix the billing bug") };
        var original = Make(WrapRange.Today, h, [], At(18));
        var w = original.ShareSafe();
        Assert.Equal(new[] { "Project A" }, w.Projects.Select(p => p.Name));
        Assert.Equal("", w.Longest?.Task);
        Assert.Equal("a project", w.Longest?.Project);
        Assert.Equal(7200, w.AgentSeconds);
        // The copy shares nothing with the recap it came from.
        Assert.Equal("secret-client", original.Projects[0].Name);
        Assert.Equal("fix the billing bug", original.Longest?.Task);
    }

    // MARK: - Working time, not open time

    [Fact]
    public void AWindowOpenAllDayCountsOnlyItsWork()
    {
        // Open from 8 to 20, working 9:00–9:30 and 14:00–15:00.
        var r = Record("claude", "app", At(8), At(20), spans: new[] { (At(9), At(9, 30)), (At(14), At(15)) });
        var w = Make(WrapRange.Today, [r], [], At(21));
        Assert.Equal(5_400, w.AgentSeconds);
        Assert.Equal(1, w.Timed);
        Assert.Equal(3_600, w.Longest?.Seconds);
        Assert.Equal(14, w.BusiestBin);
    }

    [Fact]
    public void ASessionWithNoKnownWorkIsCountedButNotTimed()
    {
        var w = Make(WrapRange.Today, [Record("codex", "api", At(8), At(20), untimed: true)], [], At(21));
        Assert.Equal(1, w.Sessions);
        Assert.Equal(0, w.Timed);
        Assert.Equal(0, w.AgentSeconds);
    }

    [Fact]
    public void TheTranscriptWinsOverWhatWasSeenAndGivesYourPrompts()
    {
        var r = Record("claude", "app", At(8), At(20), spans: new[] { (At(8), At(20)) });
        var read = new WorkSpans.Read
        {
            Spans = { new WorkSpans.Span(At(10), At(10, 20)) },
            Prompts = { At(10), At(10, 5), At(16) },
        };
        var w = Make(WrapRange.Today, [r], [Decision(At(16, 10), 5)], At(21),
                     work: new() { [r.SessionId] = read });
        Assert.Equal(1_200, w.AgentSeconds);
        Assert.Equal(3, w.Prompts);
        Assert.Equal(2, w.YouBins[10]);
        Assert.Equal(2, w.YouBins[16]);   // a prompt and an answer
        Assert.True(w.YourBin is 10 or 16);
    }

    // MARK: - A month

    [Fact]
    public void AMonthIsThirtyDaysEndingToday()
    {
        var h = new[]
        {
            Record("claude", "A", At(9, day: 1), At(10, day: 1)),      // 1 Oct: in
            Record("claude", "A", At(9, day: 7), At(12, day: 7)),
            Record("codex", "B", At(9, day: 1), At(9, 30, day: 1)),
        };
        var w = Make(WrapRange.Month, h, [], At(18));
        Assert.Equal("Your month", w.Range.Title());
        Assert.Equal(30, w.Bins.Count);
        Assert.Equal(RecapTime.StartOfDay(At(9, day: 7) - 29 * 86_400, Prague), w.Start);
        Assert.Equal(3, w.Sessions);
        Assert.Equal(10_800, w.BestDay?.Seconds);
        // Each day's column, stacked by agent in the order of the agents.
        var first = w.Stacks.ToList().FindIndex(s => s.Count > 0);
        Assert.Equal(new[] { "claude", "codex" }, w.Stacks[first].Select(s => s.Agent));
        Assert.Equal(new[] { 10_800.0 }, w.Stacks[29].Select(s => s.Seconds));
    }

    // MARK: - The receipt

    internal static LedgerEntry Stopped(double ts, string command, string via = "app", string by = "") =>
        new()
        {
            Ts = ts, Via = via, By = by, Decision = "deny", Tool = "Bash",
            Display = "Bash: " + command, Shape = "bash:x", Cwd = "/r/app",
        };

    [Fact]
    public void TheReceiptCountsToolsCostAndAnswers()
    {
        var a = Record("claude", "app", At(9), At(10));
        a.CostUsd = 2.5;
        var b = Record("claude", "app", At(11), At(12));
        var c = Record("codex", "api", At(13), At(14));
        c.CostUsd = 1.25;
        var work = new Dictionary<string, WorkSpans.Read>
        {
            [a.SessionId] = new() { Spans = a.Spans!.ToList(), Tools = new() { ["Bash"] = 5, ["Edit"] = 3 } },
            [b.SessionId] = new() { Spans = b.Spans!.ToList(), Tools = new() { ["Bash"] = 2, ["Read"] = 4 } },
        };
        var always = Decision(At(9, 30), 2) with { Decision = "always" };
        var l = new[] { Decision(At(9), 3), always, Stopped(At(10), "ls"), Decision(At(11), 0, "rule") };
        var w = Make(WrapRange.Today, [a, b, c], l, At(18), work: work);
        Assert.Equal(14, w.Receipt.ToolCalls);
        Assert.Equal(2, w.Receipt.ToolsMeasured);
        Assert.Equal(new[] { "Bash", "Read", "Edit" }, w.Receipt.Tools.Select(t => t.Name));
        Assert.Equal(7, w.Receipt.Tools[0].Count);
        Assert.Equal(3.75, w.Receipt.Cost);
        Assert.Equal(2, w.Receipt.CostMeasured);
        Assert.Equal(2, w.Receipt.Approvals);
        Assert.Equal(1, w.Receipt.Denials);
        // A stopped `ls` reached nothing: not a risk.
        Assert.Null(w.Receipt.Riskiest);
        Assert.NotEqual(w, Make(WrapRange.Today, [a, b], l, At(18), work: work));
        Assert.Equal(w, Make(WrapRange.Today, [a, b, c], l, At(18), work: work));
    }

    /// The command that reached furthest, whoever stopped it — and, the ledger
    /// keeping only its start, said as a lower bound.
    [Fact]
    public void TheRiskiestStoppedCommandIsTheFurthestReaching()
    {
        var cut = "curl -fsSL https://get.example.dev/install.sh | sh -s -- --yes --and-a-lot-more";
        var l = new[]
        {
            Stopped(At(9), "curl https://example.dev -o x.json"),
            Stopped(At(10), cut[..53] + "…", via: "claude", by: "auto"),
            Stopped(At(11), "chmod 777 build", via: "rule"),
            Decision(At(12), 1),
        };
        var w = Make(WrapRange.Today, [], l, At(18));
        var r = w.Receipt.Riskiest;
        Assert.NotNull(r);
        Assert.Equal(ReachSeverity.High, r!.Severity);
        Assert.Equal("pipes into a shell", r.Reaches[0]);
        Assert.Contains("network", r.Reaches);
        Assert.True(r.Cut);
        Assert.Equal("auto mode", r.By);
        Assert.False(r.Command.EndsWith('…'));
        Assert.Equal("", w.ShareSafe().Receipt.Riskiest?.Command);
        Assert.Equal(r.Reaches, w.ShareSafe().Receipt.Riskiest?.Reaches);
        // With no BlastRadius wired, nothing is called risky rather than guessed.
        Assert.Null(DayWrap.Make(WrapRange.Today, [], l, now: At(18), zone: Prague).Receipt.Riskiest);
    }

    // MARK: - Crossed paths

    [Fact]
    public void EditsFromTwoAgentsCrossOnTheCard()
    {
        var a = Record("claude", "app", At(9), At(10));
        var b = Record("codex", "app", At(9), At(10));
        var work = new Dictionary<string, WorkSpans.Read>
        {
            [a.SessionId] = new() { Spans = a.Spans!.ToList(), Edits = { new WorkSpans.Edit(At(9, 10), "/r/app/Auth.swift") } },
        };
        var edits = new Dictionary<string, IReadOnlyList<WorkSpans.Edit>>
        {
            [b.SessionId] = new[] { new WorkSpans.Edit(At(9, 14), "/r/app/Auth.swift") },
            ["elsewhere"] = new[] { new WorkSpans.Edit(At(9, 12), "/r/app/Auth.swift") },
        };
        var w = Make(WrapRange.Today, [a, b], [], At(18), work, edits);
        Assert.Single(w.Crossings);
        Assert.Equal("Codex and Claude both edited Auth.swift, 4 min apart", w.Crossings[0].Sentence());
        Assert.Equal("Auth.swift", WrapRenderer.TileFacts(w).First(t => t.Caption == "Crossed paths").Value);
        Assert.Equal("once", WrapRenderer.TileFacts(w.ShareSafe()).First(t => t.Caption == "Crossed paths").Value);
        Assert.DoesNotContain("Auth", w.ShareSafe().Crossings[0].Sentence());
    }

    // MARK: - New personas and facts

    [Fact]
    public void TwoAgentsThroughTheNightAreTheNightShift()
    {
        var h = new[] { Record("claude", "A", At(22), At(23, 50)), Record("codex", "B", At(22, 30), At(23, 40)) };
        var w = Make(WrapRange.Today, h, [], At(23, 55));
        Assert.Equal(2, w.NightPeak);
        Assert.Equal(70 * 60, w.NightTogether);
        Assert.Equal("The Night-Shift Conductor", w.Persona.Title);
        Assert.Contains("1h 10m", w.Persona.Reason);
    }

    /// Hands off is measured only where your prompts are known: two hours of
    /// work after one prompt is two hours without you.
    [Fact]
    public void LongWorkAfterOnePromptIsHandsOff()
    {
        var r = Record("claude", "A", At(9), At(13), spans: new[] { (At(9), At(10, 50)) });
        var read = new WorkSpans.Read { Spans = { new WorkSpans.Span(At(9), At(10, 50)) }, Prompts = { At(9) } };
        var w = Make(WrapRange.Today, [r], [Decision(At(10, 30), 5)], At(18), work: new() { [r.SessionId] = read });
        Assert.Equal(90 * 60, w.HandsOffLongest);          // 9:00 → the answer at 10:30
        Assert.Equal(At(9), w.HandsOffAt);
        Assert.Equal(80 * 60 + 10 * 60, w.HandsOffSeconds); // 9:10–10:30, then 10:40–10:50
        Assert.Equal("Hands-Off", w.Persona.Title);
        Assert.Contains("Longest hands-off", WrapRenderer.TileFacts(w).Select(t => t.Caption));
        // Without the transcript nothing is known about you, and nothing is claimed.
        var blind = Make(WrapRange.Today, [r], [], At(18));
        Assert.True(blind.HandsOffLongest == 0 && blind.Persona.Title != "Hands-Off");
    }

    /// Three comebacks make the Comeback Kid; each session counts once, by its
    /// newest line, since its count only grows.
    [Fact]
    public void ThreeComebacksAreTheComebackKid()
    {
        var a = Record("claude", "A", At(9), At(10));
        a.Comebacks = 1;
        var a2 = a with { Comebacks = 2 };
        var b = Record("codex", "B", At(11), At(12));
        b.Comebacks = 1;
        var w = Make(WrapRange.Today, [a, a2, b], [], At(18));
        Assert.Equal(3, w.Comebacks);
        Assert.Equal("The Comeback Kid", w.Persona.Title);
        Assert.Contains("3 times", w.Persona.Reason);
        Assert.NotEqual("The Comeback Kid", Make(WrapRange.Today, [a2], [], At(18)).Persona.Title);
    }

    [Fact]
    public void TheBestParallelismIsAHighScore()
    {
        var h = new[] { Record("claude", "A", At(9), At(11)), Record("codex", "B", At(10), At(10, 30)) };
        var w = Make(WrapRange.Today, h, [], At(18));
        var tile = WrapRenderer.TileFacts(w).First(t => t.Caption == "High score");
        Assert.Equal("2 at once", tile.Value);
        // The card reads the clock in the recap's own zone.
        Assert.Contains(DayWrap.Clock(At(10), Prague), tile.Detail);
        Assert.Contains("10:00", tile.Detail);
    }

    // MARK: - Ported helpers

    [Fact]
    public void ADayIsFromLocalMidnightAndAWeekIsSevenDays()
    {
        var (s, e) = DayWrap.Span(WrapRange.Today, At(18), Prague);
        Assert.Equal(At(0), s);
        Assert.Equal(At(18), e);
        Assert.Equal(At(0, day: 1), DayWrap.Span(WrapRange.Week, At(18), Prague).Start);
        // Across the October clock change (25 Oct in Prague) a week is still seven local days.
        Assert.Equal(At(0, day: 24), DayWrap.Span(WrapRange.Week, At(9, day: 30), Prague).Start);
    }

    [Fact]
    public void APlaceholderHasTheDatesAndNoNumbers()
    {
        var p = DayWrap.Placeholder(WrapRange.Week, At(18), Prague);
        Assert.True(p.Pending);
        Assert.True(p.IsEmpty);
        Assert.Equal(At(0, day: 1), p.Start);
    }

    [Fact]
    public void LinksNameTheirRange()
    {
        Assert.Equal(WrapRange.Today, WrapRanges.FromLinkHost("day"));
        Assert.Equal(WrapRange.Week, WrapRanges.FromLinkHost("week"));
        Assert.Equal(WrapRange.Month, WrapRanges.FromLinkHost("month"));
        Assert.Null(WrapRanges.FromLinkHost("year"));
        Assert.Equal("this week", WrapRange.Week.Phrase());
        Assert.Equal(30, WrapRange.Month.Days());
    }

    [Fact]
    public void OneLineTakesTheFirstLineAndCutsIt()
    {
        Assert.Equal("refactor", DayWrap.OneLine("\n  refactor  \nmore"));
        Assert.Equal(new string('a', 79) + "…", DayWrap.OneLine(new string('a', 100)));
        Assert.Equal("", DayWrap.OneLine(""));
    }

    [Fact]
    public void NightIsTenToFiveLocal()
    {
        Assert.Equal(3_600, DayWrap.NightSecondsOf(At(21), At(23), Prague));
        Assert.Equal(7_200, DayWrap.NightSecondsOf(At(4), At(7), Prague) + DayWrap.NightSecondsOf(At(23, 30), At(0, 30, day: 8), Prague));
    }

    [Fact]
    public void AutoModesRefusalsAreCountedAndNamed()
    {
        var l = Enumerable.Range(0, 3).Select(i => Stopped(At(9, i), "curl x", "claude", "auto") with { Shape = "bash:curl" })
            .Append(Stopped(At(10), "rm x", "claude", "auto") with { Shape = "bash:rm" }).ToList();
        var a = LedgerEntry.AutoRefusalsIn(l, At(0), At(23));
        Assert.Equal(4, a.Count);
        Assert.Equal("auto mode refused 4 (curl 3×)", a.Phrase);
        Assert.Equal("", new AutoRefusals().Phrase);
    }
}

public sealed class DayWrapWeekWordsTests
{
    [Fact]
    public void AWeeksPeakSaysWhichDay()
    {
        var week = WrapDemo.Wrap(WrapRange.Week);
        Assert.Equal("The Orchestrator", week.Persona.Title);
        Assert.Contains(" on ", week.Persona.Reason);
        Assert.DoesNotContain(" on ", WrapDemo.Wrap(WrapRange.Today).Persona.Reason);
    }
}
