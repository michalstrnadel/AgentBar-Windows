using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AgentBar.Core.Home;

namespace AgentBar.Core.Wiring;

/// Why an agent isn't showing up.
///
/// Every integration here fails the same way: silently. A hook that is not wired is
/// not an error, it is an absence; a hook wired to an interpreter that has moved
/// never runs, so it never complains; a config with a stray comma is skipped by the
/// installer with one log line that nobody reads. The user sees "Codex doesn't
/// appear" and has nowhere to look.
///
/// So: re-derive the whole installation from disk and say what is wrong in the words
/// of the fix. Nothing here writes anything (bar one probe file per protocol
/// directory, removed at once), and nothing runs an agent.
///
/// The check ids are the macOS app's (`docs/diagnostics.md` there) and the CLI's
/// `agentbar doctor`'s, which is what keeps the three honest. This is the logic and
/// the report model; the view is the app's. What other stores own (sessions, history,
/// rules, the ledger) comes in through `Probes` as primitives.
public static class Diagnostics
{
    public enum Status
    {
        Ok, Warn, Fail,
        /// Not applicable — most often "you don't have this agent installed".
        Skipped,
    }

    /// What a **Fix it** button actually does. Deliberately a short list: three things
    /// AgentBar already does on its own at launch, offered on demand.
    public enum Repair
    {
        /// Re-run the installer: wiring, the node path that moved, the script copies.
        ReinstallHooks,
        /// Create the `.agentbar` directories the hooks write into.
        MakeDirectories,
        /// Delete the files past their pruning window.
        SweepOrphans,
    }

    public static string Title(this Repair r) => r switch
    {
        Repair.ReinstallHooks => "Re-install hooks",
        Repair.MakeDirectories => "Create them",
        _ => "Clear them",
    };

    public sealed record Check(string Id, string Title, Status Status)
    {
        /// What was actually found. Shown under the title.
        public string? Detail { get; init; }
        /// What to do about it. Only set when there is something to do.
        public string? Fix { get; init; }
        /// …and, when the app can do that itself, the thing it would do. Only where
        /// the fix is genuinely AgentBar's to make: a permission change on a folder in
        /// somebody's profile stays a sentence.
        public Repair? Repair { get; init; }
    }

    // MARK: - What other stores know

    public enum RulesState { None, Rules, Invalid }

    /// `RulesStore.load` as primitives: how many rules in each mode (by the mode's
    /// title), whether the master switch is on, or why the file is invalid.
    public sealed record RulesSummary(RulesState State,
                                      IReadOnlyList<(string ModeTitle, int Count)>? Counts = null,
                                      bool Enabled = true, string? Invalid = null);

    public enum LedgerStatus { Empty, Intact, Partial, Broken }

    /// `LedgerSeal.verify` as primitives.
    public sealed record LedgerSummary(LedgerStatus Status, string Summary, string ShortHead = "", string? Trouble = null);

    /// Everything Diagnostics needs from units it does not own. Each one left null
    /// falls back to a plain reading of the file (rows, history) or to a skipped row
    /// that says it was not checked (rules, ledger).
    public sealed record Probes
    {
        /// Whether a `state.d` row is a session the app can read. Default: a JSON object.
        public Func<string, bool>? RowIsReadable { get; init; }
        /// `(agent, endedAt)` for every history record. Default: `history.jsonl` read
        /// for those two fields.
        public Func<string, IEnumerable<(string Agent, double EndedAt)>>? History { get; init; }
        public RulesSummary? Rules { get; init; }
        public LedgerSummary? Ledger { get; init; }
        /// Running copies of AgentBar. Default: processes named `AgentBar`.
        public int? RunningCopies { get; init; }
        public bool IslandPinnedDisplayMissing { get; init; }
        /// The node the installer would write. Default: `HookInstaller.FindNode`.
        public string? Node { get; init; }
        public bool NodeProbed { get; init; }
        /// The Claude Code version. Default: read from the home, then (real home
        /// only) `claude --version`.
        public string? ClaudeVersion { get; init; }
        /// Free bytes on the state root's volume. Default: `DriveInfo`.
        public long? FreeBytes { get; init; }
        public string AppVersion { get; init; } = "dev";
    }

    /// Runs a repair and says what it could not do — empty is done. Synchronous and
    /// slow enough to matter, so callers run it off the UI thread.
    public static IReadOnlyList<string> Apply(Repair repair, string? @base = null)
    {
        @base ??= AgentBarHome.Root();
        switch (repair)
        {
            case Repair.ReinstallHooks:
                // Waited for, not fired off: the button used to say done the moment the
                // pass was queued, whatever the pass then refused to write.
                return HookInstaller.InstallNow();
            case Repair.MakeDirectories:
                var problems = new List<string>();
                foreach (var name in ProtocolDirs)
                {
                    try { Directory.CreateDirectory(Path.Combine(@base, name)); }
                    catch (Exception e) { problems.Add($"{name}: {e.Message}"); }
                }
                return problems;
            default:
                // The same windows the pruning rules use, so this button removes exactly
                // what a running AgentBar would have removed anyway — never more.
                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
                foreach (var (name, maxAge) in PruneWindows)
                    foreach (var f in FilesIn(Path.Combine(@base, name)))
                        if (now - MTime(f, now) > maxAge) { try { File.Delete(f); } catch { /* next time */ } }
                return Array.Empty<string>();
        }
    }

    private static readonly string[] ProtocolDirs = { "state.d", "requests.d", "answers.d" };
    private static readonly (string Name, double MaxAge)[] PruneWindows =
        { ("state.d", 86_400), ("requests.d", 660), ("answers.d", 60) };

    /// One wired integration, as seen from the outside.
    ///
    /// Where each agent's config lives. *What* has to be in it is not here: that is
    /// `HookWiring`, the event table the installer writes from, so the two cannot
    /// disagree about what "wired" means.
    public sealed record Integration(string Id, string Name, IReadOnlyList<string> Presence,
                                     IReadOnlyList<string> Configs, string Marker)
    {
        /// Whether this machine has the agent at all.
        public bool IsPresent(string? home = null)
        {
            home ??= AgentBarHome.RealHome;
            return Presence.Any(p => Exists(Path.Combine(home, p)));
        }
    }

    public static readonly IReadOnlyList<Integration> Integrations = new Integration[]
    {
        new("claude", "Claude Code", new[] { ".claude" }, new[] { ".claude/settings.json" }, "/.agentbar/hooks/claude/"),
        new("codex", "Codex CLI", new[] { ".codex" }, new[] { ".codex/config.toml" }, "/.agentbar/hooks/codex/"),
        new("copilot", "Copilot CLI", new[] { ".copilot" }, new[] { ".copilot/hooks/agentbar.json" }, "/.agentbar/hooks/claude/"),
        new("cursor", "Cursor CLI", new[] { ".cursor" }, new[] { ".cursor/hooks.json" }, "/.agentbar/hooks/cursor/"),
        new("gemini", "Gemini CLI", new[] { ".gemini" }, new[] { ".gemini/settings.json" }, "/.agentbar/hooks/gemini/"),
        new("qwen", "Qwen Code", new[] { ".qwen" }, new[] { ".qwen/settings.json" }, "/.agentbar/hooks/claude/"),
        new("antigravity", "Antigravity", new[] { ".gemini/antigravity", ".gemini/antigravity-cli" },
            new[] { ".gemini/antigravity/hooks.json", ".gemini/antigravity-cli/hooks.json" }, "agentbar"),
        new("opencode", "OpenCode", new[] { ".config/opencode" }, new[] { ".config/opencode/plugins/agentbar.js" }, "agentbar"),
        // An integration, not an agent: AgentBar's own Claude Code mod, loaded through
        // `env.CLAUDE_CODE_PLUGIN_DIRS` in every Claude config dir. Off until switched
        // on (`WiringPrefs.DefaultOff`); its rows are `ClaudeModChecks`.
        new(ClaudeModWiring.Id, "Claude Code mod", new[] { ".claude" }, new[] { ".claude/settings.json" }, "/.agentbar/mods/claude"),
    };

    /// Ids in `Integrations` that are not agents.
    public static readonly IReadOnlySet<string> NonAgentIntegrations = new HashSet<string> { ClaudeModWiring.Id };

    /// Wired and silent for this long is worth saying out loud. Two weeks: people go
    /// on holiday, and an agent you simply did not use must not be reported broken.
    public const int QuietDays = 14;

    /// Hook script directories that must have survived the copy into `.agentbar\hooks\`.
    public static readonly IReadOnlyList<string> HookDirs = new[] { "claude", "codex", "cursor", "gemini", "antigravity", "opencode" };

    /// What a check says about an agent the user turned off.
    public const string TurnedOff = "Turned off by you";

    private static int _failures;
    /// The last background pass's failure count, so the menu can carry the verdict
    /// without doing file I/O every time it opens.
    public static int Failures => Volatile.Read(ref _failures);
    /// Raised (on the pass's thread) after a background pass changes the count.
    public static event Action? VerdictChanged;

    /// Runs off the calling thread and publishes the failure count. Call after the
    /// hook installer has finished — before, it would report a machine as unwired
    /// while the install that wires it is still in flight.
    public static Task RunInBackground(Probes? probes = null) => Task.Run(() =>
    {
        var found = Run(probes: probes).Count(c => c.Status == Status.Fail);
        if (Interlocked.Exchange(ref _failures, found) != found) VerdictChanged?.Invoke();
    });

    // MARK: - Entry point

    public static List<Check> Run(string? home = null, double? now = null, Probes? probes = null)
    {
        home ??= AgentBarHome.RealHome;
        var t = now ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        probes ??= new Probes();
        var @base = AgentBarHome.Root(home);
        // The agents the user switched off (`WiringPrefs`): unwired on purpose, so
        // nothing about them is a failure or something to repair.
        var explicitlyOff = WiringPrefs.Load(home);
        var off = WiringPrefs.EffectiveDisabled(explicitlyOff, WiringPrefs.LoadEnabled(home));
        var out_ = new List<Check>();
        out_.AddRange(NodeChecks(home, probes));
        out_.AddRange(DirectoryChecks(@base, probes));
        out_.Add(DiskCheck(probes.FreeBytes ?? FreeBytes(@base)));
        out_.AddRange(HookScriptChecks(@base, home, off));
        foreach (var i in Integrations)
            out_.AddRange(i.Id == ClaudeModWiring.Id
                ? ClaudeModChecks(i, home, @base, t, off, explicitlyOff, probes)
                : IntegrationChecks(i, home, @base, t, off, probes));
        out_.AddRange(PluginChecks(home));
        out_.AddRange(ClaudeConfigDirCheck(home));
        out_.Add(RuleCheck(@base, probes.Rules));
        out_.Add(LedgerCheck(probes.Ledger));
        out_.Add(OrphanCheck(@base, t));
        out_.AddRange(AppChecks(probes));
        return out_;
    }

    /// The whole report as text, for pasting into an issue — which is the point of
    /// having it at all. No colors, no emoji: it ends up in a code fence.
    public static string Report(IEnumerable<Check> checks, string appVersion = "dev")
    {
        var lines = new List<string> { $"AgentBar {appVersion} diagnostics — {Environment.OSVersion.VersionString}" };
        foreach (var c in checks)
        {
            var line = $"[{c.Status.ToString().ToUpperInvariant(),-7}] {c.Id}  {c.Title}";
            if (c.Detail is { } d) line += $"\n              {d}";
            if (c.Fix is { } f) line += $"\n          fix: {f}";
            lines.Add(line);
        }
        return string.Join("\n", lines);
    }

    // MARK: - node

    private static IEnumerable<Check> NodeChecks(string home, Probes probes)
    {
        var env = EnvironmentFor(home);
        var node = probes.NodeProbed ? probes.Node : probes.Node ?? HookInstaller.FindNode(WiringEnvironment.ProcessEnvironment());
        if (node is null)
        {
            yield return new Check("node.found", "A node interpreter", Status.Fail)
            {
                Detail = "No node.exe on PATH, in %ProgramFiles%\\nodejs, or behind nvm-windows, Volta, fnm or scoop.",
                Fix = "Install Node 16 or newer (nodejs.org, or `winget install OpenJS.NodeJS.LTS`), then relaunch AgentBar — every hook is a node script.",
            };
            yield break;
        }
        yield return new Check("node.found", "A node interpreter", Status.Ok) { Detail = node };
        var stable = HookInstaller.IsStableNode(node, WiringEnvironment.ProcessEnvironment());
        yield return new Check("node.stable", "…at a path that survives an upgrade", stable ? Status.Ok : Status.Warn)
        {
            Detail = stable ? null : $"{node} looks version-pinned, and it is what gets written into every hook config.",
            Fix = stable ? null : "Install Node where an upgrade keeps the path (the nodejs.org installer, or nvm-windows with `nvm use`), then relaunch AgentBar. Otherwise relaunch after every major node change.",
        };
        _ = env;
    }

    // MARK: - Room on the disk

    /// What the volume holding `path` will let a program write.
    public static long? FreeBytes(string path)
    {
        try
        {
            var probe = Directory.Exists(path) ? path : Path.GetDirectoryName(path) ?? path;
            return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(probe))!).AvailableFreeSpace;
        }
        catch { return null; }
    }

    /// A full disk is the one failure every hook hits at once and none can report:
    /// each write of a session's row fails, the rows stop moving, and the island shows
    /// work that ended long ago. Said here before it happens.
    public static Check DiskCheck(long? free)
    {
        const string title = "Room on the disk";
        if (free is not long f) return new Check("disk.free", title, Status.Skipped);
        var gb = f / 1_000_000_000.0;
        var amount = gb >= 10 ? $"{(int)Math.Round(gb)} GB" : gb.ToString("0.0", CultureInfo.InvariantCulture) + " GB";
        if (gb < 1)
            return new Check("disk.free", title, Status.Fail)
            {
                Detail = $"{amount} free.",
                Fix = "Free some space: when the disk fills, hooks cannot record what your agents do, and the agents themselves start failing.",
            };
        if (gb < 5)
            return new Check("disk.free", title, Status.Warn)
            {
                Detail = $"{amount} free.",
                Fix = "Running low. A full disk stops hooks from recording anything, and agents fail too.",
            };
        return new Check("disk.free", title, Status.Ok) { Detail = $"{amount} free." };
    }

    // MARK: - The protocol directories

    private static IEnumerable<Check> DirectoryChecks(string @base, Probes probes)
    {
        foreach (var name in ProtocolDirs)
        {
            var dir = Path.Combine(@base, name);
            var title = $@"%USERPROFILE%\.agentbar\{name}";
            if (!Directory.Exists(dir))
            {
                yield return new Check($"dirs.{name}", title, Status.Fail)
                {
                    Detail = "Missing.",
                    Fix = @"Relaunch AgentBar — it creates these on start. If it comes back, check the permissions on %USERPROFILE%\.agentbar.",
                    Repair = Repair.MakeDirectories,
                };
                continue;
            }
            // Actually write: a directory can exist and still be unusable, and this is
            // the failure hooks hit most often — they have nowhere to report it to.
            var probe = Path.Combine(dir, $".doctor-{Guid.NewGuid():N}");
            bool wrote;
            try { File.WriteAllBytes(probe, Array.Empty<byte>()); wrote = true; }
            catch { wrote = false; }
            try { File.Delete(probe); } catch { /* gone */ }
            yield return new Check($"dirs.{name}", title, wrote ? Status.Ok : Status.Fail)
            {
                Detail = wrote ? null : "Exists but is not writable — hooks cannot report anything.",
                Fix = wrote ? null : $"Give your account write access to {dir} (Properties ▸ Security), or remove a read-only attribute on it.",
            };
        }
        foreach (var c in UnreadableRows(Path.Combine(@base, "state.d"), probes.RowIsReadable)) yield return c;
    }

    /// A row the app cannot read is a session nobody sees. Rows are named, so a
    /// third-party writer can find its own.
    public static List<Check> UnreadableRows(string dir, Func<string, bool>? isReadable = null)
    {
        isReadable ??= path =>
        {
            try { return JsonText.ParseObject(File.ReadAllBytes(path)) is not null; }
            catch { return false; }
        };
        List<string> bad;
        try
        {
            bad = Directory.EnumerateFiles(dir).Where(f => Path.GetExtension(f) == ".json")
                .Where(f => !isReadable(f)).Select(f => Path.GetFileName(f)).OrderBy(n => n, StringComparer.Ordinal).ToList();
        }
        catch { return new List<Check>(); }
        if (bad.Count == 0) return new List<Check>();
        var shown = string.Join(", ", bad.Take(3)) + (bad.Count > 3 ? $" and {bad.Count - 3} more" : "");
        return new List<Check>
        {
            new("state.unreadable", "Session rows AgentBar cannot read", Status.Warn)
            {
                Detail = $"{shown} — these sessions are not shown anywhere.",
                Fix = @"Each is a JSON file in %USERPROFILE%\.agentbar\state.d; docs/protocol.md says what it must hold. A row from an agent that has ended can simply be deleted.",
            },
        };
    }

    private static IEnumerable<Check> HookScriptChecks(string @base, string home, IReadOnlySet<string> off)
    {
        var hooks = Path.Combine(@base, "hooks");
        var missing = HookDirs.Where(d => !Directory.Exists(Path.Combine(hooks, d))).ToList();
        yield return new Check("hooks.copied", "Hook scripts installed", missing.Count == 0 ? Status.Ok : Status.Fail)
        {
            Detail = missing.Count == 0 ? null : $"Missing: {string.Join(", ", missing)}.",
            Fix = missing.Count == 0 ? null : "Relaunch AgentBar — it re-copies the scripts from beside the app on every launch.",
            Repair = missing.Count == 0 ? null : Repair.ReinstallHooks,
        };
        // macOS pins node into the shebang of the two scripts its agents run directly.
        // Windows has no shebang: the installer names node in every command, so there
        // is nothing that can go stale here. The row stays, with the CLI's id.
        yield return new Check("hooks.shebang", "Scripts that run themselves name a real node", Status.Skipped)
        {
            Detail = "Windows runs every hook through node by name; no script depends on its shebang.",
        };
        _ = home; _ = off;
    }

    // MARK: - Per agent

    private static IEnumerable<Check> IntegrationChecks(Integration i, string home, string @base, double now,
                                                        IReadOnlySet<string> off, Probes probes)
    {
        if (!i.IsPresent(home))
            return new[] { new Check($"agent.{i.Id}", i.Name, Status.Skipped) { Detail = "Not installed on this computer." } };
        // Unwired because the person asked: not a failure, no repair, and no "has not
        // reported for a fortnight" — of course it has not.
        if (off.Contains(i.Id))
            return new[] { new Check($"agent.{i.Id}", i.Name, Status.Skipped) { Detail = $"{TurnedOff} — AgentBar leaves its settings alone." } };

        var out_ = new List<Check>();
        // The best verdict across the agent's configs: Antigravity has two and either
        // will do; everyone else has one.
        (HookWiring.Verdict Verdict, string Rel)? best = null;
        foreach (var rel in i.Configs)
        {
            var path = Path.Combine(home, rel);
            string? text = null;
            try { if (File.Exists(path)) text = JsonText.Utf8(File.ReadAllBytes(path)); } catch { text = null; }
            if (text is null)
            {
                // Antigravity has two config files and only one may exist; that is
                // normal, so an absent file is only worth reporting when it is the
                // agent's only one.
                if (i.Configs.Count == 1)
                {
                    out_.Add(new Check($"agent.{i.Id}.wired", $"{i.Name} hooks", Status.Fail)
                    {
                        Detail = $"~/{rel} does not exist.",
                        Fix = "Relaunch AgentBar to run the installer again.",
                        Repair = Repair.ReinstallHooks,
                    });
                    return out_;
                }
                continue;
            }
            // Strict JSON, as the installer reads it: a file it would refuse is a file
            // this row calls broken. (macOS' Foundation accepts a trailing comma here
            // while its installer refuses one; on Windows both readers agree.)
            if (rel.EndsWith(".json", StringComparison.Ordinal))
            {
                JsonText.ParseAny(text, out var ok);
                if (!ok)
                {
                    out_.Add(new Check($"agent.{i.Id}.parseable", $"{i.Name} config parses", Status.Fail)
                    {
                        Detail = $"~/{rel} is not valid JSON, so the installer refuses to touch it — deliberately, it is your file.",
                        Fix = "Fix the JSON (a `//` comment, a trailing comma or an unclosed brace is the usual cause), then relaunch AgentBar.",
                    });
                    continue;
                }
            }
            var verdict = Wiring(i, text);
            if (best is null || Rank(verdict) > Rank(best.Value.Verdict)) best = (verdict, rel);
            out_.AddRange(InterpreterCheck(i, rel, text));
        }
        var status = best is { } b ? b.Verdict.Status switch
        {
            HookWiring.VerdictStatus.Ok => Status.Ok,
            HookWiring.VerdictStatus.Warn => Status.Warn,
            _ => Status.Fail,
        } : Status.Fail;
        out_.Insert(0, new Check($"agent.{i.Id}.wired", $"{i.Name} hooks", status)
        {
            Detail = best is { } bb ? WiringDetail(bb.Verdict, bb.Rel) : "Installed, but AgentBar is not wired into it.",
            Fix = status == Status.Ok ? null
                : status == Status.Warn
                    ? $"Relaunch AgentBar — the installer puts every hook back under its own event. Hook config is read at session start, so start a NEW {i.Name} session after."
                    : $"Relaunch AgentBar; if it stays unwired, ~/{i.Configs[0]} may be unreadable.",
            Repair = status == Status.Ok ? null : Repair.ReinstallHooks,
        });
        if (status != Status.Fail) out_.Add(LastSeenCheck(i, @base, now, probes));
        if (i.Id == "copilot") out_.AddRange(CopilotExecCheck(home));
        if (i.Id == "codex") out_.AddRange(CodexTrustCheck(home));
        return out_;
    }

    /// What the agent's config wires, read event by event against `HookWiring` — the
    /// table the installer writes from. OpenCode is a plugin file with no events, so
    /// for it the file being AgentBar's is the whole answer.
    public static HookWiring.Verdict Wiring(Integration i, string text)
    {
        if (!HookWiring.Agents.ContainsKey(i.Id))
            return new HookWiring.Verdict { Ours = PathText.Flatten(text).Contains(i.Marker, StringComparison.OrdinalIgnoreCase) };
        return HookWiring.VerdictFor(i.Id, text) ?? new HookWiring.Verdict();
    }

    private static int Rank(HookWiring.Verdict v) => v.Status switch
    {
        HookWiring.VerdictStatus.Ok => 2,
        HookWiring.VerdictStatus.Warn => 1,
        _ => 0,
    };

    /// The sentence under a `wired` row; null when there is nothing to say.
    public static string? WiringDetail(HookWiring.Verdict v, string rel)
    {
        switch (v.Status)
        {
            case HookWiring.VerdictStatus.Ok: return null;
            case HookWiring.VerdictStatus.Fail: return $"Installed, but nothing in ~/{rel} runs AgentBar's hooks.";
            default:
                var parts = new List<string>();
                if (v.Missing.Count > 0) parts.Add($"nothing of AgentBar's runs on {string.Join(", ", v.Missing)}");
                if (v.Misplaced.Count > 0) parts.Add($"AgentBar's hook sits under {string.Join(", ", v.Misplaced)}, where it does not belong");
                return $"~/{rel}: " + string.Join("; ", parts) + ". What happens there never reaches AgentBar.";
        }
    }

    /// The interpreter named inside a config, which is the thing that rots.
    private static IEnumerable<Check> InterpreterCheck(Integration i, string rel, string text)
    {
        var dead = NodePaths(text).Where(p => !PathText.IsExecutableFile(p)).ToList();
        if (dead.Count == 0) yield break;
        yield return new Check($"agent.{i.Id}.interpreter", $"{i.Name}'s node still exists", Status.Fail)
        {
            Detail = $"~/{rel} points at {dead[0]}, which is gone. The hooks never run, so they never complain.",
            Fix = "Relaunch AgentBar — it repairs the path now. If it comes back after every node upgrade, install node where an upgrade keeps the path.",
            Repair = Repair.ReinstallHooks,
        };
    }

    /// JSON escapes and either slash, flattened to `/` — a config read as raw text.
    public static string UnescapingSlashes(string text) => PathText.Flatten(text);

    private static readonly Regex NodePath = new(
        @"""((?:[A-Za-z]:)?(?:\\\\|\\/|/|\\)[^""]*?(?:\\\\|\\/|/|\\)node(?:\.exe)?)""",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// Absolute paths ending in `node` (or `node.exe`) that a config names, in either
    /// slash and either JSON spelling. A script that merely lives under a directory
    /// called node is not one.
    public static List<string> NodePaths(string text) =>
        NodePath.Matches(text).Select(m => m.Groups[1].Value.Replace("\\\\", "\\").Replace("\\/", "/")).ToList();

    private static IEnumerable<Check> CopilotExecCheck(string home)
    {
        var path = Path.Combine(home, ".copilot", "hooks", "agentbar.json");
        string text;
        try { if (!File.Exists(path)) yield break; text = File.ReadAllText(path); }
        catch { yield break; }
        var shelled = text.Contains("\"bash\":", StringComparison.Ordinal) || text.Contains("\"powershell\":", StringComparison.Ordinal);
        yield return new Check("copilot.exec", "Copilot runs node directly", shelled ? Status.Fail : Status.Ok)
        {
            Detail = shelled ? "The hook is wrapped in a shell, so the hook's parent is a shell that exits at once — and that pid is what prunes dead rows. Every Copilot row would disappear on the next refresh." : null,
            Fix = shelled ? @"Delete %USERPROFILE%\.copilot\hooks\agentbar.json and relaunch AgentBar." : null,
        };
    }

    /// Codex runs no hook until the human has accepted it, and until then the whole
    /// integration is silently inert — the one failure that looks exactly like nothing
    /// happening. `Warn`, not `Fail`: nothing is broken, a person simply has not been
    /// asked yet. Codex asks on its own at the start of the next session.
    public static IEnumerable<Check> CodexTrustCheck(string home)
    {
        var path = Path.Combine(home, ".codex", "config.toml");
        string text;
        try { if (!File.Exists(path)) yield break; text = File.ReadAllText(path); }
        catch { yield break; }
        if (!text.Contains(HookInstaller.CodexBegin, StringComparison.Ordinal)) yield break;
        // Codex writes this key when a hook is accepted; it is
        // "<source path>:<event>:<group>:<index>", and the source is this file. On
        // Windows the path inside a TOML basic string has its backslashes doubled,
        // so both spellings are looked for.
        var trusted = new[] { path, path.Replace("\\", "\\\\"), PathText.Forward(path) }
            .Any(p => text.Contains($"hooks.state.\"{p}:session_start:", StringComparison.OrdinalIgnoreCase));
        yield return new Check("codex.hooks", "Codex has accepted its hooks", trusted ? Status.Ok : Status.Warn)
        {
            Detail = trusted ? null
                : "Written, but not yet accepted. Codex asks once before it runs a hook, and until it is answered these do nothing — Codex sessions still appear, from the older notify bridge, but they cannot be approved from here.",
            Fix = trusted ? null : "Start a Codex session and accept the hooks it asks about.",
        };
    }

    // MARK: - The Claude Code mod

    /// The environment that may name a Claude config dir — the app's own, but only for
    /// the real home: a test's fabricated home must not pick up the runner's
    /// `CLAUDE_CONFIG_DIR` and go reading the person's real settings.
    private static IReadOnlyDictionary<string, string> EnvironmentFor(string home) =>
        PathText.Same(home, AgentBarHome.RealHome) ? WiringEnvironment.ProcessEnvironment() : WiringEnvironment.EmptyEnvironment;

    /// How long a switched-on mod may stay silent through Claude Code sessions.
    public const int ModQuietDays = 7;

    /// Off is not a failure here either, and off is where it starts. On, the rows go in
    /// the order things break: a Claude Code too old to load it, the copy that never
    /// landed, a config dir that does not name it, and — the one every other row
    /// passes — Claude Code sessions that ran with nothing in `mods.d`.
    public static List<Check> ClaudeModChecks(Integration i, string home, string @base, double now,
                                              IReadOnlySet<string> off, IReadOnlySet<string> explicitlyOff, Probes? probes = null)
    {
        probes ??= new Probes();
        if (!i.IsPresent(home))
            return new() { new Check($"agent.{i.Id}", i.Name, Status.Skipped) { Detail = "Claude Code is not installed on this computer." } };
        if (off.Contains(i.Id))
            return new()
            {
                new Check($"agent.{i.Id}", i.Name, Status.Skipped)
                {
                    Detail = explicitlyOff.Contains(i.Id)
                        ? $"{TurnedOff} — AgentBar leaves its settings alone."
                        : "Off until you switch it on in Settings ▸ Agents — the one integration that starts off.",
                },
            };
        var out_ = new List<Check>();
        var env = EnvironmentFor(home);
        var isRealHome = env.Count > 0;
        var version = probes.ClaudeVersion ?? ClaudeModWiring.InstalledCLIVersion(home)
                      ?? (isRealHome ? HookInstaller.ClaudeCodeVersion(home, env) : null);
        if (!ClaudeModWiring.Supports(version))
            return new()
            {
                new Check($"agent.{i.Id}.version", "Claude Code loads mods", Status.Fail)
                {
                    Detail = $"Claude Code {version} ignores the mod; {ClaudeModWiring.MinimumVersion} or later loads it.",
                    Fix = "Update Claude Code (`claude update`), then start a new session.",
                },
            };
        out_.Add(new Check($"agent.{i.Id}.version", "Claude Code loads mods", Status.Ok)
        {
            Detail = version is not null ? $"Claude Code {version}."
                : $"Could not tell which Claude Code is installed; one older than {ClaudeModWiring.MinimumVersion} ignores the mod.",
        });

        var copy = Path.Combine(@base, "mods", "claude");
        var copied = Directory.Exists(copy);
        out_.Add(new Check($"agent.{i.Id}.copied", "The mod is installed", copied ? Status.Ok : Status.Fail)
        {
            Detail = copied ? null : $"{copy} is missing, so there is nothing for Claude Code to load.",
            Fix = copied ? null : "Relaunch AgentBar — it copies the mod from beside the app on every launch.",
            Repair = copied ? null : Repair.ReinstallHooks,
        });

        var dirs = HookInstaller.ClaudeConfigDirs(new HookInstaller.Context { Home = home, Environment = env })
            .Where(Directory.Exists).ToList();
        var unwired = dirs.Where(dir =>
        {
            var settings = Path.Combine(dir, "settings.json");
            JsonObject? root = null;
            try { if (File.Exists(settings)) root = JsonText.ParseObject(File.ReadAllBytes(settings)); } catch { /* unreadable */ }
            // Either separator: a settings file written by the CLI on another OS, or a
            // test, says `:`; Windows' own says `;`.
            return !(root is not null && (ClaudeModWiring.IsWired(root) || ClaudeModWiring.IsWired(root, ':')));
        }).ToList();
        var wired = dirs.Count > 0 && unwired.Count == 0;
        out_.Add(new Check($"agent.{i.Id}.wired", "Claude Code is told where the mod is", wired ? Status.Ok : Status.Fail)
        {
            Detail = wired ? null
                : $"No `{ClaudeModWiring.EnvKey}` entry for it in "
                  + (unwired.Count == 0 ? "any Claude settings" : string.Join(", ", unwired.Select(d => Path.Combine(d, "settings.json")))) + ".",
            Fix = wired ? null : "Relaunch AgentBar to run the installer again; if it stays unwired, that settings.json may not parse.",
            Repair = wired ? null : Repair.ReinstallHooks,
        });
        if (wired) out_.Add(ModReportedCheck(i, home, @base, now, probes));
        return out_;
    }

    /// Fresh `mods.d` within the week, or no Claude Code session since the mod was
    /// switched on to judge by — both fine. Sessions with no sidecar at all is the
    /// shape of a mod Claude Code never loaded.
    private static Check ModReportedCheck(Integration i, string home, string @base, double now, Probes probes)
    {
        var window = ModQuietDays * 86_400.0;
        var dir = Path.Combine(@base, "mods.d");
        var title = $"{i.Name} has reported";
        if (ClaudeModWiring.NewestReport(dir) is double newest && now - newest < window)
        {
            var days = (int)((now - newest) / 86_400);
            return new Check($"agent.{i.Id}.reported", title, Status.Ok)
            {
                Detail = days < 1 ? "Reported today." : $"Last report {days} day{(days == 1 ? "" : "s")} ago.",
            };
        }
        // Only sessions after the switch was turned on can be held against it.
        var since = MTime(WiringPrefs.EnabledUrl(home), 0);
        var lastClaude = History(@base, probes).Where(h => h.Agent == "claude").Select(h => h.EndedAt).DefaultIfEmpty(0).Max();
        if (!(lastClaude > since && now - lastClaude < window))
            return new Check($"agent.{i.Id}.reported", title, Status.Ok)
            {
                Detail = "No Claude Code session since it was switched on to judge by.",
            };
        return new Check($"agent.{i.Id}.reported", title, Status.Warn)
        {
            Detail = $"Claude Code ran this week, and the mod wrote nothing to {dir}.",
            Fix = @"Start a NEW Claude Code session — a mod loads at session start. If it stays silent, `claude plugin validate %USERPROFILE%\.agentbar\mods\claude` says why.",
        };
    }

    /// Information, never a failure: which enabled plugins could settle a prompt
    /// before it reaches AgentBar. Read from the files and the sources only — a
    /// diagnosis must not start `claude` on every launch.
    public static List<Check> PluginChecks(string home)
    {
        const string title = "Claude Code plugins that can answer for you";
        var dirs = PluginInventory.LiveConfigDirs(home, EnvironmentFor(home));
        if (dirs.Count == 0)
            return new() { new Check("claude.plugins", title, Status.Skipped) { Detail = "Claude Code is not installed on this computer." } };
        var answering = PluginInventory.Inventory(dirs, validate: null).Where(p => p.CanAnswer).ToList();
        return new()
        {
            new Check("claude.plugins", title, Status.Ok)
            {
                Detail = answering.Count == 0
                    ? "None — no enabled plugin can answer Claude Code's prompts for you."
                    : string.Join("; ", answering.Select(p => $"{p.Name}: {p.Sentence}")) + ". What they settle never reaches AgentBar.",
            },
        };
    }

    private static Check LastSeenCheck(Integration i, string @base, double now, Probes probes)
    {
        var title = $"{i.Name} has reported";
        var last = History(@base, probes).Where(h => h.Agent == i.Id).Select(h => h.EndedAt).DefaultIfEmpty(0).Max();
        // No record is not a problem. History only starts when AgentBar starts keeping
        // it, so on a fresh install every agent is blank.
        if (last <= 0)
            return new Check($"agent.{i.Id}.lastSeen", title, Status.Ok) { Detail = "No session on record yet." };
        var days = (int)((now - last) / 86_400);
        // Wired and silent for a fortnight is the shape of a broken integration that
        // every other check passes — the hooks are in place and simply never fire.
        if (days >= QuietDays)
            return new Check($"agent.{i.Id}.lastSeen", title, Status.Warn)
            {
                Detail = $"Wired, but nothing for {days} days.",
                Fix = $"If you have used {i.Name} since then, its hooks are not firing — start a NEW session (hook config is read at session start) and check back.",
            };
        return new Check($"agent.{i.Id}.lastSeen", title, Status.Ok)
        {
            Detail = days < 1 ? "Last session today." : $"Last session {days} day{(days == 1 ? "" : "s")} ago.",
        };
    }

    private static IEnumerable<Check> ClaudeConfigDirCheck(string home)
    {
        string? stored = null;
        try
        {
            var hint = AgentBarHome.PathOf("claude-config-dir", home);
            if (File.Exists(hint)) stored = File.ReadAllText(hint).Trim();
        }
        catch { /* none */ }
        if (string.IsNullOrEmpty(stored)) yield break;
        var live = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        var agrees = live is null || live == stored;
        yield return new Check("claude.configDir", "Claude's config directory", agrees ? Status.Ok : Status.Warn)
        {
            Detail = agrees ? stored : $"The installer wires {stored}; this environment says CLAUDE_CONFIG_DIR={live}.",
            Fix = agrees ? null : @"Update %USERPROFILE%\.agentbar\claude-config-dir to the directory you actually use, then relaunch AgentBar.",
        };
    }

    // MARK: - Rules

    /// A rules file that will not parse is the one failure in this app that is
    /// invisible by design: nothing fires, every prompt comes back, and that is exactly
    /// what AgentBar looks like when it is working. So it is reported here.
    public static Check RuleCheck(string @base, RulesSummary? rules)
    {
        if (rules is null)
            return File.Exists(Path.Combine(@base, "rules.json"))
                ? new Check("rules.file", "Rules", Status.Skipped) { Detail = "Not checked in this build." }
                : new Check("rules.file", "Rules", Status.Skipped) { Detail = "None written — every prompt comes to you." };
        switch (rules.State)
        {
            case RulesState.None:
                return new Check("rules.file", "Rules", Status.Skipped) { Detail = "None written — every prompt comes to you." };
            case RulesState.Rules:
                var detail = string.Join(", ", (rules.Counts ?? Array.Empty<(string, int)>())
                    .Where(c => c.Count > 0).Select(c => $"{c.Count} {c.ModeTitle.ToLowerInvariant()}"));
                return new Check("rules.file", "Rules", Status.Ok)
                {
                    Detail = (detail.Length == 0 ? "none" : detail)
                             + (rules.Enabled ? "" : " — all paused by the switch in Settings ▸ Rules"),
                };
            default:
                return new Check("rules.file", "Rules", Status.Fail)
                {
                    Detail = (rules.Invalid ?? "The rules file is invalid.") + " No rule is being applied.",
                    Fix = @"Fix %USERPROFILE%\.agentbar\rules.json, or move it aside and write the rules again in Settings ▸ Rules. Nothing is applied while any of it is wrong.",
                };
        }
    }

    /// Whether the record of what agents were allowed still says what it said when it
    /// was written. A break fails, because it is the one thing here nobody but an
    /// edit produces; anything only partly proven warns and says which part.
    public static Check LedgerCheck(LedgerSummary? r)
    {
        const string title = "Decision record";
        if (r is null) return new Check("ledger.chain", title, Status.Skipped) { Detail = "Not checked in this build." };
        var trouble = r.Trouble is { } t ? $" Rows are going in unsealed. {t}" : "";
        return r.Status switch
        {
            LedgerStatus.Empty => new Check("ledger.chain", title, trouble.Length == 0 ? Status.Skipped : Status.Warn)
            {
                Detail = r.Summary + trouble,
            },
            LedgerStatus.Intact => new Check("ledger.chain", title, trouble.Length == 0 ? Status.Ok : Status.Warn)
            {
                Detail = r.Summary + $" Head {r.ShortHead}." + trouble,
            },
            LedgerStatus.Partial => new Check("ledger.chain", title, Status.Warn)
            {
                Detail = r.Summary + $" Head {r.ShortHead}." + trouble,
                Fix = "Nothing contradicts the record; the part named is just not proven. `agentbar ledger verify` lists it line by line.",
            },
            _ => new Check("ledger.chain", title, Status.Fail)
            {
                Detail = r.Summary + trouble,
                Fix = @"Something other than AgentBar changed %USERPROFILE%\.agentbar\decisions.jsonl. Copy it somewhere safe before anything prunes it; `agentbar ledger verify` names the line.",
            },
        };
    }

    // MARK: - Leftovers

    private static Check OrphanCheck(string @base, double now)
    {
        var stale = new List<string>();
        foreach (var (name, maxAge) in PruneWindows)
        {
            var old = FilesIn(Path.Combine(@base, name)).Count(f => now - MTime(f, now) > maxAge);
            if (old > 0) stale.Add($"{old} in {name}");
        }
        return new Check("orphans", @"No leftovers in %USERPROFILE%\.agentbar", stale.Count == 0 ? Status.Ok : Status.Warn)
        {
            Detail = stale.Count == 0 ? null : $"Past their pruning window: {string.Join(", ", stale)}.",
            Fix = stale.Count == 0 ? null : "Harmless — frontends skip them. They clear on the next pass with AgentBar running.",
            Repair = stale.Count == 0 ? null : Repair.SweepOrphans,
        };
    }

    // MARK: - This computer

    /// macOS also checks the Accessibility permission here; Windows has none to grant
    /// (keystroke approval needs no permission, only a target window at the same
    /// integrity level), so that row does not exist on this side.
    private static IEnumerable<Check> AppChecks(Probes probes)
    {
        var copies = probes.RunningCopies ?? CountRunningCopies();
        yield return new Check("app.singleInstance", "One AgentBar running", copies > 1 ? Status.Warn : Status.Ok)
        {
            Detail = copies > 1 ? $"{copies} copies are running. They both watch *and write* state.d, so they overwrite each other's rows." : null,
            Fix = copies > 1 ? "Quit the extra copy — usually an older one next to a development build." : null,
        };
        if (probes.IslandPinnedDisplayMissing)
            yield return new Check("app.islandPin", "The island's display", Status.Warn)
            {
                Detail = "Pinned to a display that is not connected; it is following the pointer until that one is back.",
                Fix = "Pick another display in Appearance, or plug the pinned one back in — the preference is kept either way.",
            };
    }

    private static int CountRunningCopies()
    {
        try
        {
            var procs = System.Diagnostics.Process.GetProcessesByName("AgentBar");
            var n = procs.Length;
            foreach (var p in procs) p.Dispose();
            return n;
        }
        catch { return 0; }
    }

    // MARK: - Files

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    private static IEnumerable<string> FilesIn(string dir)
    {
        try { return Directory.EnumerateFiles(dir).ToList(); }
        catch { return Array.Empty<string>(); }
    }

    /// Last write time in Unix seconds, or `fallback`.
    private static double MTime(string path, double fallback)
    {
        try
        {
            return File.Exists(path)
                ? new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeMilliseconds() / 1000.0
                : fallback;
        }
        catch { return fallback; }
    }

    /// `(agent, endedAt)` from the history probe, or from `history.jsonl` read for
    /// just those two fields.
    private static IEnumerable<(string Agent, double EndedAt)> History(string @base, Probes probes)
    {
        var path = Path.Combine(@base, "history.jsonl");
        if (probes.History is { } h) return h(path);
        var out_ = new List<(string, double)>();
        try
        {
            if (!File.Exists(path)) return out_;
            foreach (var line in File.ReadLines(path))
            {
                if (JsonText.ParseObject(line) is not { } o) continue;
                if (JsonText.Str(o["agent"]) is not { } agent) continue;
                if (o["endedAt"] is JsonValue v && v.TryGetValue(out double ended)) out_.Add((agent, ended));
            }
        }
        catch { /* unreadable is empty */ }
        return out_;
    }
}
