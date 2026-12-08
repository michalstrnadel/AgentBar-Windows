using AgentBar.Core.Recap;
using AgentBar.Core.Sessions;
using Xunit;
using Phase = AgentBar.Core.Recap.SessionTimeline.Phase;

namespace AgentBar.Core.Tests.Recap;

/// The last hour of a session, as AgentBar saw it.
public class SessionTimelineTests
{
    private static Session Row(string state) => T.Row(new { sessionId = "s", agent = "claude", state, ts = 1 }, "s");

    [Fact]
    public void APhaseChangeStartsASegmentAndTicksExtendIt()
    {
        var t = new SessionTimeline();
        t.Observe(new[] { Row("tool") }, 1_000);
        t.Observe(new[] { Row("thinking") }, 1_300);          // still working
        t.Observe(new[] { Row("permission") }, 1_600);
        t.Observe(new[] { Row("tool") }, 1_720);
        Assert.Equal(new[] { Phase.Working, Phase.Waiting, Phase.Working }, t.Strip("s", 1_720).Select(x => x.Phase));
        Assert.Equal("last hour: worked 10m · waited on you 2m", SessionTimeline.Summary(t.Strip("s", 1_720)));
    }

    [Fact]
    public void OnlyTheLastHourIsKept()
    {
        var t = new SessionTimeline();
        t.Observe(new[] { Row("tool") }, 0);
        t.Observe(new[] { Row("done") }, 100);
        t.Observe(new[] { Row("done") }, 5_000);
        var strip = t.Strip("s", 5_000);
        Assert.Equal(new[] { Phase.Rest }, strip.Select(x => x.Phase));
        Assert.False(SessionTimeline.WorthShowing(strip));
    }

    [Fact]
    public void ASessionThatIsGoneIsForgotten()
    {
        var t = new SessionTimeline();
        t.Observe(new[] { Row("tool") }, 0);
        t.Observe(Array.Empty<Session>(), 10);
        Assert.Empty(t.Segments);
    }

    [Fact]
    public void ASteadySessionsStripRunsToNowWithoutAnotherObserve()
    {
        var s = T.Row(new { agent = "claude", state = "tool", label = "Running", pid = Environment.ProcessId, started = true, ts = 1000 }, "s");
        var t = new SessionTimeline();
        t.Observe(new[] { s }, 1000);
        var strip = t.Strip(s.Id, 1000 + 600);
        Assert.Equal(1600, strip[^1].End);
        Assert.True(SessionTimeline.WorthShowing(strip));
    }

    [Fact]
    public void AHeldCallIsWaiting()
    {
        var t = new SessionTimeline();
        t.Observe(new[] { Row("tool") with { HeldByMod = true } }, 0);
        Assert.Equal(Phase.Waiting, t.Strip("s", 0)[0].Phase);
    }

    [Fact]
    public void AFailureIsSaidInTheSummary()
    {
        var list = new List<SessionTimeline.Segment>
        {
            new(Phase.Working, 0, 120), new(Phase.Failed, 120, 180),
        };
        Assert.Equal("last hour: worked 2m · failed once or more", SessionTimeline.Summary(list));
    }

    [Fact]
    public void BarsLandAcrossTheStripAtLeastAPixelWide()
    {
        var now = 10_000.0;
        var segs = new List<SessionTimeline.Segment>
        {
            new(Phase.Working, now - 3600, now - 1800), new(Phase.Waiting, now - 10, now - 10),
        };
        var bars = SessionTimeline.Bars(segs, now, 360);
        Assert.Equal(0, bars[0].X, 6);
        Assert.Equal(180, bars[0].Width, 6);
        Assert.Equal(359, bars[1].X, 6);
        Assert.Equal(1, bars[1].Width, 6);
        Assert.Equal(359, SessionTimeline.HairlineX(400, 360));
        Assert.Equal(0, SessionTimeline.HairlineX(-5, 360));
        Assert.Equal(0x99FFFFFFu, SessionTimeline.Color(Phase.Working));
        Assert.Equal(CollisionMarker.Amber, SessionTimeline.Color(Phase.Waiting));
    }
}
