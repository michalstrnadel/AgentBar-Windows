using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AgentBar.Core.Home;

namespace AgentBar.Core.Wiring;

/// Which Claude Code plugins could answer a prompt before AgentBar ever sees one.
///
/// A plugin is allowed to decide: a classic `PreToolUse` or `PermissionRequest` hook
/// can allow or block a tool call, and a **mod** — a plugin whose code runs inside
/// Claude Code — can hold or approve one from `tool.call` or `tool.check` before a
/// prompt exists. Either way the person was not asked, and nothing in AgentBar's own
/// record says so. This reads what is installed and enabled, per Claude config dir,
/// and says in a sentence what each plugin can do. It decides nothing and changes
/// nothing.
///
/// Parsing is pure and fed from files; the one thing that runs a process —
/// `claude plugin validate --json`, which reads a mod's hooks the way Claude Code
/// does — is a delegate, cached by install path, version and the hooks file's mtime,
/// with a scan of the module sources as the fallback (marked `Estimated`).
public static class PluginInventory
{
    /// One hook a plugin registers: `tool.call` with `{tool: Bash}`, or a classic
    /// `PreToolUse` with `{matcher: Bash}`.
    public sealed class Event : IEquatable<Event>
    {
        public string Name { get; }
        public IReadOnlyDictionary<string, string> Filter { get; }

        public Event(string name, IReadOnlyDictionary<string, string>? filter = null)
        {
            Name = name;
            Filter = filter ?? new Dictionary<string, string>();
        }

        public Event(string name, string key, string value) : this(name, new Dictionary<string, string> { [key] = value }) { }

        public string? this[string key] => Filter.TryGetValue(key, out var v) ? v : null;

        public bool Equals(Event? other) =>
            other is not null && Name == other.Name && Filter.Count == other.Filter.Count
            && Filter.All(kv => other.Filter.TryGetValue(kv.Key, out var v) && v == kv.Value);

        public override bool Equals(object? obj) => Equals(obj as Event);

        public override int GetHashCode()
        {
            var h = Name.GetHashCode(StringComparison.Ordinal);
            foreach (var kv in Filter.OrderBy(k => k.Key, StringComparer.Ordinal))
                h = HashCode.Combine(h, kv.Key, kv.Value);
            return h;
        }

        public override string ToString() =>
            Filter.Count == 0 ? Name : $"{Name}{{{string.Join(", ", Filter.Select(kv => $"{kv.Key}={kv.Value}"))}}}";
    }

    public enum Kind
    {
        /// `hooks/hooks.json` lists `modules`.
        Mod,
        /// Classic command hooks under `hooks`.
        Hooks,
        /// Neither — skills, commands, an MCP server, an LSP.
        Other,
    }

    public sealed class Plugin
    {
        /// `name@marketplace`, or the directory for one loaded inline.
        public required string Key { get; init; }
        public required string Name { get; init; }
        /// Every config dir that has it enabled.
        public List<string> ConfigDirs { get; init; } = new();
        public required string InstallPath { get; init; }
        public Kind Kind { get; init; }
        public IReadOnlyList<Event> Events { get; init; } = Array.Empty<Event>();
        /// Events read off the module source rather than from Claude Code.
        public bool Estimated { get; init; }
        /// AgentBar's own mod: it observes, and is never counted as answering.
        public bool Ours { get; init; }

        public bool CanAnswer => !Ours && PluginInventory.CanAnswer(Kind, Events);
        public string Sentence => PluginInventory.Sentence(this);
    }

    // MARK: - Classification

    /// The mod events that run before a tool does and may decide it.
    public static readonly IReadOnlySet<string> AnsweringModEvents =
        new HashSet<string> { "tool.check", "tool.call", "classic.PreToolUse", "classic.PermissionRequest" };
    /// The classic hook events whose output can allow or block a call.
    public static readonly IReadOnlySet<string> AnsweringHookEvents = new HashSet<string> { "PreToolUse", "PermissionRequest" };

    public static bool CanAnswer(Kind kind, IEnumerable<Event> events) => kind switch
    {
        Kind.Mod => events.Any(e => AnsweringModEvents.Contains(e.Name)),
        Kind.Hooks => events.Any(e => AnsweringHookEvents.Contains(e.Name)),
        _ => false,
    };

    /// What the plugin can do, in the words of the person it is done to.
    public static string Sentence(Plugin p)
    {
        if (p.Ours) return "observes only — passes every decision through unchanged";
        var phrases = AnsweringPhrases(p.Kind, p.Events);
        if (phrases.Count > 0) return string.Join("; ", phrases);
        return Note(p.Kind, p.Events) ?? (p.Kind == Kind.Other ? "adds no hooks" : "runs hooks");
    }

    /// One phrase per way of answering, in a stable order.
    public static List<string> AnsweringPhrases(Kind kind, IReadOnlyList<Event> events)
    {
        var out_ = new List<string>();
        void Add(string s) { if (!out_.Contains(s)) out_.Add(s); }
        switch (kind)
        {
            case Kind.Mod:
                foreach (var e in events.Where(e => e.Name == "tool.check"))
                    Add($"can approve or refuse {Subject(e["tool"])} without asking you");
                foreach (var e in events.Where(e => e.Name == "classic.PermissionRequest"))
                    Add("can answer Claude Code's permission prompts");
                foreach (var e in events.Where(e => e.Name == "tool.call"))
                    Add($"can hold or refuse {Subject(e["tool"])} before {(e["tool"] is null ? "it runs" : "they run")}");
                foreach (var e in events.Where(e => e.Name == "classic.PreToolUse"))
                    Add($"can allow or block {Subject(e["matcher"])} before {(e["matcher"] is not { } m || IsAll(m) ? "it runs" : "they run")}");
                break;
            case Kind.Hooks:
                foreach (var e in events.Where(e => e.Name == "PermissionRequest"))
                    Add($"runs a hook on {(e["matcher"] is { } m && !IsAll(m) ? $"permission prompts for {m}" : "every permission prompt")}, and that hook can answer it");
                foreach (var e in events.Where(e => e.Name == "PreToolUse"))
                    Add($"runs a hook before {(e["matcher"] is { } m && !IsAll(m) ? $"{m} calls" : "every tool call")} that can allow or block it");
                break;
        }
        return out_;
    }

    /// `Bash` → "Bash commands", `Edit` → "Edit calls", none → "any tool call".
    private static string Subject(string? tool)
    {
        if (tool is null || IsAll(tool)) return "any tool call";
        return tool == "Bash" ? "Bash commands" : $"{tool} calls";
    }

    private static bool IsAll(string matcher) => matcher.Length == 0 || matcher == "*";

    /// For a plugin that cannot answer: the short note beside its name on the "Also
    /// loaded" line. Null when there is nothing worth a word.
    public static string? Note(Kind kind, IReadOnlyList<Event> events)
    {
        switch (kind)
        {
            case Kind.Other: return null;
            case Kind.Hooks: return "runs hooks";
            default:
                var out_ = new List<string>();
                if (events.Any(e => e.Name == "ui.render")) out_.Add("draws in the terminal");
                foreach (var e in events.Where(e => e.Name == "command.run"))
                    if (e["command"] is { } c && !out_.Contains($"adds /{c}")) out_.Add($"adds /{c}");
                if (out_.Count == 0 && events.Any(e => e.Name.StartsWith("session.", StringComparison.Ordinal)
                                                       || e.Name.StartsWith("turn.", StringComparison.Ordinal)))
                    out_.Add("watches the session");
                return out_.Count == 0 ? null : string.Join(", ", out_);
        }
    }

    // MARK: - Reading the files (pure)

    /// `installed_plugins.json`: `{"version":2,"plugins":{"name@mkt":[{"scope","installPath","version"}]}}`.
    /// The user-scope install wins over a project one; anything malformed is skipped.
    public static Dictionary<string, (string Path, string Version)> Registry(string text)
    {
        var out_ = new Dictionary<string, (string, string)>();
        if (JsonText.ParseObject(text)?["plugins"] is not JsonObject plugins) return out_;
        foreach (var (key, value) in plugins)
        {
            var installs = JsonText.Objects(value) ?? new();
            var pick = installs.FirstOrDefault(i => JsonText.Str(i["scope"]) == "user") ?? installs.FirstOrDefault();
            if (JsonText.Str(pick?["installPath"]) is not { Length: > 0 } path) continue;
            out_[key] = (path, JsonText.Str(pick!["version"]) ?? "");
        }
        return out_;
    }

    /// The keys `enabledPlugins` switches on — `true` only, not merely present.
    public static List<string> Enabled(JsonObject settings) =>
        settings["enabledPlugins"] is JsonObject o
            ? o.Where(kv => kv.Value is JsonValue v && v.TryGetValue(out bool b) && b)
                .Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal).ToList()
            : new List<string>();

    /// The directories `env.CLAUDE_CODE_PLUGIN_DIRS` loads inline.
    public static List<string> InlineDirs(JsonObject settings, char? separator = null) =>
        ClaudeModWiring.Entries(JsonText.Str((settings["env"] as JsonObject)?[ClaudeModWiring.EnvKey]), separator);

    /// What a plugin's hooks file says, before any process runs: a mod's module files
    /// (absolute), or a classic plugin's events with their matchers.
    public sealed class HooksFile
    {
        public List<string> Modules { get; } = new();
        public List<Event> Classic { get; } = new();
        public string? Path { get; set; }
    }

    private static JsonObject? ReadObject(string path)
    {
        try { return File.Exists(path) ? JsonText.ParseObject(File.ReadAllBytes(path)) : null; }
        catch { return null; }
    }

    /// `hooks/hooks.json`, or a `hooks` entry in `.claude-plugin/plugin.json` — a
    /// path relative to the plugin, or the hooks object itself.
    public static HooksFile ReadHooksFile(string installPath)
    {
        var candidates = new List<string> { System.IO.Path.Combine(installPath, "hooks", "hooks.json") };
        JsonObject? inline = null;
        if (ReadObject(System.IO.Path.Combine(installPath, ".claude-plugin", "plugin.json")) is { } manifest)
        {
            if (JsonText.Str(manifest["hooks"]) is { } rel)
                candidates.Insert(0, System.IO.Path.GetFullPath(System.IO.Path.Combine(installPath, rel)));
            else if (manifest["hooks"] is JsonObject o)
                inline = o;
        }
        foreach (var path in candidates)
        {
            if (ReadObject(path) is not { } o) continue;
            var file = ParseHooks(o, System.IO.Path.GetDirectoryName(path)!);
            file.Path = path;
            return file;
        }
        return inline is null ? new HooksFile() : ParseHooks(inline, installPath);
    }

    public static HooksFile ParseHooks(JsonObject o, string @base)
    {
        var file = new HooksFile();
        if (o["modules"] is JsonArray modules)
            foreach (var m in modules)
            {
                if (JsonText.Str(m) is not { Length: > 0 } rel) continue;
                file.Modules.Add(System.IO.Path.IsPathFullyQualified(rel) ? rel : System.IO.Path.GetFullPath(System.IO.Path.Combine(@base, rel)));
            }
        if (o["hooks"] is JsonObject hooks)
            foreach (var (eventName, rules) in hooks.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                var list = JsonText.Objects(rules) ?? new();
                if (list.Count == 0) { file.Classic.Add(new Event(eventName)); continue; }
                foreach (var rule in list)
                    file.Classic.Add(JsonText.Str(rule["matcher"]) is { } matcher
                        ? new Event(eventName, "matcher", matcher)
                        : new Event(eventName));
            }
        return file;
    }

    /// The events in `claude plugin validate --json`: each hooks note reads
    /// `./x.mjs hooks: tool.call{tool=Bash}, ui.render{component=Pane}`. Null when
    /// the output is not that shape — the caller then reads the source instead.
    public static List<Event>? ParseValidate(byte[] data)
    {
        if (JsonText.ParseObject(data) is not { } o || JsonText.Objects(o["contents"]) is not { } contents) return null;
        var out_ = new List<Event>();
        var sawHooks = false;
        foreach (var c in contents.Where(c => JsonText.Str(c["type"]) == "hooks"))
        {
            sawHooks = true;
            if (c["notes"] is not JsonArray notes) continue;
            foreach (var note in notes.Select(JsonText.Str).OfType<string>())
            {
                var at = note.IndexOf(" hooks: ", StringComparison.Ordinal);
                if (at < 0) continue;
                foreach (var token in TopLevelSplit(note[(at + " hooks: ".Length)..]))
                    if (ParseEvent(token) is { } e && !out_.Contains(e)) out_.Add(e);
            }
        }
        return sawHooks ? out_ : null;
    }

    /// `a, b{x=1, y=2}, c` → the three, commas inside braces kept.
    private static List<string> TopLevelSplit(string s)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        var depth = 0;
        foreach (var ch in s)
        {
            if (ch == '{') depth++; else if (ch == '}') depth = Math.Max(0, depth - 1);
            if (ch == ',' && depth == 0) { parts.Add(current.ToString()); current.Clear(); }
            else current.Append(ch);
        }
        parts.Add(current.ToString());
        return parts.Select(p => p.Trim(' ', '\t')).Where(p => p.Length > 0).ToList();
    }

    /// `tool.call{tool=Bash}` → the event and its filter.
    private static Event? ParseEvent(string token)
    {
        var open = token.IndexOf('{');
        if (open < 0) return token.Length == 0 ? null : new Event(token);
        var name = token[..open];
        var body = token[(open + 1)..].Replace("}", "");
        var filter = new Dictionary<string, string>();
        foreach (var pair in TopLevelSplit(body))
        {
            var kv = pair.Split('=', 2).Select(x => x.Trim(' ', '"', '\'')).ToArray();
            if (kv.Length == 2) filter[kv[0]] = kv[1];
        }
        return name.Length == 0 ? null : new Event(name, filter);
    }

    private static readonly Regex OnCall = new(
        @"\bon\(\s*[""']([A-Za-z][A-Za-z0-9_.]*)[""']\s*(?:,\s*\{([^{}]*)\})?", RegexOptions.CultureInvariant);

    /// The fallback: `on("tool.call", { tool: "Bash" }, …)` read straight off the
    /// module source. Claude Code reads the same calls from source, which is why a mod
    /// has to spell them literally — but this is a guess at what it reads, so the
    /// caller marks the result estimated.
    public static List<Event> ScanSource(string text)
    {
        var out_ = new List<Event>();
        foreach (Match m in OnCall.Matches(text))
        {
            var filter = new Dictionary<string, string>();
            if (m.Groups[2].Success)
                foreach (var pair in m.Groups[2].Value.Split(','))
                {
                    var kv = pair.Split(':', 2).Select(x => x.Trim(' ', '\t', '\n', '\r', '"', '\'')).ToArray();
                    if (kv.Length == 2 && kv[0].Length > 0) filter[kv[0]] = kv[1];
                }
            var e = new Event(m.Groups[1].Value, filter);
            if (!out_.Contains(e)) out_.Add(e);
        }
        return out_;
    }

    // MARK: - Putting it together

    /// Runs `claude plugin validate --json <path>` and hands back its stdout.
    public delegate byte[]? Validator(string path);

    /// Every enabled plugin across `configDirs`, one entry per plugin however many
    /// dirs enable it. `validate` null reads sources only (and whatever the cache
    /// already holds) — what Diagnostics uses, so a launch never spawns `claude`.
    public static List<Plugin> Inventory(IEnumerable<string> configDirs, Validator? validate, char? separator = null)
    {
        var byKey = new Dictionary<string, Plugin>();
        var order = new List<string>();
        foreach (var dir in configDirs)
        {
            var settings = ReadObject(System.IO.Path.Combine(dir, "settings.json")) ?? new JsonObject();
            var registryPath = System.IO.Path.Combine(dir, "plugins", "installed_plugins.json");
            Dictionary<string, (string Path, string Version)> installed;
            try { installed = File.Exists(registryPath) ? Registry(File.ReadAllText(registryPath)) : new(); }
            catch { installed = new(); }
            var found = new List<(string Key, string Name, string Path, string Version)>();
            foreach (var key in Enabled(settings))
            {
                // Built-in plugins are not in the registry and have no files to read.
                if (!installed.TryGetValue(key, out var hit)) continue;
                var at = key.IndexOf('@');
                found.Add((key, at < 0 ? key : key[..at], hit.Path, hit.Version));
            }
            foreach (var path in InlineDirs(settings, separator))
                found.Add((path, InlineName(path), path, ""));
            foreach (var f in found)
            {
                if (byKey.TryGetValue(f.Key, out var known))
                {
                    if (!known.ConfigDirs.Contains(dir)) known.ConfigDirs.Add(dir);
                    continue;
                }
                byKey[f.Key] = MakePlugin(f.Key, f.Name, f.Path, f.Version, dir, validate);
                order.Add(f.Key);
            }
        }
        return order.Select(k => byKey[k]).ToList();
    }

    /// An inline plugin's name: its manifest's, else the directory's.
    public static string InlineName(string path)
    {
        if (ReadObject(System.IO.Path.Combine(path, ".claude-plugin", "plugin.json")) is { } o
            && JsonText.Str(o["name"]) is { Length: > 0 } name)
            return name;
        return System.IO.Path.GetFileName(path.TrimEnd('/', '\\'));
    }

    private static Plugin MakePlugin(string key, string name, string path, string version, string dir, Validator? validate)
    {
        var file = ReadHooksFile(path);
        var ours = PathText.Mentions(path, ClaudeModWiring.Marker);
        if (file.Modules.Count == 0)
            return new Plugin
            {
                Key = key, Name = name, ConfigDirs = new() { dir }, InstallPath = path,
                Kind = file.Classic.Count == 0 ? Kind.Other : Kind.Hooks, Events = file.Classic,
                Estimated = false, Ours = ours,
            };
        var (events, estimated) = ModEvents(path, version, file, validate);
        return new Plugin
        {
            Key = key, Name = name, ConfigDirs = new() { dir }, InstallPath = path, Kind = Kind.Mod,
            Events = events, Estimated = estimated, Ours = ours,
        };
    }

    /// Validated results, in memory for the app's lifetime. Keyed so an update (a new
    /// version, or the hooks file touched) is read again.
    private static readonly ConcurrentDictionary<string, List<Event>> Cache = new();

    /// Validated events from the cache or a fresh run; the source scan otherwise.
    private static (List<Event> Events, bool Estimated) ModEvents(string path, string version, HooksFile file, Validator? validate)
    {
        double mtime = 0;
        try { if (file.Path is { } p) mtime = new DateTimeOffset(File.GetLastWriteTimeUtc(p)).ToUnixTimeMilliseconds() / 1000.0; }
        catch { /* 0 */ }
        var cacheKey = $"{path}|{version}|{mtime}";
        if (Cache.TryGetValue(cacheKey, out var hit)) return (hit, false);
        if (validate?.Invoke(path) is { } data && ParseValidate(data) is { } validated)
        {
            Cache[cacheKey] = validated;
            return (validated, false);
        }
        var events = new List<Event>();
        foreach (var module in file.Modules)
        {
            string text;
            try { text = File.ReadAllText(module); } catch { continue; }
            foreach (var e in ScanSource(text)) if (!events.Contains(e)) events.Add(e);
        }
        return (events, true);
    }

    // MARK: - The live machine

    /// Every Claude config dir worth reading: the ones the installer wires and every
    /// `.claude` / `.claude-*` directory in the home, each once.
    public static List<string> LiveConfigDirs(string? home = null, IReadOnlyDictionary<string, string>? environment = null)
    {
        home ??= AgentBarHome.RealHome;
        environment ??= WiringEnvironment.ProcessEnvironment();
        var wired = HookInstaller.ClaudeConfigDirs(new HookInstaller.Context { Home = home, Environment = environment });
        List<string> all;
        try
        {
            all = Directory.EnumerateDirectories(home)
                .Where(d => Path.GetFileName(d) == ".claude" || Path.GetFileName(d).StartsWith(".claude-", StringComparison.Ordinal))
                .OrderBy(d => d, StringComparer.Ordinal).ToList();
        }
        catch { all = new List<string>(); }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return wired.Concat(all).Where(Directory.Exists)
            .Where(d => seen.Add((PathText.RealPath(d) ?? Path.GetFullPath(d)).TrimEnd('/', '\\'))).ToList();
    }

    /// `claude plugin validate --json`, found the way a terminal finds it, with a
    /// deadline: a hung CLI must cost ten seconds, never the page.
    public static readonly Validator LiveValidator = path =>
    {
        var env = WiringEnvironment.ProcessEnvironment();
        if (HookInstaller.ResolveClaude(AgentBarHome.RealHome, env) is not { } claude) return null;
        var out_ = ProcessRunner.Run(claude, new[] { "plugin", "validate", "--json", path }, Path.GetTempPath(), TimeSpan.FromSeconds(10));
        return out_ is null ? null : Encoding.UTF8.GetBytes(out_);
    };

    /// The whole inventory, off the calling thread.
    public static Task<List<Plugin>> Load() => Task.Run(() => Inventory(LiveConfigDirs(), LiveValidator));
}
