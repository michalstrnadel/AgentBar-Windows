using AgentBar.Core.Sessions;

namespace AgentBar.Core.Tests;

/// `state.d` is written by anybody the protocol invites — hooks, the cloud poller, rows
/// mirrored from another machine — and a time outside any sane range breaks the first
/// conversion it meets. These pin that such a time never gets that far.
public class SessionTimeTests
{
    [Fact]
    public void AnAbsurdTimeIsNoTime()
    {
        Assert.Equal(0, Session.PlausibleTime(T.El("1e300")));
        Assert.Equal(0, Session.PlausibleTime(T.El("-1e300")));
        Assert.Equal(0, Session.PlausibleTime(double.PositiveInfinity));
        Assert.Equal(0, Session.PlausibleTime(double.NaN));
        Assert.Equal(0, Session.PlausibleTime(T.El("\"1789000000\"")));
        Assert.Equal(0, Session.PlausibleTime((System.Text.Json.JsonElement?)null));
    }

    [Fact]
    public void AnOrdinaryTimeSurvives()
    {
        Assert.Equal(1_789_000_000, Session.PlausibleTime(T.El("1789000000")));
        Assert.Equal(1_789_000_000.5, Session.PlausibleTime(T.El("1789000000.5")));
    }

    [Fact]
    public void ARowWithAnAbsurdStartStillDecodesAndDoesNotThrow()
    {
        using var dir = new TempDir();
        var now = (long)T.Now;
        var path = dir.File("x.json", $"{{\"agent\":\"claude\",\"state\":\"error\",\"sessionId\":\"x\",\"pid\":1,\"started\":true,\"ts\":{now},\"started_at\":1e300}}");
        var s = Session.FromFile(path)!;
        Assert.Equal(0, s.StartedAt);
        Assert.Null(s.Elapsed());
        Assert.Equal(SessionState.Error, s.State);
    }

    /// `agent_name` comes from whoever wrote the row and lands in a menu row and a banner
    /// title: a newline or an escape must not get that far, nor a name long enough to
    /// push the state off the edge.
    [Fact]
    public void AnAgentNameIsCleanedAndCapped()
    {
        Assert.Equal("Aider", Session.DisplayName("  Aider  "));
        Assert.Equal("Aider[31m", Session.DisplayName("Ai\nder\u001B[31m\t"));
        Assert.Equal(24, Session.DisplayName(new string('x', 40)).Length);
        Assert.Equal("", Session.DisplayName(T.El("42")));
        Assert.Equal("", Session.DisplayName((string?)null));

        var s = T.Row(new { agent = "mine", agent_name = "My\u0007 Very Long Agent Name That Goes On", state = "idle" });
        Assert.Equal("My Very Long Agent Name", s.AgentName);
        Assert.Equal("My Very Long Agent Name", s.Agent.Name);
        Assert.Equal("mine", s.Agent.Id);
    }

    /// A submodule's `.git` is a file whose `gitdir:` is relative to the directory holding
    /// it. Read as given, it named nothing and the branch went missing.
    [Fact]
    public void ARelativeGitdirIsReadFromTheDirectoryHoldingIt()
    {
        using var root = new TempDir("agentbar-git");
        var modules = root.Sub(Path.Combine(".git", "modules", "sub"));
        var sub = root.Sub("sub");
        File.WriteAllText(Path.Combine(modules, "HEAD"), "ref: refs/heads/feature/x\n");
        File.WriteAllText(Path.Combine(sub, ".git"), "gitdir: ../.git/modules/sub\n");
        var s = T.Row(new { agent = "claude", state = "thinking", pid = 1, cwd = sub, ts = T.Now });
        Assert.Equal("feature/x", s.GitBranch);
    }

    [Fact]
    public void ADetachedHeadIsItsShortSha()
    {
        using var root = new TempDir("agentbar-git");
        var git = root.Sub(".git");
        File.WriteAllText(Path.Combine(git, "HEAD"), "0123456789abcdef\n");
        Assert.Equal("0123456", T.Row(new { cwd = root.Path }).GitBranch);
        Assert.Null(T.Row(new { cwd = Path.Combine(root.Path, "nowhere") }).GitBranch);
    }

    [Fact]
    public void ElapsedAndModelChip()
    {
        var s = T.Row(new { started_at = 1_000, model = "claude-opus-5" });
        Assert.Equal("<1m", s.Elapsed(1_030));
        Assert.Equal("28m", s.Elapsed(1_000 + 28 * 60));
        Assert.Equal("3h", s.Elapsed(1_000 + 3 * 3600 + 5));
        Assert.Equal("2d", s.Elapsed(1_000 + 2 * 86400));
        Assert.Null(s.Elapsed(900));
        Assert.Equal("opus-5", s.ModelChip);
        Assert.Null(T.Row(new { }).ModelChip);
    }

    [Fact]
    public void PriorityPutsWaitingFirstAndErrorsBelowWork()
    {
        Assert.True(SessionState.Permission.Priority() > SessionState.Question.Priority());
        Assert.True(SessionState.Question.Priority() > SessionState.Tool.Priority());
        Assert.True(SessionState.Thinking.Priority() > SessionState.Error.Priority());
        Assert.True(SessionState.Error.Priority() > SessionState.Done.Priority());
        Assert.Equal(SessionState.Idle, SessionStateExtensions.Parse("end"));
    }

    /// Third-party writers: a pid or a list that is not what it says degrades to nothing,
    /// never to an exception.
    [Fact]
    public void JunkFieldsDegradeQuietly()
    {
        var s = T.Row(new { pid = 99999999999L, activity = new object[] { "a", 1 }, todo = "3/7", subagentRuns = new object[] { new { type = "Explore" }, "x" } });
        Assert.Equal(0, s.Pid);
        Assert.Empty(s.Activity);          // a list with a number in it is no list of labels
        Assert.Null(s.Todo);
        Assert.Empty(s.SubagentTypes);     // `as? [[String: Any]]` fails whole
        Assert.True(s.Started);
        Assert.Equal("claude", T.Row(new { }).AgentId);
        var long_ = T.Row(new { activity = new[] { "1", "2", "3", "4", "5", "6", new string('x', 50) } });
        Assert.Equal(new[] { "1", "2", "3", "4", "5" }, long_.Activity);
    }
}

/// "Compacting…" rides on the label of a working row (docs/claude-code-states.md); these
/// hold the C# side to the exact string update.js writes.
public class CompactingTests
{
    [Fact]
    public void TheHookAndTheAppAgreeOnTheLabel()
    {
        // update.js is the writer; a drift here means the tray never says it.
        var hook = File.ReadAllText(Path.Combine(T.RepoRoot(), "scripts", "hooks", "claude", "update.js"));
        Assert.Contains($"const COMPACTING = \"{Session.CompactingLabel}\";", hook);
    }

    [Fact]
    public void ACompactingSessionIsCompacting()
    {
        Assert.True(Session.Preview(SessionState.Thinking, "AgentBar", Session.CompactingLabel).IsCompacting);
        foreach (var label in new[] { "Thinking…", "Running command", "" })
            Assert.False(Session.Preview(SessionState.Thinking, "AgentBar", label).IsCompacting);
    }

    /// Only a working row is compacting; a stale label on a done row is not.
    [Fact]
    public void TheLabelAloneOnAFinishedRowIsNotCompacting() =>
        Assert.False(Session.Preview(SessionState.Done, "AgentBar", Session.CompactingLabel).IsCompacting);
}

/// A finished turn that left work running says so.
public class BackgroundWorkTests
{
    [Fact]
    public void ADoneTurnSaysWhatItLeftRunning()
    {
        var w = BackgroundWork.From(T.El(new object[]
        {
            new { type = "shell", what = "npm run dev" }, new { type = "subagent", what = "Explore" },
            new { type = "shell", what = "tail -f log" },
        }), T.El("1"))!;
        Assert.Equal("3 still running · shell, subagent · wakes again later", w.Text);
        Assert.Equal("shell: npm run dev\nsubagent: Explore\nshell: tail -f log", w.Detail);
    }

    [Fact]
    public void NothingLeftRunningIsNoLine()
    {
        Assert.Null(BackgroundWork.From(T.El("[]"), T.El("0")));
        Assert.Null(BackgroundWork.From(null, null));
        Assert.Null(BackgroundWork.From(T.El(new object[] { new { what = "no type" } }), null));
    }

    [Fact]
    public void TheSessionReadsIt()
    {
        var s = T.RowText("""
            {"sessionId":"s","agent":"claude","state":"done","ts":1,
             "background":[{"type":"monitor","what":"CI"}],"wakeups":2}
            """);
        Assert.Equal("1 still running · monitor · 2 wakeups scheduled", s.Background?.Text);
    }
}

/// Which subagent asked, and which are working: read from what the hooks wrote.
public class SubagentTests
{
    [Fact]
    public void TheSessionListsItsWorkingSubagents()
    {
        var s = T.RowText("""
            {"sessionId":"s","agent":"claude","state":"tool","ts":1,
             "subagentRuns":[{"id":"a","type":"Explore","ts":1},{"id":"b","type":"code-reviewer","ts":1}]}
            """);
        Assert.Equal(new[] { "Explore", "code-reviewer" }, s.SubagentTypes);
        Assert.Equal(2, s.SubagentCount);
    }
}

/// The agent's own task list, as the row carries it.
public class TaskProgressTests
{
    [Fact]
    public void ReadsTheCountAndTheStep()
    {
        var t = TaskProgress.From(T.El(new { done = 3, total = 7, now = "Running\ntests" }))!;
        Assert.Equal("3/7 · Running tests", t.Text);
        Assert.Equal(3.0 / 7.0, t.Fraction);
    }

    [Fact]
    public void NonsenseIsNoProgress()
    {
        Assert.Null(TaskProgress.From(T.El(new { done = 1, total = 0 })));
        Assert.Null(TaskProgress.From(T.El(new { done = -1, total = 3 })));
        Assert.Null(TaskProgress.From(T.El("\"3/7\"")));
        Assert.Equal(3, TaskProgress.From(T.El(new { done = 9, total = 3 }))!.Done);
    }
}
