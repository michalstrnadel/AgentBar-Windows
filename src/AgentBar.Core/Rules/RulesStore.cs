using System.Diagnostics;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentBar.Core.Games;
using AgentBar.Core.Home;
using AgentBar.Core.Json;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Rules;

/// The preferences the decisions area keeps. On macOS they were UserDefaults keys; here
/// the host hands in its store at launch (the app's settings), and until it does — in
/// tests, in a tool — they live in memory. Missing keys read as their defaults.
public static class DecisionPrefs
{
    public static IPrefsStore Store { get; set; } = new MemoryPrefs();
}

/// The rules a human wrote down, in `%USERPROFILE%\.agentbar\rules.json`.
///
/// This file is the one place in AgentBar where a decision can be made without a
/// click, so two properties matter more than convenience:
///
/// - **It is a document the person owns.** Hand-editable, no counters written back
///   into it, no field AgentBar mutates behind their back. How often a rule fired
///   is derived from the ledger (`DecisionLedger`), which is the audit — the rules
///   file is the intent.
/// - **It is all-or-nothing.** One malformed rule refuses the whole file rather
///   than applying the rest. A policy file that is half in force is worse than one
///   that is not in force at all: the person believes they wrote four rules, three
///   are running, and nothing on screen says which. A refusal is loud —
///   `Diagnostics` names the file and the reason — and every prompt simply comes
///   back to the human, which is where the product lives without rules anyway.
public static class RulesStore
{
    public static string FileUrl => AgentBarHome.PathOf("rules.json");

    /// The master switch. On by default and inert by default: with no rules file
    /// there is nothing to fire, so "on" costs nothing and the switch exists to
    /// stop everything at once without deleting what you wrote.
    public static bool Enabled
    {
        get => DecisionPrefs.Store.GetBool("rulesEnabled") ?? true;
        set => DecisionPrefs.Store.SetBool("rulesEnabled", value);
    }

    /// Off, watching, or answering. The middle one is the whole reason this is three
    /// states and not a checkbox: a rule that **approves** cannot be checked by reading
    /// it — you find out whether it matched what you pictured by watching it not answer
    /// for a week. Everything that enforces anything gets this, and an approving rule is
    /// the one thing in AgentBar that does.
    public enum Mode { On, Watch, Off }

    public static string Raw(this Mode m) => m switch { Mode.On => "on", Mode.Watch => "watch", _ => "off" };

    public static Mode? ParseMode(string? s) => s switch { "on" => Mode.On, "watch" => Mode.Watch, "off" => Mode.Off, _ => null };

    public static string Title(this Mode m) => m switch
    {
        Mode.On => "Answering",
        Mode.Watch => "Watching",
        _ => "Off",
    };

    /// What it does when a matching request arrives.
    public static string Explanation(this Mode m) => m switch
    {
        Mode.On => "Answers, and writes down that it did.",
        Mode.Watch => "Answers nothing — writes down what it would have done, so you can check it before trusting it.",
        _ => "Does nothing at all. Still here.",
    };

    public static readonly IReadOnlyList<Mode> AllModes = new[] { Mode.On, Mode.Watch, Mode.Off };

    // MARK: - One rule

    public sealed record Rule
    {
        public string Id { get; init; } = "";
        public double Created { get; init; }
        /// allow | deny
        public string Decision { get; init; } = "";
        /// The agent id this applies to; empty means any.
        public string Agent { get; init; } = "";
        /// The ledger's normalised key — `DecisionLedger.Shape(of:)`. Deliberately the
        /// same vocabulary: a second one would be a second thing to keep in sync, and
        /// this one already excludes arguments, paths and URLs.
        public string Shape { get; init; } = "";
        /// The working directory this applies in. Empty means anywhere, which is legal
        /// only for a denial — see `Validate`.
        public string Cwd { get; init; } = "";
        public string Note { get; init; } = "";
        /// What a **denying** rule says to the agent when it refuses — "use pnpm in this
        /// repo". `Note` is the person's own memo and never leaves the file; this one is
        /// sent, which is why it is a separate field and not a reuse: a note written as a
        /// reminder to yourself must not start arriving in an agent's context because a
        /// release changed what the field meant. Legal only on a denial.
        public string Tell { get; init; } = "";
        public Mode Mode { get; init; } = Mode.On;

        /// Set when `mode` was present and unreadable, so `Validate` can name it.
        public string? BadMode { get; init; }
        /// A text field that was present and not text, so `Validate` can name it.
        public string? BadField { get; init; }

        public bool IsAllow => Decision == "allow";
        /// Only an `on` rule ever writes an answer.
        public bool Answers => Mode == Mode.On;

        public Rule() { }

        public Rule(string id, string decision, string shape, string cwd = "", string agent = "",
                    string note = "", string tell = "", Mode mode = Mode.On, double? created = null)
        {
            Id = id; Decision = decision; Shape = shape; Cwd = cwd; Agent = agent;
            Note = note; Tell = tell; Mode = mode;
            Created = created ?? Session.UnixNow();
        }

        public JsonObject Json() => new()
        {
            ["id"] = Id, ["created"] = (long)Created, ["decision"] = Decision, ["agent"] = Agent,
            ["shape"] = Shape, ["cwd"] = Cwd, ["note"] = Note, ["tell"] = Tell, ["mode"] = Mode.Raw(),
        };

        /// A string field as the macOS reader sees it: `JSONSerialization` drops one
        /// leading U+FEFF from every string (it reads it as a byte-order mark), so
        /// `"\ufeffr"` is the id `r` there. Read any other way, two ids would be one
        /// rule to the app on one platform and two on the other — and `"\ufeff/w"`
        /// a relative directory here and `/w` there. The rules file is shared with the
        /// CLI and the fixtures, so the reading is the same everywhere.
        private static string? Text(JsonElement o, string key)
        {
            var s = JsonRead.AsString(JsonRead.Get(o, key));
            return s is not null && s.StartsWith('\uFEFF') ? s[1..] : s;
        }

        /// Null when `id`, `decision` or `shape` is missing or not text.
        public static Rule? FromJson(JsonElement o)
        {
            if (o.ValueKind != JsonValueKind.Object) return null;
            if (Text(o, "id") is not { } id || Text(o, "decision") is not { } decision
                || Text(o, "shape") is not { } shape)
                return null;
            // An unreadable `mode` is not defaulted to `on`: a file somebody edited by
            // hand and got wrong must not silently start answering. `Validate` turns
            // this into a refusal of the whole file.
            var rawMode = JsonRead.Get(o, "mode");
            Mode mode;
            string? badMode = null;
            if (rawMode is null) mode = Mode.On;
            else if (ParseMode(Text(o, "mode")) is { } m) mode = m;
            else
            {
                mode = Mode.Off;
                badMode = Text(o, "mode") ?? "(not a string)";
            }
            // Present and not text is not "empty": `"agent": 5` read as "" was an
            // approval for EVERY agent, and `"cwd": null` a denial for every directory.
            var badField = new[] { "agent", "cwd", "note", "tell" }
                .FirstOrDefault(k => JsonRead.Get(o, k) is { } v && v.ValueKind != JsonValueKind.String);
            return new Rule
            {
                Id = id,
                Decision = decision,
                Shape = shape,
                // A hand-edited `created` of NaN or `1e19` would overflow the next time the
                // file is written; a time that is not one reads as none.
                Created = Session.PlausibleTime(JsonRead.Get(o, "created")),
                Agent = Text(o, "agent") ?? "",
                Cwd = Text(o, "cwd") ?? "",
                Note = Text(o, "note") ?? "",
                Tell = Text(o, "tell") ?? "",
                Mode = mode,
                BadMode = badMode,
                BadField = badField,
            };
        }
    }

    // MARK: - Reading

    /// What the file says. `None` is the ordinary state — most people have no rules —
    /// and is not an error.
    public abstract record Load
    {
        public sealed record NoFile : Load;
        public sealed record Rules(IReadOnlyList<Rule> List) : Load
        {
            public bool Equals(Rules? other) => other is not null && List.SequenceEqual(other.List);
            public override int GetHashCode() => List.Count;
        }
        /// The file exists and cannot be trusted. The string is shown to the person.
        public sealed record Invalid(string Why) : Load;

        public static readonly Load None = new NoFile();

        public IReadOnlyList<Rule> RuleList => this is Rules r ? r.List : Array.Empty<Rule>();
    }

    /// The version this build writes and the only one it will read. A file from a newer
    /// AgentBar is refused rather than half-understood: unknown fields could be the ones
    /// that narrow a rule.
    public const int Version = 1;

    private const string Where = "~/.agentbar/rules.json";

    public static Load LoadFile(string? path = null)
    {
        path ??= FileUrl;
        if (!File.Exists(path)) return Load.None;
        byte[] data;
        try { data = File.ReadAllBytes(path); }
        catch (IOException) { return new Load.Invalid($"{Where} could not be read."); }
        catch (UnauthorizedAccessException) { return new Load.Invalid($"{Where} could not be read."); }
        return Parse(data);
    }

    public static Load Parse(byte[] data)
    {
        // A string the reader cannot turn into text (half a surrogate pair, `"\ud800"`)
        // throws from deep inside the reader. Any throw here is a file nobody can trust,
        // never a file read as far as it went.
        try { return ParseChecked(data); }
        catch (InvalidOperationException) { return new Load.Invalid($"{Where} is not valid JSON."); }
        catch (FormatException) { return new Load.Invalid($"{Where} is not valid JSON."); }
        catch (ArgumentException) { return new Load.Invalid($"{Where} is not valid JSON."); }
    }

    private static Load ParseChecked(byte[] data)
    {
        // A trailing comma is not JSON, whatever a lenient reader says: the CLI refused
        // the file while the app applied it.
        using var doc = JsonRead.Parse(data);
        var body = data.AsSpan();
        if (body.Length >= 3 && body[0] == 0xEF && body[1] == 0xBB && body[2] == 0xBF) body = body[3..];
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object || StrictJSON.HasTrailingComma(body))
            return new Load.Invalid($"{Where} is not valid JSON.");
        var o = doc.RootElement;
        // `1e400` is valid JSON text and no number at all; the macOS reader refuses the
        // file, so this one does too rather than reading it as infinity.
        if (!AllNumbersFinite(o)) return new Load.Invalid($"{Where} is not valid JSON.");
        // Exactly the number 1: `1.5` and `true` are not 1, to the CLI or to any other
        // JSON reader.
        var v = JsonRead.Get(o, "v");
        if (v is not { ValueKind: JsonValueKind.Number } n || !n.TryGetDouble(out var d) || d != Version)
        {
            var said = v switch
            {
                { ValueKind: JsonValueKind.True } => "true",
                { ValueKind: JsonValueKind.False } => "false",
                { ValueKind: JsonValueKind.Number } num => num.GetRawText(),
                _ => "none",
            };
            return new Load.Invalid($"{Where} says version {said}; this AgentBar reads version {Version}.");
        }
        // A key written twice is two answers to one question, and JSON readers do not
        // agree which one wins. A rule that says `"decision": "deny"` and then
        // `"decision": "allow"` would be applied as one and listed as the other.
        if (StrictJSON.RepeatedKey(body) is { } key)
            return new Load.Invalid($"{Where} repeats the key `{key}` inside one object.");
        if (JsonRead.ObjectArray(JsonRead.Get(o, "rules")) is not { } list)
            return new Load.Invalid($"{Where} has no `rules` list.");
        var output = new List<Rule>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < list.Count; i++)
        {
            if (Rule.FromJson(list[i]) is not { } rule)
                return new Load.Invalid($"Rule {i + 1} in {Where} is missing `id`, `decision` or `shape`.");
            if (Validate(rule, i, seen) is { } reason) return new Load.Invalid(reason);
            seen.Add(rule.Id);
            output.Add(rule);
        }
        return new Load.Rules(output);
    }

    private static bool AllNumbersFinite(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Number => e.TryGetDouble(out var d) && double.IsFinite(d),
        JsonValueKind.Object => e.EnumerateObject().All(p => AllNumbersFinite(p.Value)),
        JsonValueKind.Array => e.EnumerateArray().All(AllNumbersFinite),
        _ => true,
    };

    /// Why a rule is refused. Returns null when it is fine.
    public static string? Validate(Rule r, int index, IReadOnlySet<string> seen)
    {
        var where = $"Rule {index + 1} ({(r.Id.Length == 0 ? "no id" : r.Id)}) in {Where}";
        if (r.BadField is { } field) return $"{where} has a `{field}` that is not text.";
        if (r.Id.Length == 0) return $"{where} has an empty `id`.";
        if (seen.Contains(r.Id)) return $"{where} repeats an `id` used above.";
        if (r.Decision != "allow" && r.Decision != "deny")
            return $"{where} says `decision: {r.Decision}`; it must be \"allow\" or \"deny\".";
        if (r.Shape.Length == 0) return $"{where} has an empty `shape`.";
        // The asymmetry is the whole safety posture: refusing more is always safe,
        // approving more is not. A denial may cover every repository on the machine; an
        // approval names one.
        // One wildcard among tool names, for one purpose: refusing every tool of an MCP
        // server. (A `*` in `edit:src/*.cs` is the shape's own spelling.)
        if (r.Shape.StartsWith("tool:", StringComparison.Ordinal) && r.Shape.Contains('*'))
        {
            if (RuleEngine.ServerPrefix(r.Shape) is null)
                return $"{where} has a `*` in its tool name; the only one allowed is a whole MCP server, `tool:mcp__<server>__*`.";
            if (r.IsAllow)
                return $"{where} approves a whole MCP server. Only a denial may cover tools nobody has seen yet.";
        }
        if (r.IsAllow && r.Cwd.Length == 0)
            return $"{where} approves without naming a directory. An approving rule must name one; only a denial may apply everywhere.";
        // Absolute: `/x/repo` as on macOS and Linux, or — on Windows — `C:\x\repo` and
        // `\\server\share\repo`. A drive-relative `C:repo` or a rooted `\repo` names a
        // place that depends on state nobody sees, and is not absolute.
        if (r.Cwd.Length != 0 && !RulePath.IsAbsoluteKind(RulePath.KindOf(r.Cwd)))
            return $"{where} has a `cwd` that is not an absolute path.";
        // Refused rather than tidied, like everything else here. `/x/repo/` and
        // `/x/repo/../other` name somewhere the person did not write down plainly, and
        // rewriting either behind their back would make the file say one thing and the
        // engine do another.
        if (r.Cwd.Length != 0 && NormalisedCwd(r.Cwd) != r.Cwd)
            return $"{where} has a `cwd` that is not written plainly — no trailing `/`, `//`, `.` or `..`. Write it as {NormalisedCwd(r.Cwd)}.";
        if (r.IsAllow && r.Tell.Trim().Length != 0)
            return $"{where} approves and carries `tell`; only a denial says anything to the agent.";
        if (r.BadMode is { } bad)
            return $"{where} says `mode: {bad}`; it must be \"on\", \"watch\" or \"off\".";
        return null;
    }

    /// An absolute path written the one way it is compared: no empty, `.` or `..`
    /// components and no trailing separator. Purely textual — links are not followed,
    /// because the engine sees the directory the agent reports, not the one the disk
    /// resolves it to. A POSIX path keeps its `/`; a Windows one is written with `\`
    /// (`C:\x\repo`, the root as `C:\`, `\\server\share\repo`), the way Windows writes it
    /// and the way an agent on Windows reports its directory.
    public static string NormalisedCwd(string path)
    {
        switch (RulePath.KindOf(path))
        {
            case RulePath.Kind.Drive:
            case RulePath.Kind.Unc:
                var lexical = RulePath.Lexical(path) ?? path;
                var back = lexical.Replace('/', '\\');
                return back.Length == 2 && back[1] == ':' ? back + "\\" : back;
            default:
                var output = new List<string>();
                foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
                {
                    switch (part)
                    {
                        case ".": continue;
                        case "..": if (output.Count > 0) output.RemoveAt(output.Count - 1); break;
                        default: output.Add(part); break;
                    }
                }
                return "/" + string.Join("/", output);
        }
    }

    /// `LoadFile()` memoised on `(mtime, size)`, the same way `DecisionLedger.Cached()`
    /// is: the engine is asked about every pending request on every directory event and
    /// every two-second poll, and none of those is a reason to re-read a file that has
    /// not changed.
    public static Load Cached(string? path = null)
    {
        path ??= FileUrl;
        var stamp = Stamp(path);
        Load load;
        bool edited;
        lock (CacheLock)
        {
            if (_cache is { } c && c.Path == path && c.Stamp == stamp) return c.Load;
            // The file moved since the last read — not the first read of this launch.
            edited = _cache?.Path == path;
            load = LoadFile(path);
            _cache = (path, stamp, load);
        }
        // A hand edit that breaks the file switches every rule off, deny rules included,
        // and that must not wait for a relaunch to be visible: the host re-runs
        // Diagnostics, whose failure count is the badge on the menu's Diagnostics row.
        if (edited && path == FileUrl)
        {
            if (load is Load.Invalid inv)
                Trace.WriteLine($"AgentBar: rules.json is invalid, so no rule answers anything: {inv.Why}");
            FileChanged?.Invoke(load);
        }
        return load;
    }

    /// Raised (on the caller's thread) when the real rules file was re-read after an
    /// edit. The host re-runs Diagnostics from here.
    public static event Action<Load>? FileChanged;

    private static readonly object CacheLock = new();
    private static (string Path, (long, long) Stamp, Load Load)? _cache;

    internal static (long, long) Stamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? (info.LastWriteTimeUtc.Ticks, info.Length) : (0, 0);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return (0, 0);
        }
    }

    // MARK: - Writing

    private static readonly JsonSerializerOptions Pretty = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// Keys sorted, the way the macOS app writes the file, so a diff of a hand edit
    /// against a save is only what changed.
    internal static JsonNode? Sorted(JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => KeyValuePair.Create(kv.Key, Sorted(kv.Value?.DeepClone())))),
        JsonArray a => new JsonArray(a.Select(x => Sorted(x?.DeepClone())).ToArray()),
        _ => node?.DeepClone(),
    };

    public static bool Save(IReadOnlyList<Rule> rules, string? path = null)
    {
        path ??= FileUrl;
        var body = new JsonObject { ["v"] = Version, ["rules"] = new JsonArray(rules.Select(r => (JsonNode)r.Json()).ToArray()) };
        var text = Sorted(body)!.ToJsonString(Pretty);
        try
        {
            var dir = Path.GetDirectoryName(path)!;
            System.IO.Directory.CreateDirectory(dir);
            var tmp = Path.Combine(dir, $"{Path.GetFileName(path)}.{Environment.ProcessId}.tmp");
            File.WriteAllText(tmp, text);
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine($"AgentBar: rules not written to {path}: {e.Message}");
            return false;
        }
    }

    /// One rule into the file: replacing the rule with its id, or appended when there is
    /// none. The whole of "edit" — the sheet that wrote the rule does not need to know
    /// which it is doing, and neither does "Let it answer".
    ///
    /// A file that does not load is not an empty one: it is the person's own text with
    /// a mistake in it, and every rule in it is switched off until they fix it. Saving
    /// over it would turn one typo into every rule gone, so a rule written while the
    /// file is broken is refused and the file is left as it is.
    public static bool Put(Rule rule, string? path = null)
    {
        var current = LoadFile(path);
        if (current is Load.Invalid) return false;
        var all = current.RuleList.ToList();
        var i = all.FindIndex(r => r.Id == rule.Id);
        if (i >= 0) all[i] = rule; else all.Add(rule);
        return Save(all, path);
    }

    /// One rule changed or removed, against the file as it is now rather than the copy a
    /// view drew a minute ago: a rule added by hand since then must not be written over
    /// by switching another one off. A broken file is refused the way `Put` refuses it.
    /// `change` returning null removes the rule.
    public static bool Edit(string id, Func<Rule, Rule?> change, string? path = null)
    {
        var current = LoadFile(path);
        if (current is Load.Invalid) return false;
        var all = current.RuleList.ToList();
        var i = all.FindIndex(r => r.Id == id);
        if (i < 0) return false;
        if (change(all[i]) is { } changed) all[i] = changed; else all.RemoveAt(i);
        return Save(all, path);
    }

    /// Short, readable, and unique enough for a file a person edits by hand.
    public static string NewId() =>
        "r-" + Random.Shared.Next(0, 0x100_0000).ToString("x6", CultureInfo.InvariantCulture);
}
