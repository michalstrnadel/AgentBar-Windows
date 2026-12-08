using AgentBar.Core.Sessions;
using AgentBar.Core.Usage;
using Xunit;
using Level = AgentBar.Core.Usage.ContextGauge.Level;

namespace AgentBar.Core.Tests.Usage;

/// A session's context on its row: silent until it matters, then louder as it
/// fills — the same thresholds on the island and in the menu.
public class ContextGaugeTests
{
    [Fact]
    public void Thresholds()
    {
        Assert.Equal(Level.Hidden, ContextGauge.LevelOf(null));
        Assert.Equal(Level.Hidden, ContextGauge.LevelOf(0));
        Assert.Equal(Level.Hidden, ContextGauge.LevelOf(69));
        Assert.Equal(Level.Notice, ContextGauge.LevelOf(70));
        Assert.Equal(Level.Notice, ContextGauge.LevelOf(84));
        Assert.Equal(Level.High, ContextGauge.LevelOf(85));
        Assert.Equal(Level.High, ContextGauge.LevelOf(94));
        Assert.Equal(Level.Critical, ContextGauge.LevelOf(95));
        Assert.Equal(Level.Critical, ContextGauge.LevelOf(100));
    }

    [Fact]
    public void TheWords()
    {
        Assert.Null(ContextGauge.Text(null));
        Assert.Null(ContextGauge.Text(50));
        Assert.Equal("ctx 82%", ContextGauge.Text(82));
        Assert.Equal("context 82% full", ContextGauge.Spoken(82));
        Assert.Null(ContextGauge.Spoken(40));
        Assert.Null(ContextGauge.Detail(40, new ContextTrend.Forecast(1)));
    }

    [Fact]
    public void TheColours()
    {
        Assert.Equal(ContextGauge.IslandQuiet, ContextGauge.IslandTint(Level.Notice));
        Assert.Equal(CollisionMarker.Amber, ContextGauge.IslandTint(Level.High));
        Assert.Equal(0xFFFF736Bu, ContextGauge.IslandTint(Level.Critical));
        Assert.Null(ContextGauge.MenuColor(Level.Notice));
        Assert.Equal(ContextGauge.MenuOrange, ContextGauge.MenuColor(Level.High));
        Assert.Equal(ContextGauge.MenuRed, ContextGauge.MenuColor(Level.Critical));
    }

    // Not ported: `theMenuRowSaysItOnlyWhenTheModReported` and
    // `anEndedRowSaysNothingAboutIt` test `SessionRowView` (AppKit menu row layout).
}
