using AgentBar.Core.Sessions;

namespace AgentBar.Core.Tests;

/// The state.d watcher: what it prunes, what it hides, what it decays, and when it says
/// something changed.
public class SessionStoreTests : IDisposable
{
    private readonly TempDir _root = new("agentbar-store");
    private string State => _root.Sub("state.d");
    public void Dispose() => _root.Dispose();

    private SessionStore Store(Func<int, bool>? alive = null) =>
        new(State, new ModSidecars(_root.Sub("mods.d")), new FixedProbe(alive ?? (_ => true)))
        {
            ClaudeHome = _root.Path,
        };

    private void Row(string id, object o) => T.WriteJson(State, $"{id}.json", o);
    private bool OnDisk(string id) => File.Exists(Path.Combine(State, $"{id}.json"));

    [Fact]
    public void ADeadPidOrADayOldRowIsPrunedFromDisk()
    {
        var now = T.Now;
        Row("dead", new { agent = "codex", state = "tool", pid = 4242, ts = now });
        Row("old", new { agent = "codex", state = "idle", pid = 0, ts = now - 90_000 });
        Row("live", new { agent = "codex", state = "tool", pid = 7, ts = now });
        var s = Store(pid => pid != 4242);
        s.Refresh();
        Assert.False(OnDisk("dead"));
        Assert.False(OnDisk("old"));
        Assert.True(OnDisk("live"));
        Assert.Equal(new[] { "live" }, s.Sessions.Select(x => x.Id));
    }

    [Fact]
    public void AnUnstartedRowIsKeptButNotListedAndJunkIsLeftAlone()
    {
        Row("quiet", new { agent = "claude", state = "idle", started = false, ts = T.Now });
        File.WriteAllText(Path.Combine(State, "torn.json"), "{\"agent\":");
        File.WriteAllText(Path.Combine(State, "notes.txt"), "not a row");
        var s = Store();
        s.Refresh();
        Assert.Empty(s.Sessions);
        Assert.True(OnDisk("quiet"));
        Assert.True(OnDisk("torn"));
    }

    [Fact]
    public void RowsAreSortedByPriorityThenRecency()
    {
        var now = T.Now;
        Row("done", new { agent = "codex", state = "done", ts = now });
        Row("old-work", new { agent = "codex", state = "tool", ts = now - 100 });
        Row("new-work", new { agent = "codex", state = "thinking", ts = now - 10 });
        Row("ask", new { agent = "codex", state = "permission", ts = now - 500 });
        Row("err", new { agent = "codex", state = "error", ts = now });
        var s = Store();
        s.Refresh();
        Assert.Equal(new[] { "ask", "new-work", "old-work", "err", "done" }, s.Sessions.Select(x => x.Id));
    }

    /// The launch snapshot always reaches `Changed`, even empty; after that only a
    /// visible change does.
    [Fact]
    public void ChangedFiresOnTheFirstPassAndThenOnlyOnAVisibleChange()
    {
        var s = Store();
        var calls = new List<IReadOnlyList<Session>>();
        s.Changed += calls.Add;
        s.Refresh();
        Assert.Single(calls);
        Assert.Empty(calls[0]);
        s.Refresh();
        Assert.Single(calls);
        var now = T.Now;
        Row("a", new { agent = "codex", state = "tool", label = "Running", ts = now });
        s.Refresh();
        Assert.Equal(2, calls.Count);
        // Only the time moved: nothing visible.
        Row("a", new { agent = "codex", state = "tool", label = "Running", ts = now + 1 });
        s.Refresh();
        Assert.Equal(2, calls.Count);
        // The prompt changed while state and label held still: visible.
        Row("a", new { agent = "codex", state = "tool", label = "Running", ts = now + 2, prompt = "next" });
        s.Refresh();
        Assert.Equal(3, calls.Count);
    }

    /// Antigravity emits no terminal event: a working row that has gone quiet for 90 s
    /// decays to done, marked as a guess.
    [Fact]
    public void AQuietAntigravityRowDecaysToDone()
    {
        var now = T.Now;
        Row("ag", new { agent = "antigravity", state = "tool", ts = now - 120 });
        Row("fresh", new { agent = "antigravity", state = "tool", ts = now - 10 });
        var s = Store();
        s.Refresh();
        var ag = s.Sessions.Single(x => x.Id == "ag");
        Assert.Equal(SessionState.Done, ag.State);
        Assert.True(ag.Decayed);
        Assert.Equal(SessionState.Tool, s.Sessions.Single(x => x.Id == "fresh").State);
    }

    [Fact]
    public void TheRadarCanBeSwitchedOff()
    {
        var now = T.Now;
        var repo = _root.Sub("repo");
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        var f = Path.Combine(repo, "a.cs");
        Row("a", new { agent = "claude", state = "tool", cwd = repo, ts = now, edits = new[] { new { path = f, ts = now - 30 } } });
        Row("b", new { agent = "codex", state = "tool", cwd = repo, ts = now, edits = new[] { new { path = f, ts = now - 20 } } });
        var on = Store();
        on.Refresh();
        Assert.All(on.Sessions, x => Assert.Equal(Collisions.Kind.File, x.Collision?.Kind));
        var off = Store();
        off.CollisionRadarEnabled = () => false;
        off.Refresh();
        Assert.All(off.Sessions, x => Assert.Null(x.Collision));
    }

    [Fact]
    public void TheCodexMergeRunsBeforeCollisions()
    {
        Row("codex-1", new { agent = "codex", state = "tool", ts = T.Now });
        var s = Store();
        var seen = 0;
        s.CodexMerge = rows => { seen = rows.Count; return rows.Select(r => r with { ContextPercent = 12 }).ToList(); };
        s.Refresh();
        Assert.Equal(1, seen);
        Assert.Equal(12, s.Sessions.Single().ContextPercent);
    }

    [Fact]
    public void WaitingOnDiskCountsLiveWaitingRowsWithoutPruning()
    {
        var now = T.Now;
        Row("a", new { agent = "claude", state = "permission", ts = now });
        Row("b", new { agent = "claude", state = "question", ts = now });
        Row("c", new { agent = "claude", state = "tool", ts = now });
        Row("old", new { agent = "claude", state = "permission", ts = now - 90_000 });
        Assert.Equal(2, SessionStore.WaitingOnDisk(State, FixedProbe.AllAlive));
        Assert.True(OnDisk("old"));
    }

    /// Started with a synchronization context, the store delivers there; the poll and
    /// the directory watch keep it current without anybody calling `Refresh`.
    [Fact]
    public async Task TheWatchDeliversOnTheGivenContext()
    {
        var ctx = new RecordingContext();
        using var s = new SessionStore(State, new ModSidecars(_root.Sub("mods.d")), FixedProbe.AllAlive, ctx);
        var got = new TaskCompletionSource<IReadOnlyList<Session>>(TaskCreationOptions.RunContinuationsAsynchronously);
        s.Changed += rows => { if (rows.Count == 1) got.TrySetResult(rows); };
        s.Start();
        Row("w", new { agent = "codex", state = "tool", ts = T.Now });
        var done = await Task.WhenAny(got.Task, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.Same(got.Task, done);
        Assert.True(ctx.Posts > 0);
    }

    private sealed class RecordingContext : SynchronizationContext
    {
        private int _posts;
        public int Posts => Volatile.Read(ref _posts);
        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref _posts);
            ThreadPool.QueueUserWorkItem(_ => d(state));
        }
    }
}
