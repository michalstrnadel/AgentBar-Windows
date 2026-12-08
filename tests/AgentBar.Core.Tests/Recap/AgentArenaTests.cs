using AgentBar.Core.Recap;
using Xunit;

namespace AgentBar.Core.Tests.Recap;

/// Agent Arena (ported from `WrappedTests.swift`'s arena half): the threshold, the
/// four numbers, and the card that prints them.
public sealed class AgentArenaTests
{
    private static readonly TimeZoneInfo Prague = WrappedTests.Prague;

    [Fact]
    public void OnlyAgentsWithEnoughTurnsAreRanked()
    {
        var days = new[]
        {
            WrappedTests.Day(1, 10, new[] { ("claude", 10, 6_000.0), ("codex", 9, 900.0), ("gemini", 40, 4_000.0) }),
        };
        var a = AgentArena.Make(days);
        Assert.Equal(new[] { "gemini", "claude" }, a.Ranked.Select(e => e.Id));   // ordered by turns finished
        Assert.Equal(new[] { "codex" }, a.Unranked.Select(e => e.Id));
        Assert.Equal("Codex (9 turns)", AgentArena.NotEnough(a.Unranked));
        // Gemini's requests never pass through AgentBar: nobody can know.
        Assert.Null(a.Ranked[0].WaitedShare);
        Assert.Equal(0, a.Ranked[1].WaitedShare);
    }

    [Fact]
    public void ArenaNumbers()
    {
        var d = new DayLog.Day("2026-10-01", WrappedTests.At(0, day: 1));
        d.Agents["claude"] = new DayLog.AgentDay
        {
            Sessions = 4, Errors = 1, Turns = new() { 60, 120, 30, 600, 90, 45, 300, 240, 75, 100, 20, 500 },
            WaitedTurns = 3, Cost = 6, CostSessions = 2, CostSeconds = 2 * 3_600,
        };
        d.Agents["copilot"] = new DayLog.AgentDay
        {
            Sessions = 1, Turns = Enumerable.Repeat(30, 11).ToList(), Cost = 1, CostSessions = 1,
            CostSeconds = 5 * 60,   // too little to quote an hourly rate
        };
        var a = AgentArena.Make(new[] { d });
        var claude = a.Ranked.First(e => e.Id == "claude");
        Assert.Equal(12, claude.Turns);
        Assert.Equal(95, claude.MedianTurn);   // (90 + 100) / 2
        Assert.Equal(0.25, claude.WaitedShare);
        Assert.True(claude.Errors == 1 && claude.Sessions == 4);
        Assert.Equal(3, claude.CostPerHour);
        Assert.Null(a.Ranked.First(e => e.Id == "copilot").CostPerHour);
        Assert.Equal(5, AgentArena.Median(new[] { 5 }));
        Assert.Null(AgentArena.Median(Array.Empty<int>()));
        Assert.Equal("1m 35s", AgentArena.TurnLength(95));
        Assert.Equal("42s", AgentArena.TurnLength(42));
        Assert.Equal("2m", AgentArena.TurnLength(120));
        Assert.Equal("1s", AgentArena.TurnLength(0.2));
        Assert.Equal("$3.00", AgentArena.Dollars(3));
        Assert.Equal("$120", AgentArena.Dollars(120.3));
        Assert.Equal("25 %", AgentArena.Percent(0.25));
        Assert.True(AgentArena.Make(Array.Empty<DayLog.Day>()).IsEmpty);
        Assert.Equal("Claude Code: 12 turns, median turn 1m 35s, 25 % waited on you, 1 ended in error, $3.00 per working hour",
                     AgentArena.Spoken(claude).Replace(claude.Name, "Claude Code"));
    }

    [Fact]
    public void WaitedNeverExceedsTheTurns()
    {
        var d = new DayLog.Day("2026-10-01", WrappedTests.At(0, day: 1));
        d.Agents["codex"] = new DayLog.AgentDay { Sessions = 1, Turns = Enumerable.Repeat(60, 10).ToList(), WaitedTurns = 99 };
        Assert.Equal(1, AgentArena.Make(new[] { d }).Ranked[0].WaitedShare);
    }

    [Fact]
    public void TheDemoYearHasAFullArena()
    {
        var demo = WrapDemo.Year(zone: Prague);
        Assert.NotEmpty(demo.Arena.Unranked);
        Assert.True(demo.Arena.Ranked.Count >= 3);
    }

    [Fact]
    public void TheArenaCardPrintsTheFourNumbers()
    {
        var demo = WrapDemo.Year(zone: Prague);
        var c = new RecordingCanvas { Aspects = k => k == "mark:codex" ? 1.0 : null };
        WrappedRenderer.DrawArenaCard(c, demo.Arena, "2026", "On this PC.", new SizeD(1080, 1920));
        Assert.Equal(0, c.Depth);
        Assert.Contains("AgentBar", c.Texts);
        Assert.Contains("2026", c.Texts);
        Assert.Contains("Agent Arena", c.Texts);
        Assert.Contains(c.Texts, t => t.StartsWith("On this PC. Ordered by turns finished; an agent with fewer than 10"));
        foreach (var label in new[] { "Median turn", "Waited on you", "Ended in error", "Cost / work hour" })
            Assert.Contains(label, c.Texts);
        foreach (var e in demo.Arena.Ranked.Take(5)) Assert.Contains(e.Name, c.Texts);
        Assert.Contains(c.Texts, t => t.StartsWith("Not enough data: "));
        // A square mark is drawn as an image; one the canvas does not know gets the agent's colour.
        if (demo.Arena.Ranked.Any(e => e.Id == "codex"))
            Assert.Contains(c.Ops.OfType<RecordingCanvas.ImageOp>(), o => o.Key == "mark:codex");
    }

    [Fact]
    public void AnEmptyArenaSaysNotEnoughData()
    {
        var c = new RecordingCanvas();
        WrappedRenderer.DrawArenaCard(c, new AgentArena(), "Agent Arena · Today", "On this PC, today.", new SizeD(1080, 1920));
        Assert.Contains("Not enough data yet.", c.Texts);
    }

    [Fact]
    public void LoadReadsTheJournalsOverARange()
    {
        using var dir = new TempDir();
        var a = AgentArena.Load(WrapRange.Week, Array.Empty<LedgerEntry>(), WrappedTests.At(12), Prague, dir.Path);
        Assert.True(a.IsEmpty);
    }
}
