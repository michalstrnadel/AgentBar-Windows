using System.Text;
using System.Text.Json.Nodes;
using AgentBar.Core.Home;

namespace AgentBar.Core.Wiring;

/// Idempotent hook installation, re-run on every launch (scripts refresh with the app
/// version; configs are only rewritten when the content actually changes). Copies the
/// bundled hook scripts to `%USERPROFILE%\.agentbar\hooks\` and wires them into each
/// agent's own hook mechanism. Never blocks the UI; failures are logged and retried
/// on next launch. A config write that changes anything first keeps a dated copy of
/// the file beside it and records the diff (`ConfigBackup`); `Preview` answers what
/// the next pass would write, from the same code, without writing it.
///
/// Windows differences from the macOS installer, all in how a hook is started:
/// - Every command names node explicitly, Cursor's and Antigravity's included.
///   Windows has no shebang, so the macOS trick of pinning `#!<node>` into the script
///   has nothing to pin; without node those two are reported as not wired.
/// - Paths in commands are written with forward slashes (`PathText`), quoted.
/// - node is found on PATH, then in `%ProgramFiles%\nodejs`, then through
///   nvm-windows, Volta, fnm and scoop (`FindNode`).
public static partial class HookInstaller
{
    /// Everything a pass reads from the machine, in one place: where home is, the
    /// environment (`CLAUDE_CONFIG_DIR`, `COPILOT_HOME`), the node to write into the
    /// configs, where the change record goes, and the agents the user switched off
    /// (`WiringPrefs`). A test points a whole pass at a temporary home through it and
    /// nothing else.
    public sealed record Context
    {
        public required string Home { get; init; }
        public IReadOnlyDictionary<string, string> Environment { get; init; } = WiringEnvironment.EmptyEnvironment;
        public string? Node { get; init; }
        /// `ConfigBackup`'s record; null keeps none.
        public string? Log { get; init; }
        /// `wire-disabled` as read.
        public IReadOnlySet<string> Disabled { get; init; } = new HashSet<string>();
        /// `wire-enabled` as read: the default-off integrations switched on. A test
        /// that leaves it empty gets them off, exactly like a fresh machine.
        public IReadOnlySet<string> Enabled { get; init; } = new HashSet<string>();
        /// Only a pass over the real machine tells the welcome window what it wired.
        public bool Publishes { get; init; }
        /// The Claude Code installed here, for the mod's version gate and the events
        /// that need one. Null is "could not tell", which does not block the mod.
        public string? ClaudeVersion { get; init; }
        /// `CLAUDE_CODE_PLUGIN_DIRS`'s separator; the platform's unless a test says.
        public char? PluginDirSeparator { get; init; }

        public string HooksDir => Path.Combine(Home, ".agentbar", "hooks");
        /// Where the Claude Code mod is loaded from — the real home's copy, never a
        /// sandbox's: a sandbox wires nothing at all.
        public string ClaudeModDir => Path.Combine(Home, ".agentbar", "mods", "claude");

        /// Whether a pass unwires `id`: switched off, or off by default and never
        /// switched on (`WiringPrefs.EffectiveDisabled`).
        public bool IsOff(string id) => WiringPrefs.EffectiveDisabled(Disabled, Enabled).Contains(id);

        public static Context Live()
        {
            var home = AgentBarHome.RealHome;
            return new Context
            {
                Home = home,
                Environment = WiringEnvironment.ProcessEnvironment(),
                Node = LiveNode.Value,
                Log = ConfigBackup.DefaultLog,
                Disabled = WiringPrefs.Load(home),
                Enabled = WiringPrefs.LoadEnabled(home),
                Publishes = true,
                ClaudeVersion = ClaudeCodeVersion(),
            };
        }
    }

    /// What a pass did: the writes it planned (preview), the agents it wired, and
    /// one sentence per thing it meant to do and did not.
    public sealed record PassResult(IReadOnlyList<ConfigBackup.Record> Planned,
                                    IReadOnlyList<string> Wired,
                                    IReadOnlyList<string> Problems);

    /// Resolved once per launch: the probes are cheap on Windows, but a launch must
    /// write one answer into every config, not several.
    private static readonly Lazy<string?> LiveNode = new(() => FindNode(WiringEnvironment.ProcessEnvironment()));

    /// The interpreter and the scripts, for anything that needs to *run* a hook
    /// rather than install one (the approval self-test).
    public static string? ResolvedNode => LiveNode.Value;
    public static string InstalledHooks => AgentBarHome.PathOf("hooks");

    private static readonly object WiredGate = new();
    private static readonly List<string> WiredList = new();

    /// Agent ids whose hooks this launch actually wired — the tools the user has,
    /// minus any whose config we refused to touch. The welcome window reports it, so
    /// an otherwise invisible side effect becomes something the user can check.
    public static IReadOnlyList<string> Wired
    {
        get { lock (WiredGate) return WiredList.ToList(); }
    }

    /// Raised when a pass finishes, on the pass's own thread: the app marshals to its
    /// UI thread.
    public static event Action? Finished;
    /// Whether a pass has finished this launch. Lets the welcome window tell "still
    /// wiring" from "found nothing to wire".
    public static bool HasFinished { get; private set; }

    /// One run over every integration: either the real one (launch, **Re-install
    /// hooks**), or a preview that works out every config write and makes none.
    ///
    /// The preview exists so "what would AgentBar change?" is answered by the same
    /// code that changes it, not by a second description of it that drifts. Every
    /// per-agent function builds its bytes exactly as before and hands them to
    /// `Write` instead of to disk; only the side effects that are not a config
    /// write — copying the scripts, creating a directory, the "wired" note — are
    /// skipped when previewing.
    private sealed class Pass
    {
        public bool IsPreview { get; }
        public Context Ctx { get; }
        /// One agent's steps only — the Agents switch in Settings, which previews and
        /// then writes exactly what it showed and nothing for anybody else.
        public string? Only { get; }
        /// The agent whose step is running, so every record says whose file it was.
        public string? CurrentAgent { get; set; }
        public List<ConfigBackup.Record> Planned { get; } = new();
        public List<string> Noted { get; } = new();
        /// What this pass meant to do and did not — a step that threw, a config it
        /// refused to rewrite, no node to point the hooks at — as one sentence per
        /// problem, naming the agent. A repair that left any of these behind did not
        /// repair anything, and the button that ran it says so.
        public List<string> Problems { get; } = new();

        public Pass(bool preview, Context ctx, string? only = null)
        {
            IsPreview = preview;
            Ctx = ctx;
            Only = only;
        }

        public string Home => Ctx.Home;
        public string HooksDir => Ctx.HooksDir;
        public string? Node => Ctx.Node;

        public void Problem(string text)
        {
            WiringLog.Write(text);
            Problems.Add(text);
        }

        /// An agent's config: backed up and recorded (`ConfigBackup`) when real,
        /// collected when previewing. A write that changes nothing is neither.
        public void Write(byte[] data, string path)
        {
            if (IsPreview)
            {
                if (ConfigBackup.Preview(data, path, agent: CurrentAgent) is { } p) Planned.Add(p);
                return;
            }
            var r = ConfigBackup.Write(data, path, log: Ctx.Log, agent: CurrentAgent);
            if (r is null) return;
            // The launch that rewrote a file says so where a launch can: one line,
            // naming the copy it kept. The diff itself is in the record.
            WiringLog.Write($"wrote {r.Path}" + (r.Backup is { } b ? $" (the previous version is kept as {b})" : " (new file)"));
        }

        public void Write(string text, string path) => Write(Encoding.UTF8.GetBytes(text), path);

        /// A file AgentBar owns outright, taken away — kept beside itself and
        /// recorded first, the same as a rewrite. Nothing there is nothing to do.
        public void Remove(string path)
        {
            if (IsPreview)
            {
                if (ConfigBackup.PreviewRemoval(path, agent: CurrentAgent) is { } p) Planned.Add(p);
                return;
            }
            var r = ConfigBackup.Remove(path, log: Ctx.Log, agent: CurrentAgent);
            if (r is null) return;
            WiringLog.Write($"removed {r.Path}" + (r.Backup is { } b ? $" (kept as {b})" : ""));
        }

        public void CreateDirectory(string path)
        {
            if (IsPreview) return;
            Directory.CreateDirectory(path);
        }

        public void Note(string agentId)
        {
            if (IsPreview) return;
            if (!Noted.Contains(agentId)) Noted.Add(agentId);
            if (!Ctx.Publishes) return;
            lock (WiredGate) if (!WiredList.Contains(agentId)) WiredList.Add(agentId);
        }

        /// An agent that was just unwired is no longer one the welcome window names.
        public void Unnote(string agentId)
        {
            if (IsPreview) return;
            Noted.Remove(agentId);
            if (!Ctx.Publishes) return;
            lock (WiredGate) WiredList.Remove(agentId);
        }
    }

    /// The launch pass, off the calling thread. `done` runs on the pass's thread
    /// after `Finished` is raised.
    public static Task InstallIfNeeded(Action? done = null) => Task.Run(() =>
    {
        try { InstallNow(); }
        catch (Exception e) { WiringLog.Write($"hook install failed: {e}"); }
        HasFinished = true;
        Finished?.Invoke();
        done?.Invoke();
    });

    /// The launch pass, on the calling thread, returning what it could not do — for
    /// Diagnostics' **Re-install hooks**, which must not call a repair that wrote
    /// nothing a success. Empty means every agent here is wired as asked.
    ///
    /// `bundledHooks` and `bundledMods` default to `hooks` and `mods` beside the exe.
    public static IReadOnlyList<string> InstallNow(string? bundledHooks = null, string? bundledMods = null)
    {
        bundledHooks ??= Path.Combine(AppContext.BaseDirectory, "hooks");
        bundledMods ??= Path.Combine(AppContext.BaseDirectory, "mods");
        if (!Directory.Exists(bundledHooks))
            return new[] { "the app has no hook scripts beside it" };
        // Without the scripts on disk there is nothing worth wiring to.
        if (!Step("copy scripts", () => CopyScripts(bundledHooks, InstalledHooks)))
            return new[] { $"the hook scripts could not be copied to {InstalledHooks}" };
        // The mod is copied whether or not anybody switched it on — it is inert until
        // Claude Code is told where it is — and a failure here costs only the mod.
        Step("copy mods", () => CopyMods(bundledMods, AgentBarHome.PathOf("mods")));
        // A sandbox wires nothing. Its scripts are copied (the self-test runs them),
        // but every agent config it would write is the person's real one, and
        // pointing those at a throwaway folder is the leak `AGENTBAR_HOME` exists to
        // stop.
        if (AgentBarHome.IsSandbox)
        {
            WiringLog.Write($"{AgentBarHome.Variable} is set — not wiring any agent");
            return Array.Empty<string>();
        }
        var pass = new Pass(false, Context.Live());
        Run(pass);
        return pass.Problems;
    }

    /// Every config write the next install pass would make, as diffs, without making
    /// any — for the changes sheet. Empty means a re-install would leave every file
    /// exactly as it is.
    public static Task<IReadOnlyList<ConfigBackup.Record>> Preview() =>
        Task.Run(() => RunPass(Context.Live(), preview: true).Planned);

    /// What switching one agent on (`wired`) or off would write, for that agent
    /// alone — the Agents switch shows this before it does anything.
    public static Task<IReadOnlyList<ConfigBackup.Record>> Preview(string agent, bool wired) => Task.Run(() =>
    {
        var live = Context.Live();
        var disabled = live.Disabled.ToHashSet();
        var enabled = live.Enabled.ToHashSet();
        if (wired) { disabled.Remove(agent); enabled.Add(agent); }
        else { disabled.Add(agent); enabled.Remove(agent); }
        return RunPass(live with { Disabled = disabled, Enabled = enabled }, preview: true, only: agent).Planned;
    });

    /// The switch, confirmed: the choice is saved to `wire-disabled` first — so the
    /// next launch agrees with it even if this pass fails part way — and then that
    /// one agent is wired or unwired, exactly as the preview showed. Sessions already
    /// running keep the hooks they started with. Returns why it did not work, or null.
    public static Task<string?> SetWired(string agent, bool wired)
    {
        if (AgentBarHome.IsSandbox)
            return Task.FromResult<string?>(
                $"This copy runs with {AgentBarHome.Variable} set, so it does not change any agent's settings.");
        return Task.Run<string?>(() =>
        {
            try { WiringPrefs.Set(agent, disabled: !wired, AgentBarHome.RealHome); }
            catch (Exception e) { return e.Message; }
            var problems = RunPass(Context.Live(), preview: false, only: agent).Problems;
            // Switched on and not wired is not success: the switch would sit there
            // saying "on" over an agent that never reports. Off has no such case.
            string? error = wired && problems.Count > 0
                ? "AgentBar could not wire it: " + string.Join("; ", problems) + "."
                : null;
            // …and the saved choice goes back with the switch, so the next launch
            // does not quietly retry what the person was just told did not work.
            if (error is not null)
            {
                try { WiringPrefs.Set(agent, disabled: true, AgentBarHome.RealHome); } catch { /* reported already */ }
            }
            Finished?.Invoke();
            return error;
        });
    }

    /// One pass over `ctx` — the entry point the tests drive with a temporary home.
    /// The script copy is not part of it; that is `InstallNow`'s alone.
    public static PassResult RunPass(Context ctx, bool preview, string? only = null)
    {
        var pass = new Pass(preview, ctx, only);
        Run(pass);
        return new PassResult(pass.Planned, pass.Noted, pass.Problems);
    }

    /// Every agent the user has not switched off is wired; every one they have is
    /// *unwired* — on every pass, so a hand-edited `wire-disabled` (or the CLI's)
    /// takes effect on the next launch too. Unwiring something already unwired
    /// writes nothing.
    private static void Run(Pass pass)
    {
        bool On(string id) => !pass.Ctx.IsOff(id);
        var claudeDirs = ClaudeConfigDirs(pass.Ctx);
        foreach (var dir in claudeDirs)
            Step($"claude ({dir})", "claude", pass,
                 () => { if (On("claude")) InstallClaude(dir, pass); else UnwireClaude(dir, pass); });
        // Off unless switched on (`WiringPrefs.DefaultOff`), so on a machine where
        // nobody asked this is an unwire that finds nothing and writes nothing.
        foreach (var dir in claudeDirs)
            Step($"claude-mod ({dir})", ClaudeModWiring.Id, pass,
                 () => { if (On(ClaudeModWiring.Id)) WireClaudeMod(dir, pass); else UnwireClaudeMod(dir, pass); });
        Step("codex", "codex", pass, () => { if (On("codex")) InstallCodex(pass); else UnwireCodex(pass); });
        Step("cursor", "cursor", pass, () => { if (On("cursor")) InstallCursor(pass); else UnwireCursor(pass); });
        Step("gemini", "gemini", pass, () => { if (On("gemini")) InstallGemini(pass); else UnwireGemini(pass); });
        Step("antigravity", "antigravity", pass,
             () => { if (On("antigravity")) InstallAntigravity(pass); else UnwireAntigravity(pass); });
        Step("qwen", "qwen", pass, () => { if (On("qwen")) InstallQwen(pass); else UnwireQwen(pass); });
        Step("copilot", "copilot", pass, () => { if (On("copilot")) InstallCopilot(pass); else UnwireCopilot(pass); });
        // Installing is not previewed on a whole pass and not backed up: the plugin is
        // AgentBar's own code, copied verbatim, not a setting of the user's — a diff
        // of it would be a diff of our release. The one-agent preview behind the
        // Agents switch does show it, because there it is the whole answer. Taking it
        // away is always shown and always kept, like any other file AgentBar removes.
        Step("opencode", "opencode", pass, () =>
        {
            if (!On("opencode")) UnwireOpenCode(pass);
            else if (!pass.IsPreview || pass.Only == "opencode") InstallOpenCode(pass);
        });
    }

    /// Each integration is independent: one agent's config blowing up must not cost
    /// the user every integration that comes after it in the pass.
    private static bool Step(string name, Action body)
    {
        try { body(); return true; }
        catch (Exception e)
        {
            WiringLog.Write($"hook install step '{name}' failed: {e.Message}");
            return false;
        }
    }

    /// One agent's step: skipped when the pass is for somebody else, and tagged so
    /// every record it leaves names the agent.
    private static void Step(string name, string agent, Pass pass, Action body)
    {
        if (pass.Only is { } only && only != agent) return;
        pass.CurrentAgent = agent;
        try { body(); }
        catch (Exception e) { pass.Problem($"{name}: {e.Message}"); }
        finally { pass.CurrentAgent = null; }
    }

    /// Every Claude config dir we should wire hooks into. Covers a custom
    /// `CLAUDE_CONFIG_DIR` — read from the app's environment if present, or from a
    /// hint file the installer drops (`.agentbar\claude-config-dir`): an app started
    /// from the Start menu or at sign-in does not inherit a shell's variables. The
    /// default `.claude` is always included so a user who runs Claude both ways stays
    /// covered. Deduped.
    ///
    /// And every `.claude-*` whose settings already carry AgentBar — its hooks or its
    /// mod. Someone with one alias per account has those directories wired by the CLI
    /// from a shell that had the variable, while the app never sees it. Only
    /// directories that already name AgentBar: one nobody wired stays nobody's
    /// business.
    public static List<string> ClaudeConfigDirs(Context ctx)
    {
        var home = ctx.Home;
        var dirs = new List<string> { Path.Combine(home, ".claude") };
        if (ctx.Environment.TryGetValue("CLAUDE_CONFIG_DIR", out var env) && !string.IsNullOrEmpty(env))
            dirs.Add(Path.GetFullPath(PathText.ExpandTilde(env, home)));
        try
        {
            var hint = AgentBarHome.PathOf("claude-config-dir", home);
            if (File.Exists(hint))
            {
                var raw = File.ReadAllText(hint).Trim();
                if (raw.Length > 0) dirs.Add(Path.GetFullPath(PathText.ExpandTilde(raw, home)));
            }
        }
        catch { /* no hint */ }
        dirs.AddRange(WiredClaudeDirs(home));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return dirs.Where(d => seen.Add((PathText.RealPath(d) ?? Path.GetFullPath(d)).TrimEnd('/', '\\'))).ToList();
    }

    /// The `.claude-*` directories whose `settings.json` already names AgentBar's
    /// hooks or its mod, sorted. Read as text: a marker is a path, and a file that
    /// will not parse is the installer's to report, not this list's to hide.
    public static List<string> WiredClaudeDirs(string home)
    {
        try
        {
            return Directory.EnumerateDirectories(home)
                .Where(d => Path.GetFileName(d).StartsWith(".claude-", StringComparison.Ordinal))
                .OrderBy(d => Path.GetFileName(d), StringComparer.Ordinal)
                .Where(d =>
                {
                    var settings = Path.Combine(d, "settings.json");
                    try
                    {
                        var info = new FileInfo(settings);
                        if (!info.Exists || info.Length >= 4 << 20) return false;
                        var text = File.ReadAllText(settings);
                        return PathText.Mentions(text, ClaudeMarker) || PathText.Mentions(text, ClaudeModWiring.Marker);
                    }
                    catch { return false; }
                }).ToList();
        }
        catch { return new List<string>(); }
    }

    /// Always refresh the script copies — they're versioned with the app.
    public static void CopyScripts(string bundled, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var entry in Directory.EnumerateFileSystemEntries(bundled))
        {
            var target = Path.Combine(dest, Path.GetFileName(entry));
            if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
            else if (File.Exists(target)) File.Delete(target);
            CopyItem(entry, target);
        }
    }

    private static void CopyItem(string source, string target)
    {
        if (File.Exists(source)) { File.Copy(source, target, overwrite: true); return; }
        Directory.CreateDirectory(target);
        foreach (var e in Directory.EnumerateFileSystemEntries(source))
            CopyItem(e, Path.Combine(target, Path.GetFileName(e)));
    }

    /// Each bundled mod (`mods\<name>`) into `dest\<name>`, replaced whole when it
    /// differs and left alone when it does not: Claude Code reloads a mod whose files
    /// change, and every launch rewriting identical bytes would reload it in every
    /// session that has it. Nothing else in `dest` is touched — least of all
    /// `config.json`, which is the person's.
    public static void CopyMods(string bundled, string dest)
    {
        if (!Directory.Exists(bundled)) return;
        Directory.CreateDirectory(dest);
        foreach (var mod in Directory.EnumerateFileSystemEntries(bundled))
        {
            var name = Path.GetFileName(mod);
            if (name == "config.json" || name.StartsWith('.')) continue;
            var target = Path.Combine(dest, name);
            if (SameTree(mod, target)) continue;
            if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
            else if (File.Exists(target)) File.Delete(target);
            CopyItem(mod, target);
        }
    }

    /// Two directories (or files) holding the same relative paths with the same bytes.
    public static bool SameTree(string a, string b)
    {
        static Dictionary<string, string>? Files(string root)
        {
            if (File.Exists(root)) return new Dictionary<string, string> { [""] = root };
            if (!Directory.Exists(root)) return null;
            return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .ToDictionary(f => PathText.Forward(Path.GetRelativePath(root, f)), f => f, StringComparer.Ordinal);
        }
        var left = Files(a);
        var right = Files(b);
        if (left is null || right is null || !left.Keys.ToHashSet().SetEquals(right.Keys)) return false;
        try
        {
            return left.All(kv => File.ReadAllBytes(kv.Value).AsSpan().SequenceEqual(File.ReadAllBytes(right[kv.Key])));
        }
        catch { return false; }
    }

    /// Parse an existing JSON config. Missing file → empty object (fresh install).
    /// Present-but-unparseable (JSONC comments, trailing comma, a repeated key, torn
    /// write) → null: the caller must SKIP, never overwrite — rewriting from `{}`
    /// would silently destroy the user's config. An unreadable file counts as
    /// present-but-unparseable, not as missing: a sharing violation or a torn read
    /// must never look like a fresh install.
    private static JsonObject? ReadConfig(string path, Pass? pass = null)
    {
        byte[] data;
        try
        {
            if (!File.Exists(path)) return new JsonObject();
            data = File.ReadAllBytes(path);
        }
        catch (Exception e)
        {
            Report($"{path} exists but could not be read ({e.Message}) — left untouched");
            return null;
        }
        var parsed = JsonText.ParseObject(data);
        if (parsed is null) Report($"{path} is not valid JSON, so it was left untouched");
        return parsed;

        void Report(string why)
        {
            if (pass is not null) pass.Problem(why); else WiringLog.Write(why);
        }
    }

    private static byte[] Bytes(JsonObject root) => Encoding.UTF8.GetBytes(JsonText.Serialize(root));

    /// Atomic write, skipped when the file already has exactly this content. Only for
    /// files that are AgentBar's own code (the OpenCode plugin); an agent's *settings*
    /// go through `Pass.Write`, which also keeps a backup and a diff.
    private static void WriteIfChanged(byte[] data, string path)
    {
        try
        {
            if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(data)) return;
        }
        catch { /* rewrite */ }
        AtomicFile.Write(path, data);
    }
}
