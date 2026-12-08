using AgentBar.Core.Sessions;
using AgentBar.Core.Usage;
using Xunit;
using Forecast = AgentBar.Core.Usage.ContextTrend.Forecast;

namespace AgentBar.Core.Tests.Usage;

/// "Compacts soon": a forecast only from turns AgentBar watched, never from
/// fewer than two increases, reset by any drop, silent under 70%.
public class ContextTrendTests
{
    /// Plays turns through `Step`: first seen resting at the first value, then
    /// each further value is where one more turn ended.
    private static ContextTrend.Track Track(params int[] turnEnds)
    {
        var t = ContextTrend.Step(null, turnEnds[0], resting: true);
        foreach (var p in turnEnds.Skip(1))
        {
            t = ContextTrend.Step(t, p, resting: false);  // working
            t = ContextTrend.Step(t, p, resting: true);   // turn ends
        }
        return t;
    }

    [Fact]
    public void NoForecastFromFewerThanTwoIncreases()
    {
        Assert.Null(ContextTrend.ForecastOf(new[] { 80 }, 80));
        Assert.Null(ContextTrend.ForecastOf(new[] { 72, 82 }, 82));
        // Two turns, but only one of them grew.
        Assert.Null(ContextTrend.ForecastOf(new[] { 72, 82, 82 }, 82));
        Assert.Equal(new Forecast(2), ContextTrend.ForecastOf(new[] { 74, 78, 82 }, 82));
    }

    [Fact]
    public void SilentUnderSeventy()
    {
        // A fast climb, but the figure is still one the row does not show.
        Assert.Null(ContextTrend.ForecastOf(new[] { 40, 52, 64, 69 }, 69));
        Assert.Equal(new Forecast(2), ContextTrend.ForecastOf(new[] { 46, 58, 70 }, 70));
    }

    [Fact]
    public void TheHorizonIsThreeTurns()
    {
        // 4 points a turn from 78 to 90: exactly 3 turns — said.
        Assert.Equal(new Forecast(3), ContextTrend.ForecastOf(new[] { 70, 74, 78 }, 78));
        // From 77, 13 points at 4 a turn is 4 turns — not yet.
        Assert.Null(ContextTrend.ForecastOf(new[] { 69, 73, 77 }, 77));
        // At or past the assumed point: soon, whatever the pace.
        Assert.Equal(new Forecast(0), ContextTrend.ForecastOf(new[] { 86, 88, 91 }, 91));
        Assert.Equal("compacts soon", new Forecast(0).Text);
        Assert.Equal("compacts in about 1 turn", new Forecast(1).Text);
        Assert.Equal("compacts in about 2 turns", new Forecast(2).Text);
    }

    [Fact]
    public void TurnsAreCountedWhereTheyEnd()
    {
        // A late measurement while resting belongs to the turn that just ended.
        var t = ContextTrend.Step(null, 74, resting: true);
        t = ContextTrend.Step(t, 76, resting: false);
        t = ContextTrend.Step(t, 78, resting: false);
        t = ContextTrend.Step(t, 78, resting: true);
        t = ContextTrend.Step(t, 79, resting: true);
        Assert.Equal(new[] { 74, 79 }, t.Ends);
        // Ticks inside one turn add no turn.
        Assert.Equal(new[] { 74, 78, 82 }, Track(74, 78, 82).Ends);
    }

    [Fact]
    public void ADropResetsTheHistory()
    {
        var t = Track(74, 78, 82);
        Assert.NotNull(ContextTrend.ForecastOf(t.Ends, 82));
        // Compaction: the context shrank, and what came before no longer counts.
        t = ContextTrend.Step(t, 30, resting: false);
        Assert.Equal(new[] { 30 }, t.Ends);
        t = ContextTrend.Step(t, 84, resting: true);
        // One increase since the drop is not enough, however steep.
        Assert.Null(ContextTrend.ForecastOf(t.Ends, 84));
    }

    [Fact]
    public void OnlyTheLastEightTurnsAreKept()
    {
        var t = Track(1, 2, 3, 4, 5, 6, 7, 8, 9, 10);
        Assert.Equal(new[] { 3, 4, 5, 6, 7, 8, 9, 10 }, t.Ends);
    }

    [Fact]
    public void TheRowSaysItInAmber()
    {
        var soon = new Forecast(2);
        Assert.Equal(ContextGauge.Level.Notice, ContextGauge.LevelOf(76));
        Assert.Equal(ContextGauge.Level.High, ContextGauge.LevelOf(76, soon));
        Assert.Equal(ContextGauge.Level.Critical, ContextGauge.LevelOf(96, soon));
        Assert.Equal(ContextGauge.Level.Hidden, ContextGauge.LevelOf(60, soon));
        Assert.Equal("ctx 84% · compacts in about 2 turns", ContextGauge.Detail(84, soon));
        Assert.Equal("ctx 84%", ContextGauge.Detail(84, null));
        Assert.Equal("context 84% full, compacts in about 2 turns", ContextGauge.Spoken(84, soon));
    }

    [Fact]
    public void ObserveForgetsGoneSessionsAndAHeldCallIsNoRest()
    {
        var trend = new ContextTrend();
        var row = T.Row(new { agent = "claude", state = "done" }, "s") with { ContextPercent = 80 };
        trend.Observe(new[] { row });
        Assert.Single(trend.Tracks);
        Assert.False(ContextTrend.Resting(row with { HeldByMod = true }));
        Assert.True(ContextTrend.Resting(row with { State = SessionState.Error }));
        trend.Observe(Array.Empty<Session>());
        Assert.Empty(trend.Tracks);
        Assert.Null(trend.ForecastFor(row));
    }
}
