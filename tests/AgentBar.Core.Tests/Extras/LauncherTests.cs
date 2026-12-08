using AgentBar.Core.Agents;
using AgentBar.Core.Extras;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;
using AgentBar.Core.Tests.Surfaces;

namespace AgentBar.Core.Tests.Extras;

/// Starting a task. The prompt is the only place in this app where something a person
/// typed meets a shell, so most of this is about that meeting.
public class LauncherTests
{
    private static Agent A(string id) => Agent.ById(id);
    /// A stand-in for "the tool is installed": none of these agents exist on a CI runner.
    private static string? Anywhere(string cli) => $"C:\\agents\\{cli}.exe";
    private static string? Shims(string cli) => $"C:\\Users\\me\\AppData\\Roaming\\npm\\{cli}.cmd";

    // MARK: - Quoting

    [Fact]
    public void PowerShellQuotingSurvivesTheThingsPeopleType()
    {
        Assert.Equal("'fix the bug'", Launcher.Quote("fix the bug"));
        Assert.Equal("'it''s broken'", Launcher.Quote("it's broken"));
        Assert.Equal("'delete $HOME'", Launcher.Quote("delete $HOME"));
        Assert.Equal("'$(whoami)'", Launcher.Quote("$(whoami)"));
        Assert.Equal("'a\"b'", Launcher.Quote("a\"b"));
        // PowerShell reads the typographic single quotes as quotes too.
        Assert.Equal("'it’’s'", Launcher.Quote("it’s"));
    }

    /// `CommandLineToArgvW`'s rules, done by hand: what goes in must come back out as one
    /// argument, byte for byte.
    [Theory]
    [InlineData("fix", "fix")]
    [InlineData("fix the bug", "\"fix the bug\"")]
    [InlineData("a\"b", "\"a\\\"b\"")]
    [InlineData("C:\\dir with space\\", "\"C:\\dir with space\\\\\"")]
    [InlineData("back\\\\\"quote", "\"back\\\\\\\\\\\"quote\"")]
    [InlineData("", "\"\"")]
    public void WindowsArgumentsAreEscapedExactly(string input, string expected) =>
        Assert.Equal(expected, Launcher.WindowsArg(input));

    /// The parse half of the round trip, written from the documented rules, so the test
    /// does not trust the escaper to check itself.
    private static List<string> ParseArgv(string cmd)
    {
        var args = new List<string>();
        var cur = new System.Text.StringBuilder();
        var inQ = false;
        var any = false;
        for (var i = 0; i < cmd.Length; i++)
        {
            var c = cmd[i];
            if (c == '\\')
            {
                var n = 0;
                while (i < cmd.Length && cmd[i] == '\\') { n++; i++; }
                if (i < cmd.Length && cmd[i] == '"') { cur.Append('\\', n / 2); if (n % 2 == 1) cur.Append('"'); else { inQ = !inQ; any = true; } }
                else { cur.Append('\\', n); i--; }
                continue;
            }
            if (c == '"') { inQ = !inQ; any = true; continue; }
            if (c == ' ' && !inQ) { if (cur.Length > 0 || any) args.Add(cur.ToString()); cur.Clear(); any = false; continue; }
            cur.Append(c);
        }
        if (cur.Length > 0 || any) args.Add(cur.ToString());
        return args;
    }

    [Fact]
    public void APromptCannotEscapeItsArgument()
    {
        foreach (var p in new[] { "'; echo pwned; echo '", "$(id)", "`id`", "a\"b", "it's", "back\\slash", "trail\\",
                                  "\" & calc & \"", "x\\\" y" })
            Assert.Equal(new[] { p }, ParseArgv(Launcher.WindowsArg(p)));
    }

    /// `cmd.exe` reads a batch file's arguments itself, and quotes do not stop `%`.
    [Fact]
    public void ABatchShimIsHandedOnlyWhatCmdReadsLiterally()
    {
        Assert.True(Launcher.BatchSafe("fix the bug & then | test <it> ^now"));
        foreach (var bad in new[] { "100%", "%PATH%", "say \"hi\"", "wow!", "two\nlines", "tab\there" })
            Assert.False(Launcher.BatchSafe(bad), bad);
        Assert.Equal("\"a & b\"", Launcher.BatchArg("a & b"));
        Assert.Equal("\"C:\\x\\\\\"", Launcher.BatchArg("C:\\x\\"));
    }

    [Fact]
    public void AnUnsafePromptForAShimIsNotStartedButCopied()
    {
        var safe = Launcher.PlanFor(new Launcher.Task(A("claude"), "C:\\repo", "fix & test"), Shims)!;
        Assert.True(safe.Direct);
        Assert.Equal("\"fix & test\"", safe.Arguments);

        var unsafePlan = Launcher.PlanFor(new Launcher.Task(A("claude"), "C:\\repo", "use 100% of %PATH%"), Shims)!;
        Assert.False(unsafePlan.Direct);
        Assert.StartsWith("Set-Location -LiteralPath 'C:\\repo'; & ", unsafePlan.Shell);

        // A real .exe takes anything, escaped exactly.
        Assert.True(Launcher.PlanFor(new Launcher.Task(A("claude"), "C:\\repo", "use 100% of %PATH%"), Anywhere)!.Direct);
    }

    [Fact]
    public void TheCommandStartsByEnteringTheDirectoryQuoted()
    {
        var plan = Launcher.PlanFor(new Launcher.Task(A("claude"), "C:\\Users\\me\\My Repo", "hi"), Anywhere)!;
        Assert.Equal("Set-Location -LiteralPath 'C:\\Users\\me\\My Repo'; & 'C:\\agents\\claude.exe' 'hi'", plan.Shell);
    }

    // MARK: - Which agents get the prompt

    [Fact]
    public void OnlyVerifiedAgentsAreHandedThePrompt()
    {
        Assert.True(A("claude").TakesPrompt);
        Assert.True(A("codex").TakesPrompt);
        Assert.True(A("cursor").TakesPrompt);
        Assert.True(A("gemini").TakesPrompt);
        Assert.False(A("copilot").TakesPrompt);
        Assert.False(A("opencode").TakesPrompt);
        Assert.False(A("qwen").TakesPrompt);
    }

    [Fact]
    public void AgentsWithNoCommandLineAreNotOffered()
    {
        Assert.Null(A("antigravity").Cli);
        Assert.DoesNotContain(Launcher.LaunchableAgents(Anywhere), a => a.Id == "antigravity");
        Assert.Empty(Launcher.LaunchableAgents(_ => null));
    }

    [Fact]
    public void AnAgentWithoutAPromptArgumentStillOpens()
    {
        Assert.Equal(new[] { "C:\\agents\\copilot.exe" }, Launcher.Argv(new Launcher.Task(A("copilot"), "C:\\t", "do the thing"), Anywhere));
        Assert.Equal(new[] { "C:\\agents\\claude.exe", "do the thing" }, Launcher.Argv(new Launcher.Task(A("claude"), "C:\\t", "do the thing"), Anywhere));
        Assert.Equal(new[] { "C:\\agents\\claude.exe" }, Launcher.Argv(new Launcher.Task(A("claude"), "C:\\t", "   "), Anywhere));
        Assert.Null(Launcher.Argv(new Launcher.Task(A("claude"), "C:\\t", "x"), _ => null));
    }

    [Fact]
    public void APromptThatLooksLikeAnOptionStaysAPrompt() =>
        Assert.Equal(new[] { "C:\\agents\\claude.exe", " --dangerously-skip-permissions" },
                     Launcher.Argv(new Launcher.Task(A("claude"), "C:\\t", "--dangerously-skip-permissions"), Anywhere));

    // MARK: - Resolving the tool

    [Fact]
    public void ToolsAreFoundInTheUsualPlacesAnExeBeforeAShim()
    {
        var env = new Dictionary<string, string?>
        {
            ["USERPROFILE"] = "C:\\Users\\me", ["APPDATA"] = "C:\\Users\\me\\AppData\\Roaming",
            ["Path"] = "relative\\bin;C:\\Tools;\"C:\\Quoted Dir\"",
        };
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "C:\\Users\\me\\.local\\bin\\claude.exe", "C:\\Users\\me\\AppData\\Roaming\\npm\\codex.cmd",
            "C:\\Users\\me\\AppData\\Roaming\\npm\\codex.ps1", "C:\\Tools\\gemini.exe", "C:\\Tools\\gemini.cmd",
            "relative\\bin\\qwen.exe", "C:\\Quoted Dir\\opencode.exe", "C:\\Tools\\copilot.ps1",
        };
        string? R(string cli) => Launcher.Resolve(cli, env, files.Contains);
        Assert.Equal("C:\\Users\\me\\.local\\bin\\claude.exe", R("claude"));
        Assert.Equal("C:\\Users\\me\\AppData\\Roaming\\npm\\codex.cmd", R("codex"));
        Assert.Equal("C:\\Tools\\gemini.exe", R("gemini"));
        Assert.Equal("C:\\Quoted Dir\\opencode.exe", R("opencode"));
        // A relative PATH entry is the current directory's, and a script host is not a tool.
        Assert.Null(R("qwen"));
        Assert.Null(R("copilot"));
        Assert.Null(R("..\\evil"));
        Assert.Null(R("definitely-not-a-real-agent-cli"));
    }

    // MARK: - Recent projects

    [Fact]
    public void RecentProjectsAreDedupedNewestFirstAndStillOnDisk()
    {
        var exists = new HashSet<string> { "C:\\work\\a", "C:\\work\\b" };
        var rows = new[]
        {
            new Launcher.HistoryRecord("Old", "C:\\work\\a", 100),
            new Launcher.HistoryRecord("Same", "C:\\work\\a", 200),
            new Launcher.HistoryRecord("Gone", "C:\\work\\gone", 300),
            new Launcher.HistoryRecord("", "C:\\work\\b", 50),
        };
        var running = new[] { S.Make("s", SessionState.Tool) with { Project = "", Cwd = "" } };
        var outp = Launcher.RecentProjects(running, rows, exists.Contains);
        Assert.Equal(new[] { ("Same", "C:\\work\\a"), ("b", "C:\\work\\b") }, outp);
    }

    [Fact]
    public void RunningSessionsComeFirstAndTheListIsCapped()
    {
        var running = new[] { S.Make("s", SessionState.Tool) with { Project = "live", Cwd = "C:\\live" } };
        var rows = Enumerable.Range(0, 10).Select(i => new Launcher.HistoryRecord($"p{i}", $"C:\\p{i}", i));
        var outp = Launcher.RecentProjects(running, rows, _ => true);
        Assert.Equal(6, outp.Count);
        Assert.Equal("live", outp[0].Project);
        Assert.Equal("p9", outp[1].Project);
    }

    /// Only http(s) and the vendors' own schemes open from a row.
    [Fact]
    public void ARowOpensOnlyTheSchemesOnTheList()
    {
        foreach (var ok in new[] { "https://app.devin.ai/s/1", "cursor://anysphere.cursor-deeplink/x", "ssh://box" })
            Assert.True(AgentActions.OpenableCloudUrl(ok), ok);
        foreach (var bad in new[] { "file:///C:/Windows", "ms-settings:privacy", "agentbar://focus", "vbscript:x", "ftp://h", "search-ms:query=x" })
            Assert.False(AgentActions.OpenableCloudUrl(bad), bad);
    }
}

/// The launcher panel: filled in by a link, never started by one.
public class LauncherPanelTests
{
    private static List<(string, string)> Projects() => new() { ("web", "C:\\web"), ("api", "C:\\api") };
    private static List<Agent> Agents() => new() { Agent.ById("claude"), Agent.ById("codex"), Agent.ById("copilot") };

    [Fact]
    public void APlainShowStartsOnOneReturn()
    {
        var p = new LauncherPanelState();
        Assert.Equal("", p.Show(null, null, false, Projects(), Agents(), 100));
        Assert.True(p.Return(100.1));
        Assert.Equal(new Launcher.Task(Agent.ById("claude"), "C:\\web", "go"), p.Task("go"));
    }

    /// A page can say "press Enter to continue". For a link the first Return only arms the
    /// panel, and not before it has been on screen for a second.
    [Fact]
    public void ALinkFilledPanelNeedsTwoDeliberateReturns()
    {
        var p = new LauncherPanelState();
        Assert.Equal("fix it", p.Show(new URLCommands.Prefill("C:\\api", "codex", "fix it"), null, false, Projects(), Agents(), 100));
        Assert.Equal(1, p.ChosenProject);
        Assert.Equal(1, p.ChosenAgent);
        Assert.StartsWith("From a link — read it, then Enter twice", p.Hint());
        Assert.False(p.Return(100.5)); // already on its way when the panel appeared
        Assert.False(p.Return(100.9));
        Assert.False(p.Return(101.5)); // arms
        Assert.StartsWith("From a link · ", p.Hint());
        Assert.True(p.Return(101.6));
    }

    [Fact]
    public void EditingALinkPromptMakesItYours()
    {
        var p = new LauncherPanelState();
        p.Show(new URLCommands.Prefill(Prompt: "x"), null, false, Projects(), Agents(), 100);
        p.TextEdited();
        Assert.True(p.Return(100.1));
    }

    [Fact]
    public void AHandoffIsAClickSoOneReturnStartsIt()
    {
        var p = new LauncherPanelState();
        p.Show(new URLCommands.Prefill("C:\\web", "codex", "carry on"), "Claude", false, Projects(), Agents(), 100);
        Assert.StartsWith("Carrying on from Claude — read it first", p.Hint());
        Assert.True(p.Return(100.1));
    }

    /// A link arriving while something is typed must not replace what the person wrote;
    /// and reopening a link-filled panel from the hotkey does not make its prompt theirs.
    [Fact]
    public void TypedTextIsKeptAndKeepsWhatItIs()
    {
        var p = new LauncherPanelState();
        p.Show(new URLCommands.Prefill(Prompt: "from a page"), null, false, Projects(), Agents(), 100);
        Assert.Null(p.Show(null, null, true, Projects(), Agents(), 200));
        Assert.True(p.FromLink);
        Assert.False(p.Return(200.1));
        Assert.Null(p.Show(new URLCommands.Prefill(Prompt: "another"), null, true, Projects(), Agents(), 300));
    }

    [Fact]
    public void AnUnknownDirectoryJoinsTheProjectsAtTheFront()
    {
        var p = new LauncherPanelState();
        var many = Enumerable.Range(0, 6).Select(i => ($"p{i}", $"C:\\p{i}")).ToList();
        p.Show(new URLCommands.Prefill("C:\\Users\\me\\new"), null, false, many, Agents(), 1);
        Assert.Equal(("new", "C:\\Users\\me\\new"), p.Projects[0]);
        Assert.Equal(6, p.Projects.Count);
        Assert.Equal(0, p.ChosenProject);
    }

    [Fact]
    public void AnAgentThatIsNotInstalledIsDroppedAndTheFirstStaysChosen()
    {
        var p = new LauncherPanelState();
        p.Show(new URLCommands.Prefill(Agent: "devin"), null, false, Projects(), Agents(), 1);
        Assert.Equal(0, p.ChosenAgent);
    }

    [Fact]
    public void TheKeysWalkThePillsAndTheHintSaysWhatReturnDoes()
    {
        var p = new LauncherPanelState();
        p.Show(null, null, false, Projects(), Agents(), 1);
        p.StepProject(-1);
        Assert.Equal(1, p.ChosenProject);
        p.StepAgent(2);
        Assert.Equal(2, p.ChosenAgent);
        Assert.Contains($"Enter opens {Agent.ById("copilot").Name} in api", p.Hint());
        Assert.Contains("takes no prompt on the command line", p.Hint());
        Assert.EndsWith("↑↓ project · Tab agent · Esc closes", p.Hint());
        var empty = new LauncherPanelState();
        empty.Show(null, null, false, new(), Agents(), 1);
        Assert.Equal("Nothing to start in yet · Esc closes", empty.Hint());
        Assert.Null(empty.Task("x"));
    }

    [Fact]
    public void OnlyTheOutcomesThatAreNotAStartAreSaid()
    {
        Assert.Null(LauncherPanelState.Report(Launcher.Outcome.Started));
        Assert.Contains("Ctrl+V", LauncherPanelState.Report(Launcher.Outcome.Copied)!.Value.Body);
        Assert.NotNull(LauncherPanelState.Report(Launcher.Outcome.NoCli));
    }
}
