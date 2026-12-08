using System.Text.Json.Nodes;
using AgentBar.Core.Wiring;
using static AgentBar.Core.Wiring.Diagnostics;

namespace AgentBar.Core.Tests.Wiring;

/// Everything `doctor` reports, driven from a fabricated home so the assertions are
/// about the diagnosis and not about whichever agents this machine happens to have.
/// Checks are asserted by **id**, never by wording — the text is for humans and will
/// change; the ids are the contract `docs/diagnostics.md` and the CLI both hold to.
/// Node is probed as found, so no row depends on this machine's PATH.
public class DiagnosticsTests : IDisposable
{
    private readonly TempHome _home = new("agentbar-doctor");

    public DiagnosticsTests()
    {
        foreach (var d in new[] { "state.d", "requests.d", "answers.d", "hooks" }) _home.Dir(".agentbar/" + d);
        foreach (var d in HookDirs) _home.Dir(".agentbar/hooks/" + d);
    }

    public void Dispose() => _home.Dispose();

    private void Write(string rel, string text) => _home.Put(rel, text);

    /// A fixed "now" well clear of the epoch: the quiet-agent check subtracts a
    /// fortnight from it, and a smaller value would go negative and read as "no
    /// history at all" instead of "silent for a long time".
    private const double Now = 1_800_000_000;

    private static readonly Probes Quiet = new() { NodeProbed = true, Node = "/bin/sh", FreeBytes = 100_000_000_000 };

    private List<Check> All() => Run(_home.Path, Now, Quiet);
    private Check? C(string id) => All().FirstOrDefault(c => c.Id == id);

    // MARK: - The catalogue holds together

    /// Drift between this table and the agents AgentBar wires is the way a diagnostic
    /// goes quietly wrong: it would report a clean bill of health for an integration
    /// it never looked at. (The agent catalogue lives outside Wiring; the ids AgentBar
    /// wires are `HookWiring`'s plus OpenCode's plugin.)
    [Fact]
    public void EveryIntegrationIsAWiredAgent()
    {
        var known = HookWiring.Agents.Keys.Append("opencode").ToHashSet();
        foreach (var i in Integrations.Where(i => !NonAgentIntegrations.Contains(i.Id)))
            Assert.True(known.Contains(i.Id), $"{i.Id} is not an agent AgentBar wires");
        foreach (var id in NonAgentIntegrations)
        {
            Assert.DoesNotContain(id, known);
            Assert.Contains(Integrations, i => i.Id == id);
        }
    }

    // MARK: - The Claude Code mod

    /// Off is where it starts, and off is never a failure or something to repair.
    [Fact]
    public void TheModIsOffAndSkippedUntilSwitchedOn()
    {
        Write(".claude/settings.json", "{}");
        var row = C("agent.claude-mod");
        Assert.Equal(Status.Skipped, row?.Status);
        Assert.Contains("switch it on", row?.Detail);
        Assert.Null(C("agent.claude-mod.wired"));
        Write(".agentbar/wire-enabled", "claude-mod\n");
        Write(".agentbar/wire-disabled", "claude-mod\n");
        Assert.StartsWith(TurnedOff, C("agent.claude-mod")?.Detail);
    }

    [Fact]
    public void SwitchedOnTheModIsCheckedEndToEnd()
    {
        Write(".agentbar/wire-enabled", "claude-mod\n");
        Write(".claude/settings.json", "{}");
        Assert.Equal(Status.Fail, C("agent.claude-mod.copied")?.Status);
        Assert.Equal(Repair.ReinstallHooks, C("agent.claude-mod.copied")?.Repair);
        Assert.Equal(Status.Fail, C("agent.claude-mod.wired")?.Status);
        Assert.Null(C("agent.claude-mod.reported"));

        _home.Dir(".agentbar/mods/claude");
        Write(".claude/settings.json", "{\"env\":{\"CLAUDE_CODE_PLUGIN_DIRS\":\"C:\\\\mine;C:/Users/x/.agentbar/mods/claude\"}}");
        Assert.Equal(Status.Ok, C("agent.claude-mod.copied")?.Status);
        Assert.Equal(Status.Ok, C("agent.claude-mod.wired")?.Status);
        Assert.Equal(Status.Ok, C("agent.claude-mod.reported")?.Status);
    }

    [Fact]
    public void AClaudeCodeTooOldForModsIsTheHeadline()
    {
        Write(".agentbar/wire-enabled", "claude-mod\n");
        Write(".claude/settings.json", "{}");
        _home.Dir(".local/share/claude/versions/2.1.200");
        var row = C("agent.claude-mod.version");
        Assert.Equal(Status.Fail, row?.Status);
        Assert.NotNull(row?.Fix);
        Assert.Null(C("agent.claude-mod.wired"));
    }

    /// Claude Code sessions since the switch, and nothing in mods.d: the shape of a
    /// mod Claude Code never loaded, which every other row passes.
    [Fact]
    public void SessionsWithNoSidecarAreWorthSaying()
    {
        Write(".agentbar/wire-enabled", "claude-mod\n");
        File.SetLastWriteTimeUtc(_home.At(".agentbar/wire-enabled"), DateTimeOffset.FromUnixTimeSeconds((long)Now - 5 * 86_400).UtcDateTime);
        _home.Dir(".agentbar/mods/claude");
        Write(".claude/settings.json", "{\"env\":{\"CLAUDE_CODE_PLUGIN_DIRS\":\"/u/.agentbar/mods/claude\"}}");
        var ended = (long)Now - 86_400;
        Write(".agentbar/history.jsonl",
              $"{{\"agent\":\"claude\",\"sessionId\":\"s1\",\"startedAt\":{ended - 60},\"endedAt\":{ended},\"state\":\"done\"}}\n");
        Assert.Equal(Status.Warn, C("agent.claude-mod.reported")?.Status);

        Write(".agentbar/mods.d/s1.json", "{}");
        File.SetLastWriteTimeUtc(_home.At(".agentbar/mods.d/s1.json"), DateTimeOffset.FromUnixTimeSeconds((long)Now - 3_600).UtcDateTime);
        Assert.Equal(Status.Ok, C("agent.claude-mod.reported")?.Status);
    }

    /// Information, never a failure, whatever is installed.
    [Fact]
    public void PluginsThatCanAnswerAreInformationOnly()
    {
        Write(".claude/settings.json", "{\"enabledPlugins\":{\"holder@m\":true}}");
        Write("p/holder/hooks/hooks.json", "{\"hooks\":{\"PreToolUse\":[{\"matcher\":\"Bash\",\"hooks\":[]}]}}");
        var registry = new JsonObject
        {
            ["version"] = 2,
            ["plugins"] = new JsonObject
            {
                ["holder@m"] = new JsonArray(new JsonObject { ["scope"] = "user", ["installPath"] = _home.At("p/holder"), ["version"] = "1" }),
            },
        };
        Write(".claude/plugins/installed_plugins.json", registry.ToJsonString());
        var row = C("claude.plugins");
        Assert.Equal(Status.Ok, row?.Status);
        Assert.Contains("holder", row?.Detail);
    }

    /// Ids must be unique, or the view renders two rows that look like one bug.
    [Fact]
    public void CheckIdsAreUnique()
    {
        Write(".codex/config.toml", "model = \"o3\"\n");
        Write(".cursor/hooks.json", "{}");
        var ids = All().Select(c => c.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    // MARK: - Directories

    [Fact]
    public void AWritableStateDirectoryPasses() => Assert.Equal(Status.Ok, C("dirs.state.d")?.Status);

    [Fact]
    public void AMissingDirectoryIsAFailureWithSomethingToDo()
    {
        Directory.Delete(_home.At(".agentbar/requests.d"));
        var c = C("dirs.requests.d");
        Assert.Equal(Status.Fail, c?.Status);
        Assert.NotNull(c?.Fix);
    }

    // MARK: - Hook scripts

    [Fact]
    public void MissingHookScriptsAreAFailure()
    {
        Directory.Delete(_home.At(".agentbar/hooks/codex"));
        Assert.Equal(Status.Fail, C("hooks.copied")?.Status);
    }

    /// Windows has no shebang to pin: every command names node, so the row the
    /// macOS app warns on is never anything but skipped here, Cursor or not.
    [Fact]
    public void TheShebangRowIsAlwaysSkipped()
    {
        Assert.Equal(Status.Skipped, C("hooks.shebang")?.Status);
        Write(".cursor/hooks.json", "{}");
        Write(".agentbar/hooks/cursor/cursor.js", "#!/usr/bin/env node\n");
        Assert.Equal(Status.Skipped, C("hooks.shebang")?.Status);
    }

    // MARK: - Agents

    [Fact]
    public void AnAgentYouDoNotHaveIsSkippedRatherThanFailed()
    {
        Assert.Equal(Status.Skipped, C("agent.codex")?.Status);
        Assert.Null(C("agent.codex.wired"));
    }

    /// Switched off in Settings (or in `wire-disabled` by hand): unwired on purpose,
    /// so no failure, no repair button, and no "silent for a fortnight".
    [Fact]
    public void AnAgentYouTurnedOffIsSkippedNotFailed()
    {
        Write(".cursor/hooks.json", "{}");
        Assert.Equal(Status.Fail, C("agent.cursor.wired")?.Status);

        Write(".agentbar/wire-disabled", "# mine\ncursor\n");
        var row = C("agent.cursor");
        Assert.Equal(Status.Skipped, row?.Status);
        Assert.StartsWith(TurnedOff, row?.Detail);
        Assert.Null(row?.Repair);
        Assert.Null(C("agent.cursor.wired"));
        Assert.Null(C("agent.cursor.lastSeen"));
        Assert.All(All(), c => Assert.True(c.Status != Status.Fail || !c.Id.StartsWith("agent.cursor", StringComparison.Ordinal)));
    }

    [Fact]
    public void AnInstalledButUnwiredAgentIsAFailure()
    {
        Write(".codex/config.toml", "model = \"o3\"\n");
        Assert.Equal(Status.Fail, C("agent.codex.wired")?.Status);
    }

    [Fact]
    public void AWiredAgentPasses()
    {
        Write(".codex/config.toml", "notify = [\"/bin/sh\", \"/Users/x/.agentbar/hooks/codex/notify.js\"]\n\n"
              + HookInstaller.CodexHooksBlock("/bin/sh", "/Users/x/.agentbar/hooks") + "\n");
        Assert.Equal(Status.Ok, C("agent.codex.wired")?.Status);
        Assert.Null(C("agent.codex.wired")?.Repair);
    }

    /// The same, as the Windows installer writes it: a drive letter, forward slashes.
    [Fact]
    public void AWindowsWiredCodexPasses()
    {
        Write(".codex/config.toml", "notify = [\"C:/Program Files/nodejs/node.exe\", \"C:/Users/x/.agentbar/hooks/codex/notify.js\"]\r\n\r\n"
              + HookInstaller.CodexHooksBlock("C:/Program Files/nodejs/node.exe", "C:/Users/x/.agentbar/hooks").Replace("\n", "\r\n") + "\r\n");
        Assert.Equal(Status.Ok, C("agent.codex.wired")?.Status);
    }

    /// The notify bridge still reports sessions, so this is not "unwired" — but
    /// without the hooks block nothing can be approved from here, and it says so.
    [Fact]
    public void CodexWithTheNotifyBridgeAloneIsAWarning()
    {
        Write(".codex/config.toml", "notify = [\"/bin/sh\", \"/Users/x/.agentbar/hooks/codex/notify.js\"]\n");
        var row = C("agent.codex.wired");
        Assert.Equal(Status.Warn, row?.Status);
        Assert.Contains("PermissionRequest", row?.Detail);
        Assert.Equal(Repair.ReinstallHooks, row?.Repair);
    }

    // MARK: - Wired event by event

    /// What the installer writes for Claude Code, as `HookWiring` says it.
    private static JsonObject ClaudeHooks()
    {
        var hooks = new JsonObject();
        foreach (var e in HookWiring.Claude)
            hooks[e.EventName] = new JsonArray(new JsonObject
            {
                ["hooks"] = new JsonArray(new JsonObject
                {
                    ["type"] = "command",
                    ["command"] = HookWiring.Command(e, "/Users/x/.agentbar/hooks", "/bin/sh"),
                }),
            });
        return hooks;
    }

    private void WriteClaude(JsonObject hooks) =>
        Write(".claude/settings.json", new JsonObject { ["hooks"] = hooks }.ToJsonString());

    [Fact]
    public void EveryEventPointingAtItsScriptPasses()
    {
        WriteClaude(ClaudeHooks());
        Assert.Equal(Status.Ok, C("agent.claude.wired")?.Status);
        Assert.NotNull(C("agent.claude.lastSeen"));
    }

    /// AgentBar's script under the wrong event used to pass, because the path was
    /// somewhere in the file. Now it is a warning that names both events.
    [Fact]
    public void TheRightScriptUnderTheWrongEventIsAWarning()
    {
        var hooks = ClaudeHooks();
        var stop = hooks["Stop"]!;
        hooks.Remove("Stop");
        hooks["Notification"] = stop;
        WriteClaude(hooks);
        var row = C("agent.claude.wired");
        Assert.Equal(Status.Warn, row?.Status);
        Assert.Contains("Stop", row?.Detail);
        Assert.Contains("Notification", row?.Detail);
        Assert.NotNull(row?.Fix);
        Assert.Equal(Repair.ReinstallHooks, row?.Repair);
        // Partly wired still reports: the events that are there do fire.
        Assert.NotNull(C("agent.claude.lastSeen"));
    }

    /// The path anywhere but in a hook — a note, a copy under some other key — is
    /// not wiring at all.
    [Fact]
    public void ThePathOutsideAnyHookIsNotWired()
    {
        Write(".claude/settings.json", "{\"note\":\"/Users/x/.agentbar/hooks/claude/update.js stop\",\"hooks\":{}}");
        Assert.Equal(Status.Fail, C("agent.claude.wired")?.Status);
    }

    /// Codex runs no hook until a human accepts it, and until then the integration
    /// is inert in the one way that looks exactly like nothing happening.
    [Fact]
    public void CodexHooksAwaitingAcceptanceAreAWarningNotAFailure()
    {
        Write(".codex/config.toml", $"model = \"o3\"\n{HookInstaller.CodexBegin}\n"
              + $"command = \"/x/.agentbar/hooks/codex/hook.js\"\n{HookInstaller.CodexEnd}\n");
        var row = C("codex.hooks");
        Assert.Equal(Status.Warn, row?.Status);
        Assert.NotNull(row?.Fix);
    }

    [Fact]
    public void CodexHooksAcceptedPass()
    {
        var cfg = _home.At(".codex/config.toml");
        Write(".codex/config.toml", $"model = \"o3\"\n{HookInstaller.CodexBegin}\n"
              + $"command = \"/x/.agentbar/hooks/codex/hook.js\"\n{HookInstaller.CodexEnd}\n"
              + $"[hooks.state.\"{cfg.Replace("\\", "\\\\")}:session_start:0:0\"]\ntrusted_hash = \"sha256:x\"\n");
        Assert.Equal(Status.Ok, C("codex.hooks")?.Status);
        Assert.Null(C("codex.hooks")?.Fix);
    }

    /// No block, no row: a Codex user who has never had the hooks written should not
    /// be told about a trust prompt that is not coming.
    [Fact]
    public void CodexWithoutTheBlockHasNoTrustRow()
    {
        Write(".codex/config.toml", "model = \"o3\"\n");
        Assert.Null(C("codex.hooks"));
    }

    /// macOS' `JSONSerialization` escapes forward slashes, so a config written there
    /// (or synced from there) says `\/.agentbar\/hooks\/...`. Searching the raw text
    /// for the plain marker reports a perfectly wired machine as entirely unwired.
    [Fact]
    public void AMarkerWithEscapedSlashesStillCounts()
    {
        var events = HookWiring.Cursor.Select(e => $"\"{e.EventName}\":[{{\"command\":\"\\/Users\\/x\\/.agentbar\\/hooks\\/cursor\\/cursor.js\"}}]");
        var escaped = "{\"hooks\":{" + string.Join(",", events) + "}}";
        Assert.DoesNotContain("/.agentbar/hooks/cursor/", escaped);
        Write(".cursor/hooks.json", escaped);
        Assert.Equal(Status.Ok, C("agent.cursor.wired")?.Status);
    }

    /// And the backslashes the first Windows installer wrote, escaped once more by JSON.
    [Fact]
    public void AMarkerWithBackslashesStillCounts()
    {
        var events = HookWiring.Cursor.Select(e => $"\"{e.EventName}\":[{{\"command\":\"node C:\\\\Users\\\\x\\\\.agentbar\\\\hooks\\\\cursor\\\\cursor.js\"}}]");
        Write(".cursor/hooks.json", "{\"hooks\":{" + string.Join(",", events) + "}}");
        Assert.Equal(Status.Ok, C("agent.cursor.wired")?.Status);
    }

    /// Same escaping, same blindness — a dead interpreter must be found through it.
    [Fact]
    public void ADeadInterpreterIsFoundThroughEscapedSlashes()
    {
        Write(".copilot/hooks/agentbar.json",
              "{\"hooks\":{\"SessionStart\":[{\"exec\":\"\\/nope\\/bin\\/node\",\"args\":[\"\\/Users\\/x\\/.agentbar\\/hooks\\/claude\\/lifecycle.js\"]}]}}");
        // One event of nine: wired, but not whole.
        Assert.Equal(Status.Warn, C("agent.copilot.wired")?.Status);
        Assert.Equal(Status.Fail, C("agent.copilot.interpreter")?.Status);
    }

    /// The exact shape the installer refuses to touch — and says so only in a log,
    /// which is how "Gemini just stopped appearing" happens.
    [Fact]
    public void AConfigThatDoesNotParseIsNamed()
    {
        Write(".gemini/settings.json", "{\"theme\": \"dark\" // mine\n}");
        var c = C("agent.gemini.parseable");
        Assert.Equal(Status.Fail, c?.Status);
        Assert.NotNull(c?.Fix);
    }

    /// This side must agree with the installer standing next to it. On macOS
    /// Foundation accepts a trailing comma, so there it is no failure; the Windows
    /// installer reads JSON strictly and refuses the file, so here it is one.
    [Fact]
    public void ATrailingCommaMatchesWhateverTheInstallerDoes()
    {
        Write(".gemini/settings.json", "{\"theme\":\"dark\",}");
        Assert.Equal(Status.Fail, C("agent.gemini.parseable")?.Status);
    }

    /// The whole reason `doctor` exists: an interpreter that moved.
    [Fact]
    public void AnInterpreterThatIsGoneIsTheHeadline()
    {
        Write(".codex/config.toml",
              "notify = [\"C:/Users/x/AppData/Roaming/nvm/v20.11.0/node.exe\", \"C:/Users/x/.agentbar/hooks/codex/notify.js\"]\n");
        var c = C("agent.codex.interpreter");
        Assert.Equal(Status.Fail, c?.Status);
        Assert.Contains("v20.11.0", c?.Detail);
    }

    [Fact]
    public void ALivingInterpreterRaisesNothing()
    {
        Write(".codex/config.toml", "notify = [\"/bin/sh\", \"/Users/x/.agentbar/hooks/codex/notify.js\"]\n");
        Assert.Null(C("agent.codex.interpreter"));
    }

    /// A shell wrapper makes the hook's parent a shell that exits at once, and that
    /// pid is what prunes dead rows — every Copilot row would vanish on refresh.
    [Fact]
    public void AShellWrappedCopilotHookIsAFailure()
    {
        Write(".copilot/hooks/agentbar.json",
              "{\"version\":1,\"hooks\":{\"SessionStart\":[{\"type\":\"command\",\"bash\":\"node /Users/x/.agentbar/hooks/claude/lifecycle.js\"}]}}");
        Assert.Equal(Status.Fail, C("copilot.exec")?.Status);
    }

    // MARK: - Last seen

    /// The line that tells a broken integration apart from an idle one.
    [Fact]
    public void LastSeenComesFromTheHistoryFile()
    {
        Write(".codex/config.toml", "notify = [\"/bin/sh\", \"/Users/x/.agentbar/hooks/codex/notify.js\"]\n");
        // No record is not a problem: history only starts when AgentBar starts keeping
        // it, so a fresh install is blank everywhere and nothing is wrong.
        Assert.Equal(Status.Ok, C("agent.codex.lastSeen")?.Status);

        var threeDaysAgo = (long)(Now - 3 * 86_400);
        Write(".agentbar/history.jsonl", $"{{\"agent\":\"codex\",\"sessionId\":\"a\",\"state\":\"done\",\"endedAt\":{threeDaysAgo}}}\n");
        var c = C("agent.codex.lastSeen");
        Assert.Equal(Status.Ok, c?.Status);
        Assert.Contains("3 days ago", c?.Detail);
    }

    /// Wired and silent for a fortnight is the shape of a broken integration that
    /// passes every other check: the hooks are in place and simply never fire.
    [Fact]
    public void AnAgentWiredButLongSilentIsWorthSaying()
    {
        Write(".codex/config.toml", "notify = [\"/bin/sh\", \"/Users/x/.agentbar/hooks/codex/notify.js\"]\n");
        var longAgo = (long)(Now - (QuietDays + 3) * 86_400.0);
        Write(".agentbar/history.jsonl", $"{{\"agent\":\"codex\",\"sessionId\":\"a\",\"state\":\"done\",\"endedAt\":{longAgo}}}\n");
        var c = C("agent.codex.lastSeen");
        Assert.Equal(Status.Warn, c?.Status);
        Assert.NotNull(c?.Fix);
    }

    // MARK: - Leftovers

    [Fact]
    public void ARequestPastItsPruningWindowIsAWarningNotAnAlarm()
    {
        Write(".agentbar/requests.d/old.json", "{}");
        File.SetLastWriteTimeUtc(_home.At(".agentbar/requests.d/old.json"), DateTimeOffset.FromUnixTimeSeconds(1_000).UtcDateTime);
        Assert.Equal(Status.Warn, C("orphans")?.Status);
    }

    // MARK: - The report

    [Fact]
    public void TheReportNamesEveryCheckAndItsFix()
    {
        Write(".codex/config.toml", "model = \"o3\"\n");
        var checks = All();
        var text = Report(checks);
        Assert.Contains("agent.codex.wired", text);
        Assert.Contains("fix:", text);
        foreach (var c in checks) Assert.Contains(c.Id, text);
    }

    // MARK: - nodePaths

    [Fact]
    public void NodePathsFindsInterpretersInAnyConfigShape()
    {
        Assert.Equal(new[] { "/opt/homebrew/bin/node" }, NodePaths("notify = [\"/opt/homebrew/bin/node\", \"/x/notify.js\"]"));
        Assert.Equal(new[] { "/usr/local/bin/node" }, NodePaths("{\"exec\":\"/usr/local/bin/node\",\"args\":[\"/x/y.js\"]}"));
        Assert.Equal(new[] { @"C:\Program Files\nodejs\node.exe" },
                     NodePaths("{\"exec\":\"C:\\\\Program Files\\\\nodejs\\\\node.exe\",\"args\":[]}"));
        Assert.Equal(new[] { "C:/Program Files/nodejs/node.exe" },
                     NodePaths("notify = [\"C:/Program Files/nodejs/node.exe\", \"C:/x/notify.js\"]"));
        // A script that merely lives under a directory called node is not the interpreter.
        Assert.Empty(NodePaths("{\"a\":\"/x/node/y.js\"}"));
    }

    // MARK: - The fixes the app can carry out itself

    /// A fix in words is an instruction; a fix with a button is a fix. Only where it
    /// is genuinely AgentBar's to make, though.
    [Fact]
    public void OnlyTheFixesAgentBarCanMakeCarryOne()
    {
        Write(".codex/config.toml", "model = \"o3\"\n");
        Assert.Equal(Repair.ReinstallHooks, C("agent.codex.wired")?.Repair);
        Assert.Null(C("hooks.copied")?.Repair);   // the dirs exist in this fixture
        // A passing check never offers one: there is nothing to do.
        Assert.Equal(Status.Ok, C("dirs.state.d")?.Status);
        Assert.Null(C("dirs.state.d")?.Repair);
    }

    /// A row that does not parse is a session nobody sees; Diagnostics names it.
    [Fact]
    public void UnreadableRowsAreNamed()
    {
        Write("rows/ok.json", "{\"agent\":\"codex\",\"state\":\"thinking\"}");
        Write("rows/torn.json", "{not json");
        Write("rows/w.json.123.tmp", "x");
        var checks = UnreadableRows(_home.At("rows"));
        Assert.Single(checks);
        Assert.StartsWith("torn.json", checks[0].Detail);
        File.Delete(_home.At("rows/torn.json"));
        Assert.Empty(UnreadableRows(_home.At("rows")));
    }

    [Fact]
    public void MakingTheDirectoriesMakesThem()
    {
        var @base = _home.At(".agentbar-fresh");
        Assert.Empty(Apply(Repair.MakeDirectories, @base));
        foreach (var name in new[] { "state.d", "requests.d", "answers.d" })
            Assert.True(Directory.Exists(Path.Combine(@base, name)));
    }

    /// Sweeping uses the same windows the pruning rules do, so the button removes
    /// exactly what a running AgentBar would have removed anyway — and nothing else.
    [Fact]
    public void SweepingTakesTheStaleAndLeavesTheLive()
    {
        Write(".agentbar/requests.d/fresh.json", "");
        Write(".agentbar/requests.d/stale.json", "");
        File.SetLastWriteTimeUtc(_home.At(".agentbar/requests.d/stale.json"), DateTime.UtcNow.AddHours(-1));
        Assert.Empty(Apply(Repair.SweepOrphans, _home.At(".agentbar")));
        Assert.True(File.Exists(_home.At(".agentbar/requests.d/fresh.json")));
        Assert.False(File.Exists(_home.At(".agentbar/requests.d/stale.json")));
    }

    // MARK: - Room on the disk

    [Fact]
    public void ADiskNearlyFullIsNamed()
    {
        Assert.Equal(Status.Fail, DiskCheck(500_000_000).Status);
        Assert.Equal(Status.Warn, DiskCheck(3_000_000_000).Status);
        Assert.Equal(Status.Ok, DiskCheck(50_000_000_000).Status);
    }
}
