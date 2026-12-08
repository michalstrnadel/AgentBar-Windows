using AgentBar.Core.Mascot;
using AgentBar.Core.Recap;
using Xunit;

namespace AgentBar.Core.Tests.Recap;

/// The replay's picture: the same moment draws the same picture, the clip moves,
/// and the share-safe twin carries no names and no words.
public sealed class ReplayRendererTests
{
    private static RecordingCanvas Draw(Replay r, double t, SizeD size)
    {
        var c = Drawn.Canvas();
        ReplayRenderer.Draw(c, t, r, size);
        Assert.Equal(0, c.Depth);
        return c;
    }

    [Fact]
    public void TheSameMomentDrawsTheSamePicture()
    {
        var r = ReplayDemo.Replay(named: true, TimeZoneInfo.Utc);
        foreach (var size in new[] { new SizeD(270, 480), new SizeD(300, 300), new SizeD(1920, 1080) })
        foreach (var t in new[] { 0.0, 2.3, r.Duration * 0.5, r.Duration })
            Assert.Equal(Drawn.Dump(Draw(r, t, size)), Drawn.Dump(Draw(r, t, size)));
    }

    [Fact]
    public void TheClipMoves()
    {
        var r = ReplayDemo.Replay(named: false);
        var size = new SizeD(270, 480);
        Assert.NotEqual(Drawn.Dump(Draw(r, 1, size)), Drawn.Dump(Draw(r, r.Duration * 0.6, size)));
    }

    [Fact]
    public void TheShareSafeTwinNamesNothing()
    {
        var r = ReplayDemo.Replay(named: true);
        Assert.Equal("agentbar", r.Project);
        Assert.NotEmpty(r.Level.Bubbles);
        var safe = r.ShareSafe();
        Assert.Equal("", safe.Project);
        Assert.Empty(safe.Level.Bubbles);
        Assert.False(safe.Named);
        // A replay made without names never had them.
        Assert.Equal("", new Replay(ReplayDemo.Turn(), project: "secret", named: false).Project);
        // And nothing it draws, at any moment, names the project or quotes the agent.
        for (var i = 0; i <= 20; i++)
        {
            var text = Draw(safe, safe.Duration * i / 20, new SizeD(540, 960)).AllText;
            Assert.DoesNotContain("agentbar", text);
            Assert.DoesNotContain("Found it", text);
            Assert.Contains("Claude", text);
        }
    }

    [Fact]
    public void ANamedReplaySaysItsProjectAndWhatWasSaid()
    {
        var r = ReplayDemo.Replay(named: true);
        var b = r.Level.Bubbles[0];
        var text = Draw(r, (b.From + b.To) / 2, new SizeD(540, 960)).AllText;
        Assert.Contains("agentbar", text);
        Assert.Contains(b.Text, text);
    }

    [Fact]
    public void TheDemoClipFitsTheRange() =>
        Assert.InRange(ReplayDemo.Replay(named: true).Duration, ReplayLevel.MinSeconds, ReplayLevel.MaxSeconds);

    [Fact]
    public void EveryStationHasAProp()
    {
        foreach (var scene in new[] { ClawdScene.Read, ClawdScene.Hammer, ClawdScene.Type, ClawdScene.Search,
                                      ClawdScene.Web, ClawdScene.Delegate, ClawdScene.Walk })
        {
            var art = ReplayRenderer.PropArt(scene);
            Assert.True(art.Any(ch => ClawdSceneArt.Palette.ContainsKey(ch)), $"no prop for {scene}");
        }
    }

    [Fact]
    public void CaptionsTellTheStory()
    {
        var l = ReplayDemo.Replay(named: false).Level;
        Assert.Equal("Off it goes", ReplayRenderer.Caption(0, l));
        Assert.Equal("Done", ReplayRenderer.Caption(l.Duration, l));
        var pit = l.Beats.First(b => b.Kind is ReplayLevel.Kind.Pit);
        Assert.Equal("Tests failed — hop", ReplayRenderer.Caption(pit.Arrive + 0.01, l));
        var gate = l.Beats.First(b => b.Kind is ReplayLevel.Kind.Gate);
        Assert.Equal("Waiting on you", ReplayRenderer.Caption(gate.Arrive + 0.01, l));
    }

    [Fact]
    public void TheWordsAroundTheLevel()
    {
        Assert.Equal("38 s", ReplayRenderer.ClockLength(38));
        Assert.Equal("1 s", ReplayRenderer.ClockLength(0.2));
        Assert.Equal("4m 05s", ReplayRenderer.ClockLength(245));
        Assert.Equal("1h 05m", ReplayRenderer.ClockLength(3_900));
        var l = ReplayDemo.Replay(named: false).Level;
        Assert.Equal("one turn — 9 steps, 1 error, waited on you 2m", ReplayRenderer.Sentence(l));
    }

    /// 16:9 is drawn for 16:9: the words reach both sides, where a portrait clip
    /// letterboxed into it would leave two bare strips of paper.
    [Fact]
    public void TheWideFrameIsLaidOutNotLetterboxed()
    {
        var r = ReplayDemo.Replay(named: false);
        var c = Draw(r, r.Duration * 0.4, new SizeD(1920, 1080));
        var texts = c.Ops.OfType<RecordingCanvas.TextOp>().ToList();
        Assert.Contains(texts, t => t.X < 1920 / 5.0);
        Assert.Contains(texts, t => t.Align == TextAlign.Right && t.X + t.Width > 1920 * 4 / 5.0);
        // The caption moves up beside the time in the wide layout.
        var caption = ReplayRenderer.Caption(r.Duration * 0.4, r.Level);
        Assert.Contains(texts, t => t.Text == caption && t.Align == TextAlign.Right);
    }

    [Fact]
    public void TheFooterSaysWhereAgentBarLives()
    {
        var r = ReplayDemo.Replay(named: false);
        var text = Draw(r, 1, new SizeD(540, 960)).AllText;
        Assert.Contains("free for Windows", text);
        Assert.Contains(WrapStyle.HomeUrl, text);
        Assert.DoesNotContain("macOS", text);
    }
}
