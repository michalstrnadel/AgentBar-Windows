using System.Text.Json.Nodes;

namespace AgentBar.Core.Wiring;

public static partial class HookInstaller
{
    // MARK: - Claude Code (<configDir>\settings.json)

    private static void InstallClaude(string configDir, Pass pass)
    {
        if (pass.Node is not { } node) { pass.Problem("node was not found, so Claude hooks were not wired"); return; }
        var settings = Path.Combine(configDir, "settings.json");
        pass.CreateDirectory(configDir);

        if (ReadConfig(settings, pass) is not { } root) return;
        var hooks = root["hooks"]?.DeepClone() as JsonObject ?? new JsonObject();

        // Drop earlier AgentBar entries from EVERY event (path match), so events we
        // no longer register (e.g. Notification) don't linger from old installs.
        hooks = StrippingOurs(hooks, ClaudeMarker).Hooks;

        // The events and scripts are `HookWiring.Claude`, the table Diagnostics checks
        // a config against.
        foreach (var e in HookWiring.Claude.Where(e => HookWiring.Wires(e, pass.Ctx.ClaudeVersion)))
        {
            var rules = JsonText.Objects(hooks[e.EventName])?.Select(r => (JsonNode)r.DeepClone()).ToList() ?? new();
            var entry = new JsonObject { ["type"] = "command", ["command"] = HookWiring.Command(e, pass.HooksDir, node) };
            if (e.Timeout is int t) entry["timeout"] = t;
            var rule = new JsonObject { ["hooks"] = new JsonArray(entry) };
            if (e.Matcher) rule["matcher"] = "*";
            rules.Add(rule);
            hooks[e.EventName] = new JsonArray(rules.ToArray());
        }
        root["hooks"] = hooks;
        pass.Write(Bytes(root), settings); // never leave settings.json half-written
        pass.Note("claude");
    }

    // MARK: - Codex (~\.codex\config.toml: the hooks block, and the notify bridge)

    private static void InstallCodex(Pass pass)
    {
        if (pass.Node is not { } node) { pass.Problem("node was not found, so Codex hooks were not wired"); return; }
        var codexDir = Path.Combine(pass.Home, ".codex");
        if (!Directory.Exists(codexDir)) return; // not a Codex user
        var configPath = Path.Combine(codexDir, "config.toml");
        // The same rule `ReadConfig` keeps for the JSON configs: missing is a fresh
        // install, but present-and-unreadable or present-and-not-UTF-8 is not empty.
        // Read as "", it planned a fresh file and replaced the user's whole
        // config.toml with AgentBar's two keys.
        string config;
        try
        {
            if (!File.Exists(configPath)) config = "";
            else if (JsonText.Utf8(File.ReadAllBytes(configPath)) is { } text) config = text;
            else { WiringLog.Write(@"~\.codex\config.toml is not UTF-8 — leaving it untouched"); return; }
        }
        catch (Exception e)
        {
            WiringLog.Write($@"~\.codex\config.toml exists but could not be read ({e.Message}) — leaving it untouched");
            return;
        }
        var script = PathText.Forward(Path.Combine(pass.HooksDir, "codex", "notify.js"));

        // Two independent keys in one file, applied in order. `notify` is the older
        // integration and stays: it is the only thing that reports a Codex session
        // until the human accepts the hooks in Codex's own trust prompt.
        var next = config;
        var plan = CodexPlanFor(next, node, script);
        switch (plan.Kind)
        {
            case CodexPlanKind.ForeignNotify:
                WiringLog.Write(@"~\.codex\config.toml already has a notify hook, not touching it");
                break;
            case CodexPlanKind.Write:
                next = plan.Text!;
                if (plan.Repaired) WiringLog.Write(@"repaired a dead node path in ~\.codex\config.toml");
                break;
        }
        if (CodexHooksPlan(next, node, pass.HooksDir) is { Kind: CodexPlanKind.Write } hooksPlan) next = hooksPlan.Text!;
        // One write for both keys, so a pass that repairs the notify line *and* the
        // block leaves one backup of the file as it was, not one of a halfway state.
        if (next != config) pass.Write(next, configPath);
        pass.Note("codex");
    }

    // MARK: - Cursor (~\.cursor\hooks.json)

    private static void InstallCursor(Pass pass)
    {
        // ~\.cursor also exists for IDE-only users; that's intentional — the same
        // hooks.json drives IDE agent sessions, and the bridge is observe-only.
        var cursorDir = Path.Combine(pass.Home, ".cursor");
        if (!Directory.Exists(cursorDir)) return; // not a Cursor user
        // macOS runs cursor.js through its shebang and pins node into it; Windows has
        // no shebang, so the command names node, and without one nothing is wired.
        if (pass.Node is not { } node) { pass.Problem("node was not found, so Cursor hooks were not wired"); return; }
        var cfg = Path.Combine(cursorDir, "hooks.json");

        if (ReadConfig(cfg, pass) is not { } root) return;
        if (!root.ContainsKey("version")) root["version"] = 1;
        var hooks = root["hooks"]?.DeepClone() as JsonObject ?? new JsonObject();

        // Only observational events: the before* hooks gate permissions and belong
        // to the user, not to a status bridge.
        foreach (var e in HookWiring.Cursor)
        {
            var rules = (JsonText.Objects(hooks[e.EventName]) ?? new())
                .Where(r => !PathText.Mentions(JsonText.Str(r["command"]), CursorMarker))
                .Select(r => (JsonNode)r.DeepClone()).ToList();
            rules.Add(new JsonObject { ["command"] = HookWiring.Command(e, pass.HooksDir, node) });
            hooks[e.EventName] = new JsonArray(rules.ToArray());
        }
        root["hooks"] = hooks;
        pass.Write(Bytes(root), cfg);
        pass.Note("cursor");
    }

    // MARK: - Antigravity (~\.gemini\antigravity{,-cli}\hooks.json)

    /// Antigravity 2.x (desktop app and `agy` CLI) reads hooks.json from its own
    /// customization dir. Top level is named rule groups; we own exactly one key
    /// ("agentbar") and never touch the rest. On Windows the command names node.
    private static void InstallAntigravity(Pass pass)
    {
        var dirs = AntigravityDirs(pass);
        if (dirs.Count == 0) return; // not an Antigravity user
        if (pass.Node is not { } node) { pass.Problem("node was not found, so Antigravity hooks were not wired"); return; }

        // Observational events only. PreToolUse is not decision-free: agy is
        // fail-closed on it, so antigravity.js prints `{"decision":"allow"}` first
        // (see that script and scripts/hooks/antigravity/README.md).
        // The stdin payload carries no event name, so it rides along as an argument.
        var group = new JsonObject();
        foreach (var e in HookWiring.Antigravity)
        {
            var entry = new JsonObject { ["type"] = "command", ["command"] = HookWiring.Command(e, pass.HooksDir, node) };
            if (e.Timeout is int t) entry["timeout"] = t;
            var rule = new JsonObject { ["hooks"] = new JsonArray(entry) };
            if (e.Matcher) rule["matcher"] = "*";
            group[e.EventName] = new JsonArray(rule);
        }
        foreach (var dir in dirs)
        {
            var cfg = Path.Combine(dir, "hooks.json");
            if (ReadConfig(cfg, pass) is not { } root) continue;
            root["agentbar"] = group.DeepClone();
            pass.Write(Bytes(root), cfg);
            pass.Note("antigravity");
        }
    }

    // MARK: - Qwen Code (~\.qwen\settings.json)

    /// Qwen Code speaks Claude-style hooks (same event names, same stdin JSON), so
    /// the claude/ scripts serve it as-is — AGENTBAR_AGENT names the rows.
    /// Observational events only: its PermissionRequest decision contract is
    /// unverified against permission.js, and a blocking hook must never be wired on
    /// faith. Timeouts here are milliseconds (Qwen), not seconds (Claude).
    private static void InstallQwen(Pass pass)
    {
        if (pass.Node is not { } node) { pass.Problem("node was not found, so Qwen hooks were not wired"); return; }
        var qwenDir = Path.Combine(pass.Home, ".qwen");
        if (!Directory.Exists(qwenDir)) return; // not a Qwen user
        var cfg = Path.Combine(qwenDir, "settings.json");

        if (ReadConfig(cfg, pass) is not { } root) return;
        var hooks = root["hooks"]?.DeepClone() as JsonObject ?? new JsonObject();
        // Drop earlier AgentBar entries from every event before re-adding.
        hooks = StrippingOurs(hooks, ClaudeMarker).Hooks;

        foreach (var e in HookWiring.Qwen)
        {
            var rules = JsonText.Objects(hooks[e.EventName])?.Select(r => (JsonNode)r.DeepClone()).ToList() ?? new();
            var entry = new JsonObject
            {
                ["type"] = "command",
                ["command"] = HookWiring.Command(e, pass.HooksDir, node),
                ["timeout"] = e.Timeout ?? 5000,
                ["env"] = new JsonObject { ["AGENTBAR_AGENT"] = "qwen" },
            };
            var rule = new JsonObject { ["hooks"] = new JsonArray(entry) };
            if (e.Matcher) rule["matcher"] = "*";
            rules.Add(rule);
            hooks[e.EventName] = new JsonArray(rules.ToArray());
        }
        root["hooks"] = hooks;
        pass.Write(Bytes(root), cfg);
        pass.Note("qwen");
    }

    // MARK: - GitHub Copilot CLI (~\.copilot\hooks\agentbar.json)

    /// Copilot CLI hooks come in two spellings, and the PascalCase one delivers the
    /// VS Code/Claude payload shape — so the claude/ scripts serve it unchanged, with
    /// AGENTBAR_AGENT naming the rows.
    ///
    /// `exec` + `args` rather than a `bash` (or `powershell`) line, for a reason that
    /// matters: a shell wrapper would make the hook's parent a shell that exits
    /// immediately, and `pid: process.ppid` is the liveness handle the app prunes
    /// sessions by — every row would vanish on the next refresh.
    ///
    /// `permissionRequest` blocks and decides, which is what remote Allow/Deny needs
    /// (scripts/hooks/copilot/README.md). Not `preToolUse`: those are fail-*closed*
    /// on a crash, so one unhandled exception in a status bridge would silently deny
    /// a user's tool call.
    ///
    /// AgentBar owns the whole file: Copilot loads every `*.json` in the hooks dir,
    /// so our entries live in ours and the user's live in theirs.
    private static void InstallCopilot(Pass pass)
    {
        if (pass.Node is not { } node) { pass.Problem("node was not found, so Copilot hooks were not wired"); return; }
        var copilotDir = CopilotDir(pass);
        if (!Directory.Exists(copilotDir)) return; // not a Copilot user
        var hooksFileDir = Path.Combine(copilotDir, "hooks");
        pass.CreateDirectory(hooksFileDir);

        // The blocking `permissionRequest`'s timeout sits ABOVE the hook's own wait
        // (600s) so the hook is the thing that gives up first and exits silently into
        // the terminal prompt. Copilot's own timeouts fail open (1.0.67+).
        var hooks = new JsonObject();
        foreach (var e in HookWiring.Copilot)
        {
            var args = new JsonArray(PathText.Forward(pass.HooksDir).TrimEnd('/') + "/" + e.Script);
            if (e.Arg is { } arg) args.Add(arg);
            hooks[e.EventName] = new JsonArray(new JsonObject
            {
                ["type"] = "command",
                ["exec"] = PathText.Forward(node),
                ["args"] = args,
                ["timeoutSec"] = e.Timeout ?? 5,
                ["env"] = new JsonObject { ["AGENTBAR_AGENT"] = "copilot" },
            });
        }
        var root = new JsonObject { ["version"] = 1, ["hooks"] = hooks };
        pass.Write(Bytes(root), Path.Combine(hooksFileDir, "agentbar.json"));
        pass.Note("copilot");
    }

    // MARK: - OpenCode (~\.config\opencode\plugins\agentbar.js)

    /// OpenCode loads JS plugins from its config dir; ours observes the event bus and
    /// mirrors it into state files. The copy refreshes with the app version.
    private static void InstallOpenCode(Pass pass)
    {
        var configDir = Path.Combine(pass.Home, ".config", "opencode");
        if (!Directory.Exists(configDir)) return; // not an OpenCode user
        var pluginsDir = Path.Combine(configDir, "plugins");
        pass.CreateDirectory(pluginsDir);
        var src = Path.Combine(pass.HooksDir, "opencode", "agentbar.js");
        var dest = Path.Combine(pluginsDir, "agentbar.js");
        var data = File.ReadAllBytes(src);
        // A preview only reaches here for the one-agent preview (see `Run`), where
        // the plugin appearing is the whole of the answer.
        if (pass.IsPreview) pass.Write(data, dest); else WriteIfChanged(data, dest);
        pass.Note("opencode");
    }

    // MARK: - Gemini CLI (~\.gemini\settings.json)

    private static void InstallGemini(Pass pass)
    {
        if (pass.Node is not { } node) { pass.Problem("node was not found, so Gemini hooks were not wired"); return; }
        var geminiDir = Path.Combine(pass.Home, ".gemini");
        if (!Directory.Exists(geminiDir)) return; // not a Gemini user
        var cfg = Path.Combine(geminiDir, "settings.json");

        if (ReadConfig(cfg, pass) is not { } root) return;
        var hooks = root["hooks"]?.DeepClone() as JsonObject ?? new JsonObject();

        // Gemini groups hooks as [{ hooks: [{type:"command", command}] }].
        bool Ours(JsonObject group) =>
            (JsonText.Objects(group["hooks"]) ?? new()).Any(h => PathText.Mentions(JsonText.Str(h["command"]), GeminiMarker));
        // timeout is in milliseconds (Gemini docs; default 60000) → 5s.
        foreach (var e in HookWiring.Gemini)
        {
            var groups = (JsonText.Objects(hooks[e.EventName]) ?? new()).Where(g => !Ours(g))
                .Select(g => (JsonNode)g.DeepClone()).ToList();
            groups.Add(new JsonObject
            {
                ["hooks"] = new JsonArray(new JsonObject
                {
                    ["type"] = "command",
                    ["command"] = HookWiring.Command(e, pass.HooksDir, node),
                    ["timeout"] = e.Timeout ?? 5000,
                }),
            });
            hooks[e.EventName] = new JsonArray(groups.ToArray());
        }
        root["hooks"] = hooks;
        pass.Write(Bytes(root), cfg);
        pass.Note("gemini");
    }

    // MARK: - Where each agent lives

    private static List<string> AntigravityDirs(Pass pass) =>
        new[] { "antigravity", "antigravity-cli" }
            .Select(n => Path.Combine(pass.Home, ".gemini", n)).Where(Directory.Exists).ToList();

    /// COPILOT_HOME wins when set, exactly as the CLI resolves it.
    private static string CopilotDir(Pass pass) =>
        pass.Ctx.Environment.TryGetValue("COPILOT_HOME", out var v) && !string.IsNullOrEmpty(v)
            ? Path.GetFullPath(PathText.ExpandTilde(v, pass.Home))
            : Path.Combine(pass.Home, ".copilot");

    // MARK: - Unwiring (an agent the user switched off)

    /// What says a hook command is ours, per script directory. Qwen and Copilot run
    /// the claude/ scripts, so they share Claude's. Matched with either slash.
    public const string ClaudeMarker = "/.agentbar/hooks/claude/";
    public const string CursorMarker = "/.agentbar/hooks/cursor/";
    public const string GeminiMarker = "/.agentbar/hooks/gemini/";

    /// `hooks` without every rule that runs one of our scripts, and without any event
    /// that leaves empty. A rule is ours when `marker` is in its own `command`
    /// (Cursor's flat shape) or in any of its nested `hooks[].command` (Claude, Qwen,
    /// Gemini). Values that are not a list of rules are left exactly as they are.
    public static (JsonObject Hooks, bool Removed) StrippingOurs(JsonObject hooks, string marker)
    {
        bool Ours(JsonObject rule)
        {
            if (PathText.Mentions(JsonText.Str(rule["command"]), marker)) return true;
            return (JsonText.Objects(rule["hooks"]) ?? new()).Any(h => PathText.Mentions(JsonText.Str(h["command"]), marker));
        }
        var out_ = (JsonObject)hooks.DeepClone();
        var removed = false;
        foreach (var (eventName, value) in hooks)
        {
            if (JsonText.Objects(value) is not { } rules) continue;
            var left = rules.Where(r => !Ours(r)).ToList();
            if (left.Count == rules.Count) continue;
            removed = true;
            if (left.Count == 0) out_.Remove(eventName);
            else out_[eventName] = JsonText.ArrayOf(left);
        }
        return (out_, removed);
    }

    /// The JSON configs that keep our entries among the user's under `hooks`: our
    /// rules come out, an emptied `hooks` goes, everything else is serialized exactly
    /// the way the installer serializes it. A file holding nothing of ours is not
    /// rewritten at all — unwiring must never reformat a file it had no part in.
    private static void UnwireHooksJson(string path, string marker, Pass pass)
    {
        if (!File.Exists(path) || ReadConfig(path, pass) is not { } root || root["hooks"] is not JsonObject hooks) return;
        var (left, removed) = StrippingOurs(hooks, marker);
        if (!removed) return;
        if (left.Count == 0) root.Remove("hooks"); else root["hooks"] = left;
        pass.Write(Bytes(root), path);
    }

    private static void UnwireClaude(string configDir, Pass pass)
    {
        UnwireHooksJson(Path.Combine(configDir, "settings.json"), ClaudeMarker, pass);
        pass.Unnote("claude");
    }

    // MARK: - The Claude Code mod (<configDir>\settings.json → env.CLAUDE_CODE_PLUGIN_DIRS)

    /// Our mod's directory into one Claude config's plugin list, through the same
    /// backed-up, previewable write as every other setting. Skipped — with a line,
    /// never a half-measure — when that Claude Code is known to be too old, when the
    /// mod was never copied (there would be nothing at the path), when the config dir
    /// does not exist, and when the file or its `env` is not ours to read. Not noted
    /// for the welcome window: that list is agents, and this is not one.
    private static void WireClaudeMod(string configDir, Pass pass)
    {
        if (!ClaudeModWiring.Supports(pass.Ctx.ClaudeVersion))
        {
            WiringLog.Write($"Claude Code {pass.Ctx.ClaudeVersion ?? "?"} predates mods " +
                            $"({ClaudeModWiring.MinimumVersion}) — the Claude Code mod is not wired");
            return;
        }
        var modDir = pass.Ctx.ClaudeModDir;
        if (!Directory.Exists(modDir))
        {
            WiringLog.Write($"{modDir} is missing — the Claude Code mod is not wired");
            return;
        }
        if (!Directory.Exists(configDir)) return;
        var path = Path.Combine(configDir, "settings.json");
        if (ReadConfig(path, pass) is not { } root) return;
        var o = ClaudeModWiring.Wired(root, modDir, pass.Ctx.PluginDirSeparator);
        switch (o.Plan)
        {
            case ClaudeModWiring.Plan.Unchanged: return;
            case ClaudeModWiring.Plan.Refused:
                WiringLog.Write($"{path}: {o.Why} — the Claude Code mod is not wired there");
                return;
            case ClaudeModWiring.Plan.Write:
                pass.Write(Bytes(o.Root), path);
                return;
        }
    }

    private static void UnwireClaudeMod(string configDir, Pass pass)
    {
        var path = Path.Combine(configDir, "settings.json");
        if (!File.Exists(path) || ReadConfig(path, pass) is not { } root) return;
        var o = ClaudeModWiring.Unwired(root, pass.Ctx.PluginDirSeparator);
        if (o.Plan != ClaudeModWiring.Plan.Write) return;
        pass.Write(Bytes(o.Root), path);
    }

    private static void UnwireQwen(Pass pass)
    {
        UnwireHooksJson(Path.Combine(pass.Home, ".qwen", "settings.json"), ClaudeMarker, pass);
        pass.Unnote("qwen");
    }

    private static void UnwireGemini(Pass pass)
    {
        UnwireHooksJson(Path.Combine(pass.Home, ".gemini", "settings.json"), GeminiMarker, pass);
        pass.Unnote("gemini");
    }

    /// `version` stays: the installer adds it only when missing, and Cursor wants it.
    private static void UnwireCursor(Pass pass)
    {
        UnwireHooksJson(Path.Combine(pass.Home, ".cursor", "hooks.json"), CursorMarker, pass);
        pass.Unnote("cursor");
    }

    /// We own exactly one top-level key in each Antigravity hooks.json.
    private static void UnwireAntigravity(Pass pass)
    {
        foreach (var dir in AntigravityDirs(pass))
        {
            var path = Path.Combine(dir, "hooks.json");
            if (!File.Exists(path) || ReadConfig(path, pass) is not { } root || !root.ContainsKey("agentbar")) continue;
            root.Remove("agentbar");
            pass.Write(Bytes(root), path);
        }
        pass.Unnote("antigravity");
    }

    /// The whole file is ours, so the whole file goes — kept beside itself first.
    private static void UnwireCopilot(Pass pass)
    {
        pass.Remove(Path.Combine(CopilotDir(pass), "hooks", "agentbar.json"));
        pass.Unnote("copilot");
    }

    private static void UnwireOpenCode(Pass pass)
    {
        pass.Remove(Path.Combine(pass.Home, ".config", "opencode", "plugins", "agentbar.js"));
        pass.Unnote("opencode");
    }

    /// Same refusals as `InstallCodex`: unreadable or not UTF-8 is left alone.
    private static void UnwireCodex(Pass pass)
    {
        var path = Path.Combine(pass.Home, ".codex", "config.toml");
        byte[] data;
        try { if (!File.Exists(path)) return; data = File.ReadAllBytes(path); }
        catch { return; }
        if (JsonText.Utf8(data) is not { } config)
        {
            WiringLog.Write(@"~\.codex\config.toml is not UTF-8 — leaving it untouched");
            return;
        }
        var next = CodexUnwired(config);
        if (next != config) pass.Write(next, path);
        pass.Unnote("codex");
    }
}
