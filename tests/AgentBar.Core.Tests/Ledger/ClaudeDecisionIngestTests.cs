using AgentBar.Core.Ledger;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Tests.Ledger;

/// What Claude Code decided without asking, into the ledger: one row per tool
/// call, ever — across restarts, a forgotten ledger, and a lost memory file.
public sealed class ClaudeDecisionIngestTests : IDisposable
{
    private readonly TempDir _dir = new("agentbar-ingest");
    private readonly double _now = Session.UnixNow();
    private string LedgerPath => Path.Combine(_dir.Path, "decisions.jsonl");
    private string StorePath => Path.Combine(_dir.Path, "mods.d", ".ingested.json");

    public void Dispose() => _dir.Dispose();

    private ModReport Report(string[] ids, string session = "s1", double age = 5) => new()
    {
        SessionId = session, Ts = _now, Cwd = "/work/proj",
        Decisions = ids.Select(id => new ModReport.Decision
        {
            Id = id, Ts = _now - age, Tool = "Bash", Command = "git status --short",
            Verdict = "allow", By = "rule", Rule = "Bash(git status:*)",
        }).ToList(),
    };

    private void Ingest(IReadOnlyList<ModReport> reports, bool enabled = true, IReadOnlySet<string>? onDisk = null)
    {
        var i = new ClaudeDecisionIngest(LedgerPath, StorePath, () => enabled, L.NoKey());
        i.Ingest(reports, new Dictionary<string, string> { ["s1"] = "proj" }, onDisk ?? new HashSet<string> { "s1", "s2" }, _now);
        i.Flush();
    }

    private IEnumerable<string> Ids => DecisionLedger.Read(LedgerPath).Select(r => r.ToolUseId);

    [Fact]
    public void ADecisionBecomesAClaudeRow()
    {
        Ingest(new[] { Report(new[] { "toolu_1" }) });
        var row = DecisionLedger.Read(LedgerPath).First();
        Assert.Equal("claude", row.Via);
        Assert.Equal("claude", row.Agent);
        Assert.Equal("s1", row.SessionId);
        Assert.Equal("proj", row.Project);
        Assert.Equal("/work/proj", row.Cwd);
        Assert.Equal("Bash", row.Tool);
        Assert.Equal("bash:git status", row.Shape);
        Assert.Equal("Bash: git status --short", row.Display);
        Assert.Equal("allow", row.Decision);
        Assert.Equal(0, row.Waited);
        Assert.Equal("rule", row.By);
        Assert.Equal("Bash(git status:*)", row.ClaudeRule);
        Assert.Equal("toolu_1", row.ToolUseId);
        Assert.Equal("", row.Rule);          // never an AgentBar rule's id
    }

    /// Restarting the app — a fresh instance reading the same files — writes
    /// nothing twice.
    [Fact]
    public void ARestartWritesNothingTwice()
    {
        Ingest(new[] { Report(new[] { "a", "b" }) });
        Ingest(new[] { Report(new[] { "a", "b", "c" }) });
        Ingest(new[] { Report(new[] { "a", "b", "c" }) });
        Assert.Equal(new[] { "a", "b", "c" }, Ids);
    }

    /// Either memory alone is enough: the ledger's own ids when the small file is
    /// lost, the small file when the ledger was emptied by `agentbar forget`.
    [Fact]
    public void EitherMemoryAloneIsEnough()
    {
        Ingest(new[] { Report(new[] { "a", "b" }) });
        File.Delete(StorePath);
        Ingest(new[] { Report(new[] { "a", "b" }) });
        Assert.Equal(new[] { "a", "b" }, Ids);

        Ingest(new[] { Report(new[] { "a", "b" }) });          // the small file is back
        File.WriteAllBytes(LedgerPath, Array.Empty<byte>());     // agentbar forget
        Ingest(new[] { Report(new[] { "a", "b", "c" }) });
        Assert.Equal(new[] { "c" }, Ids);                        // forgotten stays forgotten
    }

    /// The switch the person's own clicks obey. Off, nothing is kept — and turning
    /// it back on does not backfill what happened meanwhile.
    [Fact]
    public void RememberingOffKeepsNothingAndBackfillsNothing()
    {
        Ingest(new[] { Report(new[] { "a" }) }, enabled: false);
        Assert.Empty(Ids);
        Ingest(new[] { Report(new[] { "a", "b" }) }, enabled: true);
        Assert.Equal(new[] { "b" }, Ids);
    }

    [Fact]
    public void ADecisionThePruneWouldDropIsNotWritten()
    {
        Ingest(new[] { Report(new[] { "old" }, age: DecisionLedger.MaxAge + 60) });
        Assert.Empty(Ids);
    }

    /// The memory of a session whose sidecar is gone goes with it, so the small
    /// file stays the size of the folder it describes.
    [Fact]
    public void TheMemoryFollowsTheFolder()
    {
        Ingest(new[] { Report(new[] { "a" }), Report(new[] { "b" }, "s2") });
        Assert.Equal(new HashSet<string> { "s1", "s2" }, ClaudeDecisionIngest.Load(StorePath).Keys.ToHashSet());
        Ingest(new[] { Report(new[] { "a", "c" }) }, onDisk: new HashSet<string> { "s1" });
        var kept = ClaudeDecisionIngest.Load(StorePath);
        Assert.Equal(new HashSet<string> { "s1" }, kept.Keys.ToHashSet());
        Assert.Equal(new HashSet<string> { "a", "c" }, kept["s1"]);
    }

    // MARK: - What a row says

    private static ModReport.Decision D(string tool, string command = "", string file = "", string url = "",
                                        string description = "") =>
        new() { Id = "x", Ts = 1, Tool = tool, Command = command, FilePath = file, Url = url,
                Description = description, Verdict = "allow", By = "mode" };

    [Fact]
    public void TheLineReadsLikeThePromptWould()
    {
        Assert.Equal("Bash: npm test", ClaudeDecisionIngest.Display(D("Bash", command: "npm test\nmore"), ""));
        Assert.Equal("Edit: src/a.swift", ClaudeDecisionIngest.Display(D("Edit", file: "/work/proj/src/a.swift"), "/work/proj"));
        Assert.Equal("WebFetch: https://x.dev", ClaudeDecisionIngest.Display(D("WebFetch", url: "https://x.dev"), ""));
        Assert.Equal("github: create_issue", ClaudeDecisionIngest.Display(D("mcp__github__create_issue"), ""));
        Assert.Equal("Task: Explore", ClaudeDecisionIngest.Display(D("Task", description: "Explore"), ""));
        Assert.Equal("Task", ClaudeDecisionIngest.Display(D("Task"), ""));
        var cut = ClaudeDecisionIngest.Display(D("Bash", command: new string('a', 100)), "");
        Assert.Equal("Bash: " + new string('a', 59) + "…", cut);
    }

    /// Windows: a file inside the session's folder reads relative to it whichever
    /// separator the agent wrote.
    [Fact]
    public void AWindowsFileReadsRelativeToTheSession() =>
        Assert.Equal(@"Edit: src\a.cs", ClaudeDecisionIngest.Display(D("Edit", file: @"C:\work\proj\src\a.cs"), @"C:\work\proj"));

    [Fact]
    public void AnEditIsShapedByFolder()
    {
        var r = new ModReport
        {
            SessionId = "s", Ts = _now,
            Decisions = new[] { new ModReport.Decision { Id = "e", Ts = _now, Tool = "Edit", FilePath = "/w/Sources/x.swift", Verdict = "deny", By = "hook" } },
        };
        var rows = ClaudeDecisionIngest.Rows(r, "", new HashSet<string>(), _now);
        Assert.Equal("edit:Sources/*.swift", rows.First().Shape);
        Assert.Equal("deny", rows.First().Decision);
        Assert.Equal("", rows.First().ClaudeRule);
    }
}
