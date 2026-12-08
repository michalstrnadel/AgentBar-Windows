using AgentBar.Core.Recap;
using Xunit;

namespace AgentBar.Core.Tests.Recap;

/// The day lines a year is made of (ported from `WrappedTests`' DayLog half): the
/// sums per agent, the line that carries no words, and the file that is back-filled
/// and keeps its past.
public sealed class DayLogTests
{
    private static readonly TimeZoneInfo Prague = DayWrapTests.Prague;

    private static double At(int h, int m = 0, int day = 7, int month = 10) =>
        RecapTime.At(new DateTime(2026, month, 1).AddDays(day - 1).AddHours(h).AddMinutes(m), Prague);

    private static HistoryStore.Record Record(string agent, string project, string? id, (double, double)[] spans,
                                              string state = "done", bool decayed = false, double? cost = null)
    {
        var list = string.Join(",", spans.Select(s => $"[{(long)s.Item1},{(long)s.Item2}]"));
        var from = spans.Length > 0 ? spans[0].Item1 : 0;
        var to = spans.Length > 0 ? spans[^1].Item2 : 0;
        var line = $"{{\"agent\":\"{agent}\",\"sessionId\":\"{id ?? Guid.NewGuid().ToString()}\",\"project\":\"{project}\","
            + $"\"cwd\":\"/secret/path/{project}\",\"prompt\":\"do the secret thing\",\"startedAt\":{(long)from},"
            + $"\"endedAt\":{(long)to},\"state\":\"{state}\",\"decayed\":{(decayed ? "true" : "false")},\"spans\":[{list}]}}";
        var r = HistoryStore.Record.FromJsonLine(line)!;
        r.CostUsd = cost;
        return r;
    }

    private static LedgerEntry Decision(double ts, double waited, string session, string decision = "allow",
                                        string via = "app") =>
        new()
        {
            Ts = ts, Waited = waited, Via = via, Decision = decision, SessionId = session,
            Shape = "bash:rm", Display = "Bash: rm -rf /secret",
        };

    // MARK: - A day

    [Fact]
    public void ADayAddsUpPerAgent()
    {
        var c = Record("claude", "AgentBar", "c1", new[] { (At(9), At(9, 10)), (At(9, 20), At(9, 22)), (At(10), At(10) + 3) },
                       cost: 2.5);
        var x = Record("codex", "api", "x1", new[] { (At(14), At(15)) }, state: "error");
        var d = Record("codex", "api", "x2", new[] { (At(16), At(16, 30)) }, state: "error", decayed: true);
        // A request asked at 9:22:30 — just after the second stretch — that waited 30 s.
        var ledger = new[]
        {
            Decision(At(9, 23), 30, "c1"), Decision(At(11), 4, "c1", decision: "deny"), Decision(At(12), 0, "c1", via: "rule"),
        };
        var day = DayLog.Compute(At(0), At(23, 59), [c, x, d], ledger, zone: Prague);
        Assert.Equal("2026-10-07", day.Key);
        Assert.Equal(3, day.Sessions);
        var claude = day.Agents["claude"];
        // A 3-second stretch is a flicker, not a turn.
        Assert.Equal(new[] { 600, 120 }, claude.Turns);
        Assert.Equal(1, claude.WaitedTurns);
        Assert.True(claude.Cost == 2.5 && claude.CostSessions == 1 && claude.CostSeconds == 723);
        Assert.Equal(1, day.Agents["codex"].Errors);   // a decayed ending is not the agent's own error
        Assert.Equal(new[] { 3_600, 1_800 }, day.Agents["codex"].Turns);
        Assert.True(day.Answered == 2 && day.Allowed == 1 && day.Denied == 1 && day.ByRules == 1);
        Assert.Equal(new[] { 30, 4 }, day.Waits);
        Assert.Equal(new Dictionary<string, double> { ["AgentBar"] = 723, ["api"] = 5_400 }, day.Projects);
    }

    [Fact]
    public void ADayLineCarriesNoWordsAndRoundTrips()
    {
        var c = Record("claude", "AgentBar", "c1", new[] { (At(9), At(10)) }, cost: 1.25);
        var day = DayLog.Compute(At(0), At(23, 59), [c], [Decision(At(9, 30), 12, "c1")], zone: Prague);
        var line = day.JsonLine();
        foreach (var secret in new[] { "secret", "/secret", "c1", "rm", "do the" })
            Assert.DoesNotContain(secret, line);
        Assert.Equal(day, DayLog.Day.FromJsonLine(line));
        Assert.Null(DayLog.Day.FromJsonLine("{\"day\":\"x\"}"));
    }

    // MARK: - The file

    [Fact]
    public void OnlyWholeDaysAreDueAndOldOnesStay()
    {
        var now = At(15, day: 31);
        // Thirty days back from 31 Oct 15:00 is 1 Oct 15:00: 1 Oct is only partly
        // covered, so the first due day is 2 Oct.
        var due = DayLog.Due(new HashSet<string>(), now, Prague);
        Assert.Equal(At(0, day: 2), due[0]);
        Assert.Equal(At(0, day: 31), due[^1]);
        Assert.Equal(30, due.Count);
        // A day already written stays written, except yesterday and today.
        var have = new HashSet<string> { "2026-10-10", "2026-10-30", "2026-10-31" };
        var again = DayLog.Due(have, now, Prague).Select(t => DayLog.Key(t, Prague)).ToList();
        Assert.DoesNotContain("2026-10-10", again);
        Assert.Contains("2026-10-30", again);
        Assert.Contains("2026-10-31", again);
    }

    [Fact]
    public void RefreshWritesBackfillsAndKeepsThePast()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "days.jsonl");
        // A day from long ago that the journals no longer hold.
        var old = new DayLog.Day("2026-03-03", At(0, day: 3, month: 3)) { Sessions = 2, AgentSeconds = 7_200 };
        DayLog.Write([old], path);

        var now = At(18, day: 31);
        var history = new[]
        {
            Record("claude", "AgentBar", null, new[] { (At(9, day: 20), At(11, day: 20)) }),
            Record("gemini", "web", null, new[] { (At(9, day: 31), At(9, 30, day: 31)) }),
        };
        var days = DayLog.Refresh(path, now, Prague, history, () => [], _ => null);
        Assert.Equal(new[] { "2026-03-03", "2026-10-20", "2026-10-31" }, days.Select(d => d.Key)); // empty days are not written
        Assert.Equal(days, DayLog.Read(path));
        // Nothing new: the file is read, and the same days come back.
        var again = DayLog.Refresh(path, now, Prague, history, () => [], _ => null);
        Assert.Equal(days, again);
    }

    [Fact]
    public void AMissingOrTornFileReadsAsWhatParses()
    {
        using var dir = new TempDir();
        Assert.Empty(DayLog.Read(Path.Combine(dir.Path, "none.jsonl")));
        var p = dir.File("days.jsonl", "{\"day\":\"2026-10-01\",\"start\":1}\nnot json\n{\"day\":\"2026-10-01\",\"start\":2,\"sessions\":-4}\n");
        var days = DayLog.Read(p);
        Assert.Single(days);
        Assert.Equal(2, days[0].Start);       // the last line for a date wins
        Assert.Equal(0, days[0].Sessions);    // a negative count reads as none
    }

    [Fact]
    public void TheMadeUpYearIsTheSameEveryTime()
    {
        var a = WrapDemo.YearDays(zone: Prague);
        var b = WrapDemo.YearDays(zone: Prague);
        Assert.True(a.Count > 200);
        Assert.Equal(a, b);
        Assert.Equal(4, a[60].Peak);
        Assert.All(a, d => Assert.True(d.Agents.ContainsKey("claude")));
    }
}
