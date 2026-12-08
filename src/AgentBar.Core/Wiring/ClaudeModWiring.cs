using System.Text.Json.Nodes;
using AgentBar.Core.Home;

namespace AgentBar.Core.Wiring;

/// How the AgentBar Claude Code mod gets loaded: one entry in
/// `env.CLAUDE_CODE_PLUGIN_DIRS` of a Claude config dir's `settings.json` — the
/// absolute path of `~/.agentbar/mods/claude`, beside whatever plugin directories
/// the person lists there themselves.
///
/// The list is separated by the platform's path-list separator, the way Node's
/// `path.delimiter` reads it: `;` on Windows (where `C:` already holds a colon), `:`
/// elsewhere. Every function takes it as an optional argument so the shared fixture,
/// written with `:`, holds on any OS.
///
/// Pure, so the promises are tests: the person's own entries survive in order, a
/// second wiring changes nothing, wiring and unwiring gives back the object it
/// started from, and a value that is not what Claude Code reads (an `env` that is
/// not an object, a list where a string belongs) is refused, never "repaired".
///
/// An integration, not an agent: `claude-mod` is in `Diagnostics.Integrations` and
/// never an agent, and it is off until somebody switches it on
/// (`WiringPrefs.DefaultOff`).
public static class ClaudeModWiring
{
    public const string Id = "claude-mod";
    public const string EnvKey = "CLAUDE_CODE_PLUGIN_DIRS";
    /// What says an entry is ours. Any AgentBar mod directory counts, so an entry
    /// left by another copy's home (or an older layout) is replaced, not doubled.
    public const string Marker = "/.agentbar/mods/";
    /// The first Claude Code that loads a directory named in `CLAUDE_CODE_PLUGIN_DIRS`.
    public const string MinimumVersion = "2.1.287";

    public static char DefaultSeparator => Path.PathSeparator;

    public enum Plan { Unchanged, Write, Refused }

    /// What a transform decided, and for a refusal, why.
    public readonly record struct Outcome(Plan Plan, string? Why, JsonObject Root);

    /// `root` with our directory in `env.CLAUDE_CODE_PLUGIN_DIRS`: the person's own
    /// entries first and untouched, any AgentBar mod entry dropped, ours last.
    public static Outcome Wired(JsonObject root, string modDir, char? separator = null)
    {
        var sep = separator ?? DefaultSeparator;
        JsonObject env;
        // Absent is a fresh `env`; anything else that is not an object — `null`
        // included — is the person's value, and not ours to replace.
        if (!root.TryGetPropertyValue("env", out var envNode)) env = new JsonObject();
        else if (envNode is JsonObject e) env = (JsonObject)e.DeepClone();
        else return new Outcome(Plan.Refused, "`env` is not an object", root);

        string? current;
        if (!env.TryGetPropertyValue(EnvKey, out var value)) current = null;
        else if (JsonText.Str(value) is { } s) current = s;
        else return new Outcome(Plan.Refused, $"`env.{EnvKey}` is not a string", root);

        var theirs = Entries(current, sep).Where(x => !PathText.Mentions(x, Marker));
        var next = string.Join(sep, theirs.Append(PathText.Forward(modDir)));
        if (next == current) return new Outcome(Plan.Unchanged, null, root);
        env[EnvKey] = next;
        var out_ = (JsonObject)root.DeepClone();
        out_["env"] = env;
        return new Outcome(Plan.Write, null, out_);
    }

    /// `root` without any AgentBar mod entry; an emptied key goes, and an `env` left
    /// empty goes with it. Nothing of ours is `Unchanged` — never a rewrite.
    public static Outcome Unwired(JsonObject root, char? separator = null)
    {
        var sep = separator ?? DefaultSeparator;
        if (root["env"] is not JsonObject envNode || JsonText.Str(envNode[EnvKey]) is not { } current)
            return new Outcome(Plan.Unchanged, null, root);
        var all = Entries(current, sep);
        var theirs = all.Where(x => !PathText.Mentions(x, Marker)).ToList();
        if (theirs.Count == all.Count) return new Outcome(Plan.Unchanged, null, root);
        var out_ = (JsonObject)root.DeepClone();
        var env = (JsonObject)out_["env"]!;
        if (theirs.Count == 0) env.Remove(EnvKey); else env[EnvKey] = string.Join(sep, theirs);
        if (env.Count == 0) out_.Remove("env");
        return new Outcome(Plan.Write, null, out_);
    }

    /// The separated list, blanks dropped (`a::b` is two directories, not three).
    public static List<string> Entries(string? value, char? separator = null)
    {
        var sep = separator ?? DefaultSeparator;
        return (value ?? "").Split(sep, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim(' ', '\t')).Where(s => s.Length > 0).ToList();
    }

    /// Whether this config already loads our mod.
    public static bool IsWired(JsonObject root, char? separator = null)
    {
        if (root["env"] is not JsonObject env || JsonText.Str(env[EnvKey]) is not { } value) return false;
        return Entries(value, separator).Any(x => PathText.Mentions(x, Marker));
    }

    /// When the mod last wrote anything: the newest `mods.d/*.json` mtime, in Unix
    /// seconds. A file that does not parse still counts — the mod wrote it, which is
    /// the question.
    public static double? NewestReport(string? dir = null)
    {
        dir ??= AgentBarHome.PathOf("mods.d");
        try
        {
            var times = Directory.EnumerateFiles(dir, "*.json")
                .Select(f => (double)new DateTimeOffset(File.GetLastWriteTimeUtc(f)).ToUnixTimeMilliseconds() / 1000)
                .ToList();
            return times.Count == 0 ? null : times.Max();
        }
        catch { return null; }
    }

    // MARK: - The version gate

    /// Numeric dotted comparison; anything after the numbers (`-beta`) is ignored.
    /// Negative, zero or positive, like `CompareTo`.
    public static int Compare(string a, string b)
    {
        static int[] Parts(string s)
        {
            // The first run of digits and dots, as Swift's split does.
            var start = 0;
            while (start < s.Length && !(char.IsDigit(s[start]) || s[start] == '.')) start++;
            var end = start;
            while (end < s.Length && (char.IsDigit(s[end]) || s[end] == '.')) end++;
            return s[start..end].Split('.', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => int.TryParse(p, out var n) ? n : 0).ToArray();
        }
        var x = Parts(a);
        var y = Parts(b);
        for (var i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            var l = i < x.Length ? x[i] : 0;
            var r = i < y.Length ? y[i] : 0;
            if (l != r) return l < r ? -1 : 1;
        }
        return 0;
    }

    /// False only for a Claude Code known to be too old. Unknown is not a reason to
    /// refuse: the setting is an environment variable an older build simply ignores.
    public static bool Supports(string? version) =>
        string.IsNullOrEmpty(version) || Compare(version, MinimumVersion) >= 0;

    /// `2.1.289` out of `claude --version`'s `2.1.289 (Claude Code)`.
    public static string? ParseVersion(string output) =>
        output.Split(new[] { ' ', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(t => char.IsDigit(t[0]) && t.Contains('.'));

    /// The Claude Code a native install keeps under
    /// `%USERPROFILE%\.local\share\claude\versions\<version>` (the same layout as on
    /// macOS), newest first; else the version Claude Code's updater recorded in a
    /// config dir's `.last-update-result.json`. `ClaudeQuota.installedCLIVersion`.
    public static string? InstalledCLIVersion(string? home = null)
    {
        home ??= AgentBarHome.RealHome;
        try
        {
            var versions = Path.Combine(home, ".local", "share", "claude", "versions");
            if (Directory.Exists(versions))
            {
                var newest = Directory.EnumerateFileSystemEntries(versions).Select(Path.GetFileName)
                    .Where(n => !string.IsNullOrEmpty(n) && char.IsDigit(n![0]))
                    .Select(n => n!)
                    .OrderBy(n => n, Comparer<string>.Create(Compare)).LastOrDefault();
                if (newest is not null) return newest;
            }
            foreach (var dir in Directory.EnumerateDirectories(home)
                         .Where(d => Path.GetFileName(d) == ".claude"
                                     || Path.GetFileName(d).StartsWith(".claude-", StringComparison.Ordinal))
                         .OrderBy(d => d, StringComparer.Ordinal))
            {
                var marker = Path.Combine(dir, ".last-update-result.json");
                if (!File.Exists(marker)) continue;
                var o = JsonText.ParseObject(File.ReadAllText(marker));
                if (JsonText.Str(o?["version_to"]) is { } to) return to;
                if (JsonText.Str(o?["version_from"]) is { } from) return from;
            }
        }
        catch { /* could not tell */ }
        return null;
    }
}
