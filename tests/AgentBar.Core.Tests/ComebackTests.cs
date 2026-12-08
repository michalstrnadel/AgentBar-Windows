using AgentBar.Core.Sessions;

namespace AgentBar.Core.Tests;

/// The comeback, and the signals it is read from: a failure streak, a red or green test
/// run, a comeback, the files edited (`fails`, `tests`, `comeback`, `edits`).
public class ComebackTests
{
    private static Session Row(object extra)
    {
        var o = new Dictionary<string, object?> { ["agent"] = "claude", ["state"] = "tool", ["label"] = "Running command", ["ts"] = 1_000 };
        foreach (var p in extra.GetType().GetProperties()) o[p.Name] = p.GetValue(extra);
        return T.Row(o);
    }

    [Fact]
    public void AComebackFiresOnceWhenItMovesForward()
    {
        var c = new Comeback();
        var fired = new List<List<string>>
        {
            c.Observe(new[] { new Comeback.Sample("a", 990) }, 1_000),    // first sight: history
            c.Observe(new[] { new Comeback.Sample("a", 990) }, 1_001),
            c.Observe(new[] { new Comeback.Sample("a", 1_002) }, 1_003),  // moved forward: news
            c.Observe(new[] { new Comeback.Sample("a", 1_002) }, 1_004),
            // One that reaches the app long after it happened is let pass.
            c.Observe(new[] { new Comeback.Sample("a", 1_010) }, 1_010 + Comeback.Fresh),
            // A session with none never fires.
            c.Observe(new[] { new Comeback.Sample("b", 0) }, 2_000),
            c.Observe(new[] { new Comeback.Sample("b", 0) }, 2_001),
        };
        Assert.Equal(new[] { 0, 0, 1, 0, 0, 0, 0 }, fired.Select(f => f.Count));
        Assert.Equal(new[] { "a" }, fired[2]);
    }

    [Fact]
    public void AGoneSessionStartsOverAsHistory()
    {
        var c = new Comeback();
        c.Observe(new[] { new Comeback.Sample("a", 0) }, 1_000);
        c.Observe(Array.Empty<Comeback.Sample>(), 1_001);
        Assert.Empty(c.Observe(new[] { new Comeback.Sample("a", 1_002) }, 1_003));
    }

    [Fact]
    public void ARowCarriesItsSignals()
    {
        var s = Row(new
        {
            fails = new { streak = 3, at = 995 }, tests = new { last = "red", ts = 990 }, comeback = 980,
            edits = new object[] { new { path = Path.Combine(Path.GetTempPath(), "a.swift"), ts = 970 }, new { path = "relative", ts = 971 }, new { ts = 3 } },
        });
        Assert.Equal(new SessionSignals.FailStreak(3, 995), s.Signals.Fails);
        Assert.True(s.Signals.TestsRed);
        Assert.Equal(980, s.Signals.Comeback);
        Assert.Equal(new[] { Path.Combine(Path.GetTempPath(), "a.swift") }, s.Edits.Select(e => e.Path));
        Assert.Equal(SessionSignals.None, Row(new { }).Signals);
        var junk = Row(new { fails = new { streak = "3" }, tests = new { last = "blue" }, comeback = "x" });
        Assert.Equal(SessionSignals.None, junk.Signals);
    }

    [Fact]
    public void ThreeFailuresInARowMakeHimSweatForAWhile()
    {
        var s = Row(new { fails = new { streak = 3, at = 1_000 } });
        Assert.True(s.Signals.Sweating(1_010));
        Assert.False(s.Signals.Sweating(1_000 + SessionSignals.SweatFor));
        Assert.False(Row(new { fails = new { streak = 2, at = 1_000 } }).Signals.Sweating(1_010));
    }
}
