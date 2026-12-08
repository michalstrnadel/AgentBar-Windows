using AgentBar.Core.Blast;
using AgentBar.Core.Requests;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Tests.Blast;

/// "Try an approval": a request that exists on screen only, and an answer that
/// writes nothing. Each test has its own instance and fires the expiry by hand.
public class DemoApprovalTests
{
    private sealed class ManualClock
    {
        public Action? Pending;
        public TimeSpan? Delay;
        public int Cancelled;
        public IDisposable Schedule(TimeSpan delay, Action act)
        {
            Delay = delay;
            Pending = act;
            return new Cancel(this);
        }
        private sealed class Cancel(ManualClock c) : IDisposable
        {
            public void Dispose() { c.Cancelled++; c.Pending = null; }
        }
    }

    [Fact]
    public void TheDemoDecodesThroughTheRealTypes()
    {
        var pair = DemoApproval.Make(DateTimeOffset.UtcNow);
        Assert.NotNull(pair);
        var (s, r) = pair!.Value;
        Assert.Equal(DemoApproval.SessionId, s.Id);
        Assert.Equal(SessionState.Permission, s.State);
        Assert.Equal(DemoApproval.SessionId, r.SessionId);
        Assert.Equal("Bash: npm test", r.Display);
        Assert.True(DemoApproval.IsDemo(r) && DemoApproval.IsDemo(s));
        Assert.IsType<ApprovalContext.Bash>(r.Context);
        // It never batches: no directory to run in.
        Assert.Null(ApprovalBatch.Key(r, s.Cwd));
    }

    [Fact]
    public void ItIsMergedInWhileItWaitsAndGoneAfter()
    {
        var clock = new ManualClock();
        var demo = new DemoApproval(clock.Schedule);
        var changes = 0;
        var ended = "";
        demo.OnChange = () => changes++;
        demo.OnFinish = b => ended = b;
        demo.Start();
        Assert.True(demo.IsActive);
        Assert.Single(demo.Merged(Array.Empty<Session>()));
        Assert.Single(demo.Merged(Array.Empty<ApprovalRequest>()));
        demo.Start();                                  // a second press adds nothing
        Assert.Single(demo.Merged(Array.Empty<ApprovalRequest>()));
        demo.Finish("deny");
        Assert.False(demo.IsActive);
        Assert.Equal("deny", ended);
        Assert.Empty(demo.Merged(Array.Empty<Session>()));
        Assert.Equal(2, changes);
        Assert.Equal(1, clock.Cancelled);
    }

    [Fact]
    public void ItExpiresByItselfAfterItsLifetime()
    {
        var clock = new ManualClock();
        var demo = new DemoApproval(clock.Schedule);
        var ended = "";
        demo.OnFinish = b => ended = b;
        demo.Start();
        Assert.Equal(DemoApproval.Lifetime, clock.Delay);
        clock.Pending!();
        Assert.False(demo.IsActive);
        Assert.Equal("expired", ended);
    }

    [Fact]
    public void AnAnswerAfterItEndedDoesNothing()
    {
        var clock = new ManualClock();
        var demo = new DemoApproval(clock.Schedule);
        var finishes = 0;
        demo.OnFinish = _ => finishes++;
        demo.Start();
        demo.Finish("allow");
        demo.Finish("deny");
        Assert.Equal(1, finishes);
    }

    [Fact]
    public void RealRowsKeepTheirPlaceBehindIt()
    {
        var demo = new DemoApproval(new ManualClock().Schedule);
        var real = T.Row(new { agent = "claude", state = "tool", ts = T.Now }, "real");
        demo.Start();
        var merged = demo.Merged(new[] { real });
        Assert.Equal(new[] { DemoApproval.SessionId, "real" }, merged.Select(x => x.Id));
    }
}
