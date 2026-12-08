using System.Text.Json.Nodes;
using AgentBar.Core.Wiring;

namespace AgentBar.Core.Tests.Wiring;

/// The two silent failures that motivated `agentbar doctor`, both of which came down
/// to a node path written into a config that outlives the next node upgrade — and the
/// whole-agent wiring and unwiring, in a home of our own.
public class HookInstallerTests
{
    private const string Script = "/Users/x/.agentbar/hooks/codex/notify.js";

    private static int Count(string s, string needle) => s.Split(needle).Length - 1;

    // MARK: - The hooks block, which is the real Codex integration

    [Fact]
    public void CodexHooksBlockCarriesEveryEventAndItsOwnTimeout()
    {
        var plan = HookInstaller.CodexHooksPlan("model = \"o3\"\n", "/opt/homebrew/bin/node", "/h");
        Assert.Equal(HookInstaller.CodexPlanKind.Write, plan.Kind);
        Assert.False(plan.Repaired);
        var next = plan.Text!;
        Assert.StartsWith("model = \"o3\"\n", next);
        foreach (var e in HookInstaller.CodexEvents) Assert.Contains($"[[hooks.{e.EventName}]]", next);
        // The blocking one outlasts permission.js's own 600s wait, so the hook gives
        // up first and falls through to Codex's prompt rather than being killed.
        Assert.Contains("command = \"\\\"/opt/homebrew/bin/node\\\" \\\"/h/codex/hook.js\\\" permission.js\"\ntimeout = 630", next);
        // Codex clamps SessionEnd to 3s; asking for more earns a warning every session.
        Assert.Contains("\"/h/codex/hook.js\\\" lifecycle.js end\"\ntimeout = 3", next);
        Assert.Contains("statusMessage = \"Waiting for you in AgentBar\"", next);
    }

    /// Windows paths go in with forward slashes, so the TOML basic string holds no
    /// backslash escapes at all, and the profile's space stays inside the quotes.
    [Fact]
    public void CodexHooksBlockWritesWindowsPathsForward()
    {
        var plan = HookInstaller.CodexHooksPlan("", @"C:\Program Files\nodejs\node.exe", @"C:\Users\Jane Doe\.agentbar\hooks");
        var next = plan.Text!;
        Assert.Contains("command = \"\\\"C:/Program Files/nodejs/node.exe\\\" \\\"C:/Users/Jane Doe/.agentbar/hooks/codex/hook.js\\\" permission.js\"", next);
        Assert.DoesNotContain("\\\\", next);
        // …and reads back as wired, word for word.
        var notify = "notify = [\"C:/Program Files/nodejs/node.exe\", \"C:/Users/Jane Doe/.agentbar/hooks/codex/notify.js\"]\n\n";
        Assert.Equal(HookWiring.VerdictStatus.Ok, HookWiring.VerdictFor("codex", notify + next)!.Status);
    }

    [Fact]
    public void CodexHooksBlockIsIdempotent()
    {
        var once = HookInstaller.CodexHooksPlan("model = \"o3\"\n", "/n", "/h").Text!;
        Assert.Equal(HookInstaller.CodexPlan.Unchanged, HookInstaller.CodexHooksPlan(once, "/n", "/h"));
    }

    /// A node that moved rewrites the block where it stands, rather than appending a
    /// second one — the same repair the notify line gets, for the same reason.
    [Fact]
    public void CodexHooksBlockIsReplacedInPlaceNotAppended()
    {
        var old = HookInstaller.CodexHooksPlan("model = \"o3\"\n", "/old/node", "/h").Text!;
        var trailing = old + "\n[profiles.mine]\nmodel = \"o4\"\n";
        var plan = HookInstaller.CodexHooksPlan(trailing, "/new/node", "/h");
        Assert.Equal(HookInstaller.CodexPlanKind.Write, plan.Kind);
        Assert.True(plan.Repaired);
        Assert.DoesNotContain("/old/node", plan.Text);
        Assert.Equal(1, Count(plan.Text!, HookInstaller.CodexBegin));
        Assert.EndsWith("[profiles.mine]\nmodel = \"o4\"\n", plan.Text);
        Assert.StartsWith("model = \"o3\"\n", plan.Text);
    }

    /// The marker check used to match the path anywhere in the file, so once the hooks
    /// block existed — which carries the same path — a config with no `notify` key was
    /// read as "already wired" and notify was never installed at all.
    [Fact]
    public void TheHooksBlockDoesNotHideAMissingNotify()
    {
        var withHooks = HookInstaller.CodexHooksPlan("model = \"o3\"\n", "/n", "/h").Text!;
        Assert.DoesNotContain("/.agentbar/hooks/codex/", withHooks); // dir is /h here
        var real = withHooks.Replace("/h/codex/", "/u/.agentbar/hooks/codex/");
        var plan = HookInstaller.CodexPlanFor(real, "/n", "/u/.agentbar/hooks/codex/notify.js", _ => true);
        Assert.Equal(HookInstaller.CodexPlanKind.Write, plan.Kind);
        Assert.False(plan.Repaired);
        Assert.Contains("notify = [\"/n\", \"/u/.agentbar/hooks/codex/notify.js\"]", plan.Text);
    }

    [Fact]
    public void CodexRepairsAnInterpreterThatHasMoved()
    {
        var stale = $"model = \"o3\"\nnotify = [\"/Users/x/.nvm/versions/node/v20.11.0/bin/node\", \"{Script}\"]\n";
        var plan = HookInstaller.CodexPlanFor(stale, "/opt/homebrew/bin/node", Script, _ => false);
        Assert.Equal(HookInstaller.CodexPlanKind.Write, plan.Kind);
        Assert.True(plan.Repaired);
        Assert.Contains("notify = [\"/opt/homebrew/bin/node\"", plan.Text);
        Assert.DoesNotContain("v20.11.0", plan.Text);
        // Codex accepts exactly one notify key, and the rest of the file is the user's.
        Assert.Equal(1, Count(plan.Text!, "notify = ["));
        Assert.StartsWith("model = \"o3\"\n", plan.Text);
    }

    /// The first Windows build wrote a literal-string notify with backslashes. It is
    /// still ours: repaired when its node is gone, never answered with a second key.
    [Fact]
    public void CodexRecognisesTheFirstWindowsBuildsNotify()
    {
        var old = "notify = ['C:\\nvm\\v20.1.0\\node.exe', 'C:\\Users\\x\\.agentbar\\hooks\\codex\\notify.js']\n";
        var plan = HookInstaller.CodexPlanFor(old, "C:/Program Files/nodejs/node.exe", "C:/Users/x/.agentbar/hooks/codex/notify.js", _ => false);
        Assert.Equal(HookInstaller.CodexPlanKind.Write, plan.Kind);
        Assert.True(plan.Repaired);
        Assert.Equal("notify = [\"C:/Program Files/nodejs/node.exe\", \"C:/Users/x/.agentbar/hooks/codex/notify.js\"]\n", plan.Text);
        Assert.Equal(HookInstaller.CodexPlan.Unchanged,
                     HookInstaller.CodexPlanFor(old, "C:/n.exe", "C:/s.js", _ => true));
    }

    /// The other half: a working interpreter must not be rewritten on every launch.
    [Fact]
    public void CodexLeavesAWorkingInterpreterAlone()
    {
        var fine = $"notify = [\"/opt/homebrew/bin/node\", \"{Script}\"]\n";
        Assert.Equal(HookInstaller.CodexPlan.Unchanged, HookInstaller.CodexPlanFor(fine, "/usr/local/bin/node", Script, _ => true));
    }

    [Fact]
    public void CodexAppendsToAConfigThatHasNoNotifyYet()
    {
        var plan = HookInstaller.CodexPlanFor("model = \"o3\"", "/opt/homebrew/bin/node", Script, _ => true);
        Assert.Equal(HookInstaller.CodexPlanKind.Write, plan.Kind);
        Assert.False(plan.Repaired);
        // The file had no trailing newline; appending to it must not join two keys.
        Assert.Equal($"model = \"o3\"\nnotify = [\"/opt/homebrew/bin/node\", \"{Script}\"]\n", plan.Text);
    }

    /// Someone else's notify hook stays theirs even when ours is dead.
    [Fact]
    public void CodexRefusesToTakeOverAForeignNotify() =>
        Assert.Equal(HookInstaller.CodexPlan.ForeignNotify,
                     HookInstaller.CodexPlanFor("notify = [\"/usr/bin/say\", \"done\"]\n", "/opt/homebrew/bin/node", Script, _ => false));

    /// …on any line, not only the first.
    [Fact]
    public void AForeignNotifyOnALaterLineIsStillForeign() =>
        Assert.Equal(HookInstaller.CodexPlan.ForeignNotify,
                     HookInstaller.CodexPlanFor("model = \"o3\"\nnotify = [\"/usr/bin/say\", \"done\"]\n", "/opt/homebrew/bin/node", Script, _ => true));

    /// A bare key written after a `[table]` header belongs to that table.
    [Fact]
    public void NotifyGoesAboveTheFirstTable()
    {
        var config = "model = \"o3\"\n\n[mcp_servers.github]\ncommand = \"gh\"\n";
        var next = HookInstaller.CodexPlanFor(config, "/n", Script, _ => true).Text!;
        Assert.True(next.IndexOf("notify = [", StringComparison.Ordinal) < next.IndexOf("[mcp_servers.github]", StringComparison.Ordinal));
        Assert.EndsWith("[mcp_servers.github]\ncommand = \"gh\"\n", next);
    }

    /// The same with Windows line ends: a header followed by CRLF is still a header.
    [Fact]
    public void NotifyGoesAboveTheFirstTableInACrlfFile()
    {
        var config = "model = \"o3\"\r\n\r\n[mcp_servers.github]\r\ncommand = \"gh\"\r\n";
        var next = HookInstaller.CodexPlanFor(config, "/n", Script, _ => true).Text!;
        Assert.True(next.IndexOf("notify = [", StringComparison.Ordinal) < next.IndexOf("[mcp_servers.github]", StringComparison.Ordinal));
    }

    /// …and one an older release already put below a table is moved up, once.
    [Fact]
    public void ANotifyStrandedInATableIsMovedToTheTop()
    {
        var ours = $"notify = [\"/n\", \"{Script}\"]";
        var stranded = $"model = \"o3\"\n[mcp_servers.github]\ncommand = \"gh\"\n{ours}\n";
        var plan = HookInstaller.CodexPlanFor(stranded, "/n", Script, _ => true);
        Assert.True(plan.Repaired);
        Assert.Equal($"model = \"o3\"\n{ours}\n[mcp_servers.github]\ncommand = \"gh\"\n", plan.Text);
        Assert.Equal(HookInstaller.CodexPlan.Unchanged, HookInstaller.CodexPlanFor(plan.Text!, "/n", Script, _ => true));
    }

    /// Our marker in a shape the line pattern can't read must fall through to "leave
    /// it", never to "append a second key".
    [Fact]
    public void CodexDoesNotAppendWhenTheMarkerIsThereInAnUnreadableShape()
    {
        var odd = "# wired by agentbar: /Users/x/.agentbar/hooks/codex/notify.js\n";
        Assert.Equal(HookInstaller.CodexPlan.Unchanged, HookInstaller.CodexPlanFor(odd, "/opt/homebrew/bin/node", Script, _ => false));
    }

    // MARK: - FirstQuoted

    [Theory]
    [InlineData("notify = [\"/usr/bin/node\", \"/x/notify.js\"]", "/usr/bin/node")]
    [InlineData("notify = [\"\", \"/x\"]", "")]
    [InlineData("notify = ['C:\\n\\node.exe', 'x']", "C:\\n\\node.exe")]
    public void FirstQuotedReadsTheInterpreter(string line, string want) => Assert.Equal(want, HookInstaller.FirstQuoted(line));

    [Theory]
    [InlineData("notify = []")]
    [InlineData("")]
    [InlineData("no quotes here")]
    [InlineData("\"unterminated")]
    public void FirstQuotedIsNullWithoutAClosedPair(string line) => Assert.Null(HookInstaller.FirstQuoted(line));

    // MARK: - Node paths

    /// A path that does not resolve comes back untouched: a machine with only a pinned
    /// node has no stable alias, and inventing one would write a path that isn't there.
    [Fact]
    public void AnUnresolvablePathIsReturnedUnchanged() =>
        Assert.Equal("/nope/not/a/node", HookInstaller.StableNodeAlias("/nope/not/a/node", new[] { "/also/nope" }));

    /// The actual fix: a version-pinned path that names the same binary as a stable
    /// alias comes back as the alias. Built from files in a temporary folder: a
    /// "stable" node, and a link standing in for nvm's version folder.
    [Fact]
    public void AVersionPinnedPathIsSwappedForItsStableAlias()
    {
        using var dir = new TempHome("agentbar-node");
        dir.Put("stable/node.exe", "binary");
        var stable = dir.At("stable/node.exe");
        Directory.CreateDirectory(dir.At("v20.11.0"));
        var pinned = dir.At("v20.11.0/node.exe");
        try { File.CreateSymbolicLink(pinned, stable); }
        catch (IOException) { return; }            // no right to make links here
        catch (UnauthorizedAccessException) { return; }

        var resolved = HookInstaller.StableNodeAlias(pinned, new[] { dir.At("missing/node.exe"), stable }, _ => true);
        Assert.Equal(stable, resolved);
        // A link to something else is left as it is.
        dir.Put("other/node.exe", "another");
        Assert.Equal(dir.At("other/node.exe"), HookInstaller.StableNodeAlias(dir.At("other/node.exe"), new[] { stable }, _ => true));
    }

    /// nvm-windows' `nodejs` symlink is a *directory* link; the components count.
    [Fact]
    public void ADirectoryLinkIsResolvedLikeRealpath()
    {
        using var dir = new TempHome("agentbar-node");
        dir.Put("nvm/v22.1.0/node.exe", "binary");
        try { Directory.CreateSymbolicLink(dir.At("nodejs"), dir.At("nvm/v22.1.0")); }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }
        Assert.Equal(PathText.RealPath(dir.At("nvm/v22.1.0/node.exe")), PathText.RealPath(dir.At("nodejs/node.exe")));
        Assert.Equal(dir.At("nodejs/node.exe"),
                     HookInstaller.StableNodeAlias(dir.At("nvm/v22.1.0/node.exe"), new[] { dir.At("nodejs/node.exe") }, _ => true));
    }

    /// The order the brief and the comment promise: PATH, then the stable places.
    [Fact]
    public void StableNodePathsComeFromTheEnvironment()
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ProgramFiles"] = "/pf", ["NVM_SYMLINK"] = "/nvm4w/nodejs", ["LOCALAPPDATA"] = "/lad", ["APPDATA"] = "/ad",
        };
        var paths = HookInstaller.StableNodePaths(env).Select(PathText.Forward).ToList();
        Assert.Equal("/pf/nodejs/node.exe", paths[0]);
        Assert.Equal("/nvm4w/nodejs/node.exe", paths[1]);
        Assert.Contains("/lad/Volta/bin/node.exe", paths);
        Assert.Contains("/ad/fnm/aliases/default/node.exe", paths);
        Assert.True(HookInstaller.IsStableNode("/pf/nodejs/node.exe", env));
        Assert.False(HookInstaller.IsStableNode("/ad/nvm/v20.0.0/node.exe", env));
    }

    [Fact]
    public void FindNodePrefersPathThenTheStablePlaces()
    {
        using var dir = new TempHome("agentbar-node");
        dir.Put("pf/nodejs/node.exe", "x");
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["ProgramFiles"] = dir.At("pf"), ["PATH"] = "" };
        Assert.Equal(dir.At("pf/nodejs/node.exe"), HookInstaller.FindNode(env, File.Exists));
        Assert.Null(HookInstaller.FindNode(new Dictionary<string, string>(), File.Exists));
    }

    // MARK: - Commands

    /// The command every JSON config gets: both paths quoted, forward slashes, the
    /// argument after — what the shared fixture's "what the installer writes" holds.
    [Fact]
    public void ACommandQuotesBothPathsWithForwardSlashes()
    {
        var e = HookWiring.Claude.First(x => x.EventName == "Stop");
        Assert.Equal("\"C:/Program Files/nodejs/node.exe\" \"C:/Users/Jane Doe/.agentbar/hooks/claude/update.js\" stop",
                     HookWiring.Command(e, @"C:\Users\Jane Doe\.agentbar\hooks", @"C:\Program Files\nodejs\node.exe"));
        Assert.Equal("\"/h/claude/update.js\" stop", HookWiring.Command(e, "/h", null));
    }

    /// What the first Windows build wrote — backslash paths inside quotes — still
    /// reads as AgentBar's, word for word, so it is stripped and replaced, not doubled.
    [Fact]
    public void BackslashCommandsStillReadAsOurs()
    {
        var words = HookWiring.ShellWords("\"C:\\Program Files\\nodejs\\node.exe\" \"C:\\Users\\x\\.agentbar\\hooks\\claude\\update.js\" stop");
        Assert.Equal(new[] { @"C:\Program Files\nodejs\node.exe", @"C:\Users\x\.agentbar\hooks\claude\update.js", "stop" }, words);
        Assert.True(HookWiring.Matches(words, HookWiring.Claude.First(x => x.EventName == "Stop")));
        Assert.Equal(new[] { "a b", "c\"d", "e" }, HookWiring.ShellWords("'a b' \"c\\\"d\" e"));
    }

    // MARK: - Wiring and unwiring a whole agent, in a home of our own

    /// Wire one agent, then switch it off: the file must come back to exactly what it
    /// was, the user's own entries included, and every record must name the agent.
    private static void RoundTrip(string agent, string file, string before, string marker, Action<TempHome>? setUp = null)
    {
        using var home = new TempHome();
        setUp?.Invoke(home);
        home.Put(file, before);

        var wired = HookInstaller.RunPass(home.Ctx(), preview: false, only: agent);
        Assert.Equal(new[] { agent }, wired.Wired);
        var during = home.Read(file)!;
        Assert.True(Diagnostics.UnescapingSlashes(during).Contains(marker), $"{agent} was not wired");
        // …and wired whole, by the same table Diagnostics reads it with.
        if (HookWiring.Agents.ContainsKey(agent))
            Assert.True(HookWiring.VerdictFor(agent, during)?.Status == HookWiring.VerdictStatus.Ok, $"{agent}: not every event");

        // The preview of switching it off is the diff the sheet shows, tagged.
        var planned = HookInstaller.RunPass(home.Ctx(off: new[] { agent }), preview: true, only: agent).Planned;
        Assert.Single(planned);
        Assert.Equal(agent, planned[0].Agent);
        Assert.Equal(during, home.Read(file));

        var unwired = HookInstaller.RunPass(home.Ctx(off: new[] { agent }), preview: false, only: agent);
        Assert.Empty(unwired.Wired);
        Assert.Equal(before, home.Read(file));
        Assert.All(home.Records(), r => Assert.Equal(agent, r.Agent));
        Assert.Equal(2, home.Records().Count);

        // And again: nothing of ours left means nothing is written.
        HookInstaller.RunPass(home.Ctx(off: new[] { agent }), preview: false, only: agent);
        Assert.Equal(2, home.Records().Count);
    }

    /// A config the installer will not rewrite is a problem the pass reports, not a
    /// success: the Agents switch and Diagnostics' repair both used to say done.
    [Fact]
    public void AConfigLeftUntouchedIsReportedAsAProblem()
    {
        using var home = new TempHome();
        const string broken = "{\"model\": \"x\",}";
        home.Put(".gemini/settings.json", broken);
        var pass = HookInstaller.RunPass(home.Ctx(), preview: false, only: "gemini");
        Assert.Empty(pass.Wired);
        Assert.Single(pass.Problems);
        Assert.Contains("not valid JSON", pass.Problems[0]);
        Assert.Equal(broken, home.Read(".gemini/settings.json"));
    }

    /// A repeated key is a file nobody can say the meaning of; it is left alone too.
    [Fact]
    public void AConfigWithARepeatedKeyIsLeftUntouched()
    {
        using var home = new TempHome();
        const string twice = "{\"a\": 1, \"a\": 2}";
        home.Put(".claude/settings.json", twice);
        var pass = HookInstaller.RunPass(home.Ctx(), preview: false, only: "claude");
        Assert.Contains(pass.Problems, p => p.Contains("not valid JSON"));
        Assert.Equal(twice, home.Read(".claude/settings.json"));
    }

    [Fact]
    public void NoNodeIsReportedAsAProblem()
    {
        using var home = new TempHome();
        home.Dir(".gemini");
        var pass = HookInstaller.RunPass(home.Ctx(node: null), preview: false, only: "gemini");
        Assert.Empty(pass.Wired);
        Assert.Contains("node was not found", pass.Problems.FirstOrDefault() ?? "");
    }

    /// Windows has no shebang to pin, so Cursor's command names node — and with no
    /// node, Cursor is a problem, not a silent `cursor.js` that never starts.
    [Fact]
    public void CursorWithoutNodeIsAProblemOnWindows()
    {
        using var home = new TempHome();
        home.Dir(".cursor");
        var pass = HookInstaller.RunPass(home.Ctx(node: null), preview: false, only: "cursor");
        Assert.Empty(pass.Wired);
        Assert.Contains("node was not found", pass.Problems.FirstOrDefault() ?? "");
        Assert.False(home.Exists(".cursor/hooks.json"));
    }

    [Fact]
    public void ClaudeUnwiresBackToTheUsersOwnSettings() =>
        RoundTrip("claude", ".claude/settings.json", TempHome.Json(new JsonObject
        {
            ["env"] = new JsonObject { ["FOO"] = "1" },
            ["hooks"] = new JsonObject
            {
                ["Stop"] = new JsonArray(new JsonObject
                {
                    ["hooks"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = "say done" }),
                }),
            },
            ["model"] = "opus",
        }), HookInstaller.ClaudeMarker);

    [Fact]
    public void ClaudeWithNoHooksOfItsOwnLosesTheEmptyHooksKey() =>
        RoundTrip("claude", ".claude/settings.json", TempHome.Json(new JsonObject { ["model"] = "opus" }), HookInstaller.ClaudeMarker);

    [Fact]
    public void QwenUnwires() =>
        RoundTrip("qwen", ".qwen/settings.json", TempHome.Json(new JsonObject
        {
            ["hooks"] = new JsonObject
            {
                ["SessionStart"] = new JsonArray(new JsonObject
                {
                    ["hooks"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = "echo hi" }),
                }),
            },
        }), HookInstaller.ClaudeMarker);

    [Fact]
    public void GeminiUnwires() =>
        RoundTrip("gemini", ".gemini/settings.json", TempHome.Json(new JsonObject
        {
            ["hooks"] = new JsonObject
            {
                ["AfterTool"] = new JsonArray(new JsonObject
                {
                    ["hooks"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = "lint" }),
                }),
            },
            ["theme"] = "dark",
        }), HookInstaller.GeminiMarker);

    [Fact]
    public void CursorUnwiresAndKeepsTheUsersFlatRules() =>
        RoundTrip("cursor", ".cursor/hooks.json", TempHome.Json(new JsonObject
        {
            ["version"] = 1,
            ["hooks"] = new JsonObject { ["stop"] = new JsonArray(new JsonObject { ["command"] = "C:/tools/notify-me.exe" }) },
        }), HookInstaller.CursorMarker);

    [Fact]
    public void AntigravityLosesOnlyItsOwnGroup() =>
        RoundTrip("antigravity", ".gemini/antigravity/hooks.json", TempHome.Json(new JsonObject
        {
            ["mine"] = new JsonObject
            {
                ["Stop"] = new JsonArray(new JsonObject
                {
                    ["hooks"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = "beep" }),
                }),
            },
        }), "\"agentbar\"");

    [Fact]
    public void CodexUnwiresTheBlockAndItsOwnNotify() =>
        RoundTrip("codex", ".codex/config.toml", "model = \"o3\"\n\n[mcp_servers.github]\ncommand = \"gh\"\n", "/.agentbar/hooks/codex/");

    /// Somebody else's notify was never ours to take, so it is not ours to remove.
    [Fact]
    public void CodexUnwiringLeavesAForeignNotifyAlone() =>
        RoundTrip("codex", ".codex/config.toml", "notify = [\"/usr/bin/say\", \"done\"]\nmodel = \"o3\"\n", HookInstaller.CodexBegin);

    [Fact]
    public void CodexUnwiredIsTheInverseOfBothPlans()
    {
        foreach (var original in new[] { "", "model = \"o3\"\n", "model = \"o3\"\n\n", "a = 1\n[t]\nb = 2\n" })
        {
            var text = original;
            var notify = HookInstaller.CodexPlanFor(text, "/n", "/u/.agentbar/hooks/codex/notify.js", _ => true);
            if (notify.Kind == HookInstaller.CodexPlanKind.Write) text = notify.Text!;
            var hooks = HookInstaller.CodexHooksPlan(text, "/n", "/u/.agentbar/hooks");
            if (hooks.Kind == HookInstaller.CodexPlanKind.Write) text = hooks.Text!;
            Assert.NotEqual(original, text);
            Assert.Equal(original, HookInstaller.CodexUnwired(text));
        }
        // Our marker in a shape the notify pattern cannot read stays, as CodexPlanFor leaves it.
        const string odd = "# wired by agentbar: /u/.agentbar/hooks/codex/notify.js\n";
        Assert.Equal(odd, HookInstaller.CodexUnwired(odd));
    }

    /// Copilot loads every *.json in its hooks dir; ours is a file of its own, so
    /// switching it off deletes that file — kept beside itself first — and nothing else.
    [Fact]
    public void CopilotUnwiresByRemovingItsOwnFile()
    {
        using var home = new TempHome();
        home.Put(".copilot/hooks/mine.json", "{\"version\":1}");
        HookInstaller.RunPass(home.Ctx(), preview: false, only: "copilot");
        Assert.True(home.Exists(".copilot/hooks/agentbar.json"));
        // exec + args, never a shell line, and node by its own path.
        var written = JsonText.ParseObject(home.Read(".copilot/hooks/agentbar.json")!)!;
        var start = written["hooks"]!["SessionStart"]![0]!;
        Assert.Equal("/opt/homebrew/bin/node", JsonText.Str(start["exec"]));
        Assert.Null(start["bash"]);

        var planned = HookInstaller.RunPass(home.Ctx(off: new[] { "copilot" }), preview: true, only: "copilot").Planned;
        Assert.Single(planned);
        Assert.True(planned[0].IsRemoval);
        Assert.True(home.Exists(".copilot/hooks/agentbar.json"), "a preview removed");

        HookInstaller.RunPass(home.Ctx(off: new[] { "copilot" }), preview: false, only: "copilot");
        Assert.False(home.Exists(".copilot/hooks/agentbar.json"));
        Assert.Equal("{\"version\":1}", home.Read(".copilot/hooks/mine.json"));
        var removal = home.Records().First();
        Assert.Equal("copilot", removal.Agent);
        Assert.True(removal.IsRemoval);
        Assert.True(File.Exists(removal.Backup));
        // The copy is not a *.json, or Copilot would load our hooks from it.
        Assert.False(removal.Backup!.EndsWith(".json", StringComparison.Ordinal));
    }

    [Fact]
    public void OpenCodeIsPreviewedForItsOwnSwitchAndRemovedWhenOff()
    {
        using var home = new TempHome();
        home.Dir(".config/opencode");
        home.Put(".agentbar/hooks/opencode/agentbar.js", "export default {}\n");

        // A whole-pass preview still leaves the plugin out (it is our release, not the
        // user's settings); the one-agent preview behind the switch shows it.
        Assert.All(HookInstaller.RunPass(home.Ctx(), preview: true).Planned, r => Assert.NotEqual("opencode", r.Agent));
        var shown = HookInstaller.RunPass(home.Ctx(), preview: true, only: "opencode").Planned;
        Assert.Equal(new[] { "opencode" }, shown.Select(r => r.Agent));

        HookInstaller.RunPass(home.Ctx(), preview: false, only: "opencode");
        Assert.Equal("export default {}\n", home.Read(".config/opencode/plugins/agentbar.js"));
        HookInstaller.RunPass(home.Ctx(off: new[] { "opencode" }), preview: false, only: "opencode");
        Assert.False(home.Exists(".config/opencode/plugins/agentbar.js"));
        Assert.Equal("opencode", home.Records().First().Agent);
    }

    /// The whole launch pass, with one agent switched off: that one is not wired — its
    /// file stays byte for byte, hand formatting and all — and the rest are.
    [Fact]
    public void ADisabledAgentIsNotRewiredByTheLaunchPass()
    {
        using var home = new TempHome();
        const string handWritten = "{ \"version\": 1,\n  \"hooks\": {} }\n";
        home.Put(".cursor/hooks.json", handWritten);
        home.Dir(".codex");

        var pass = HookInstaller.RunPass(home.Ctx(off: new[] { "cursor" }), preview: false);
        Assert.Equal(handWritten, home.Read(".cursor/hooks.json"));
        Assert.DoesNotContain("cursor", pass.Wired);
        Assert.Contains("claude", pass.Wired);
        Assert.Contains("codex", pass.Wired);
        Assert.DoesNotContain(home.Records(), r => r.Agent == "cursor");
        Assert.NotEmpty(home.Records());
        Assert.All(home.Records(), r => Assert.NotNull(r.Agent));
    }

    /// Only Claude's config dirs in the temporary home are touched — the environment is
    /// the context's, so a `CLAUDE_CONFIG_DIR` in the shell running this is not.
    [Fact]
    public void ClaudeIsUnwiredInEveryConfigDirItWasWiredInto()
    {
        using var home = new TempHome();
        var other = home.At("elsewhere/claude");
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["CLAUDE_CONFIG_DIR"] = other };
        home.Put(".claude/settings.json", "{}");
        HookInstaller.RunPass(home.Ctx() with { Environment = env }, preview: false, only: "claude");
        Assert.Contains("lifecycle.js", home.Read("elsewhere/claude/settings.json"));
        HookInstaller.RunPass(home.Ctx(off: new[] { "claude" }) with { Environment = env }, preview: false, only: "claude");
        Assert.Equal("{}", home.Read("elsewhere/claude/settings.json"));
        Assert.Equal("{}", home.Read(".claude/settings.json"));
    }

    /// One alias per account: `.claude-work` was wired from a shell that had
    /// CLAUDE_CONFIG_DIR, and the app has none. It must still find that directory, and
    /// still leave alone a `.claude-*` nobody wired.
    [Fact]
    public void AConfigDirWiredFromAShellIsKeptWithoutTheVariable()
    {
        using var home = new TempHome();
        home.Put(".claude/settings.json", "{}");
        home.Put(".claude-work/settings.json",
                 "{\"hooks\":{\"Stop\":[{\"hooks\":[{\"type\":\"command\",\"command\":\"node C:\\\\h\\\\.agentbar\\\\hooks\\\\claude\\\\update.js done\"}]}]}}");
        home.Put(".claude-mine/settings.json", "{}");
        var ctx = home.Ctx();
        Assert.Equal(new[] { ".claude", ".claude-work" }, HookInstaller.ClaudeConfigDirs(ctx).Select(Path.GetFileName));
        HookInstaller.RunPass(ctx, preview: false, only: "claude");
        Assert.Contains("lifecycle.js", home.Read(".claude-work/settings.json"));
        // The backslash-spelled entry of the first Windows build was replaced, not kept beside ours.
        Assert.DoesNotContain("\\\\h\\\\", home.Read(".claude-work/settings.json"));
        Assert.Equal("{}", home.Read(".claude-mine/settings.json"));
    }

    /// Events Claude Code only knows from some version on go in only when this one is
    /// known to be at least that old — and are never called missing without it.
    [Fact]
    public void SinceGatedEventsFollowTheClaudeVersion()
    {
        using var home = new TempHome();
        home.Put(".claude/settings.json", "{}");
        HookInstaller.RunPass(home.Ctx(), preview: false, only: "claude");
        Assert.DoesNotContain("PermissionDenied", home.Read(".claude/settings.json"));
        HookInstaller.RunPass(home.Ctx(claudeVersion: "2.1.100"), preview: false, only: "claude");
        var text = home.Read(".claude/settings.json")!;
        Assert.Contains("PermissionDenied", text);
        Assert.Contains("SubagentStart", text);
        Assert.DoesNotContain("PostToolUseFailure", text);
        Assert.Equal(HookWiring.VerdictStatus.Ok, HookWiring.VerdictFor("claude", text)!.Status);
    }

    // MARK: - Copying

    [Fact]
    public void CopyScriptsReplacesEachAgentFolderWhole()
    {
        using var root = new TempHome("agentbar-copy");
        root.Put("bundle/claude/update.js", "v2");
        root.Put("installed/claude/old.js", "stale");
        root.Put("installed/keep.txt", "mine");
        HookInstaller.CopyScripts(root.At("bundle"), root.At("installed"));
        Assert.Equal("v2", root.Read("installed/claude/update.js"));
        Assert.False(root.Exists("installed/claude/old.js"));
        Assert.Equal("mine", root.Read("installed/keep.txt"));
    }
}
