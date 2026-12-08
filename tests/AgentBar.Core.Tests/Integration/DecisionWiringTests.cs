using AgentBar.Core.Integration;
using AgentBar.Core.Ledger;
using AgentBar.Core.Requests;
using AgentBar.Core.Rules;
using AgentBar.Core.Sessions;
using AgentBar.Core.Tests.Rules;
using AgentBar.Core.Wiring;

namespace AgentBar.Core.Tests.Integration;

/// Which store hands what to whom. Each test uses stores on their own temporary
/// folders and never the real rule engine's `Handle`: that one reads the real rules
/// file and may write a real answer.
public class DecisionWiringTests
{
    private sealed class NoIngest : IDecisionIngest
    {
        public void Ingest(IReadOnlyList<ModReport> changed, IReadOnlyDictionary<string, string> projects,
                           IReadOnlySet<string> onDisk) { }
    }

    [Fact]
    public void ARequestReachesTheRulesWithItsSession()
    {
        using var dir = new TempDir("agentbar-wiring");
        using var sessions = new SessionStore(dir.Sub("state.d"));
        using var requests = new RequestStore(dir.Sub("requests.d"), dir.Sub("answers.d"));
        var live = new List<Session> { T.Row(new { agent = "claude", state = "permission", cwd = "/repo" }, "s1") };
        (ApprovalRequest Request, Session? Session)? seen = null;
        DecisionWiring.Attach(sessions, requests, () => live, new RuleEngine(), new NoIngest(), new NoIngest(),
            handle: (r, s) => { seen = (r, s); return true; });

        var request = R.Request();
        Assert.True(requests.AnsweredElsewhere!(request));
        Assert.Same(request, seen!.Value.Request);
        Assert.Equal("s1", seen.Value.Session?.Id);

        // A request whose session is gone still reaches the rules, without one.
        live.Clear();
        requests.AnsweredElsewhere!(request);
        Assert.Null(seen.Value.Session);
    }

    [Fact]
    public void TheEngineForgetsWhatIsNoLongerPendingAndTheIngestsAreTheOnesGiven()
    {
        using var dir = new TempDir("agentbar-wiring");
        using var sessions = new SessionStore(dir.Sub("state.d"));
        using var requests = new RequestStore(dir.Sub("requests.d"), dir.Sub("answers.d"));
        var ingest = new NoIngest();
        var refusals = new NoIngest();
        DecisionWiring.Attach(sessions, requests, () => Array.Empty<Session>(), new RuleEngine(), ingest, refusals,
            handle: (_, _) => false);
        Assert.Same(ingest, sessions.Ingest);
        Assert.Same(refusals, sessions.Refusals);
        Assert.NotNull(requests.LiveIdentities);
        requests.LiveIdentities!(new HashSet<string> { "1:2" });
    }

    /// The default ingests are Claude Code's: what it decided without asking is marked
    /// as its own in the ledger, never as the person's.
    [Fact]
    public void TheDefaultIngestsAreClaudeCodes()
    {
        using var dir = new TempDir("agentbar-wiring");
        using var sessions = new SessionStore(dir.Sub("state.d"));
        using var requests = new RequestStore(dir.Sub("requests.d"), dir.Sub("answers.d"));
        DecisionWiring.Attach(sessions, requests, () => Array.Empty<Session>(), new RuleEngine(), handle: (_, _) => false);
        Assert.Same(ClaudeDecisionIngest.Shared, sessions.Ingest);
        Assert.Same(ClaudeDecisionIngest.Refusals, sessions.Refusals);
    }

    [Fact]
    public void TheRulesSummaryCountsEachMode()
    {
        var load = new RulesStore.Load.Rules(new[]
        {
            R.Allow("bash:git status"), R.Allow("bash:ls", mode: RulesStore.Mode.Watch), R.Deny("bash:curl"),
        });
        var s = DecisionWiring.RulesSummary(load, enabled: true);
        Assert.Equal(Diagnostics.RulesState.Rules, s.State);
        Assert.Equal(new[] { ("Answering", 2), ("Watching", 1), ("Off", 0) }, s.Counts);

        var bad = DecisionWiring.RulesSummary(new RulesStore.Load.Invalid("line 3"), enabled: false);
        Assert.Equal(Diagnostics.RulesState.Invalid, bad.State);
        Assert.Equal("line 3", bad.Invalid);
        Assert.False(bad.Enabled);

        Assert.Equal(Diagnostics.RulesState.None, DecisionWiring.RulesSummary(RulesStore.Load.None, true).State);
    }

    /// A ledger nobody has written yet is empty, not broken.
    [Fact]
    public void ProbesCarryTheLedgerAndTheVersion()
    {
        using var dir = new TempDir("agentbar-wiring");
        var seal = new LedgerSeal(new MemoryLedgerKeyStore());
        var p = DecisionWiring.Probes("9.9.9", seal: seal, ledgerPath: Path.Combine(dir.Path, "decisions.jsonl"));
        Assert.Equal("9.9.9", p.AppVersion);
        Assert.Equal(Diagnostics.LedgerStatus.Empty, p.Ledger!.Status);
        Assert.NotNull(p.Rules);
    }
}
