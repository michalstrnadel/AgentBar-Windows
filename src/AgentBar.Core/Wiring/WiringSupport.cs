using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentBar.Core.Wiring;

/// Where AgentBar's own state lives: `%USERPROFILE%\.agentbar`, unless
/// `AGENTBAR_HOME` names another directory (`AgentBarHome.swift`).
///
/// A stand-in owned by the wiring units: the store that owns `AgentBarHome` proper is
/// being ported elsewhere, and the installer, Diagnostics and the prefs only need
/// the root. Same rules: only a fully qualified override counts, and it applies to
/// the real home only, so a test that hands a function a temporary home means that
/// home whatever the process environment says. A copy running under the override is
/// a **sandbox** and wires nothing (`HookInstaller`).
public static class WiringHome
{
    public const string Variable = "AGENTBAR_HOME";

    /// The real profile directory.
    public static string RealHome { get; } =
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// The override in `environment`, if it is usable. A relative path would resolve
    /// against whatever directory the app happened to start in, which nobody chose.
    public static string? Override(IReadOnlyDictionary<string, string> environment)
    {
        if (!environment.TryGetValue(Variable, out var raw) || string.IsNullOrEmpty(raw)) return null;
        if (!Path.IsPathFullyQualified(raw)) return null;
        return Path.GetFullPath(raw);
    }

    /// Read once: a store that moved mid-session would leave its watcher behind.
    public static string? Overridden { get; } = Override(ProcessEnvironment());

    public static bool IsSandbox => Overridden is not null;

    /// The state root for `home` (default: the real home).
    public static string Root(string? home = null)
    {
        home ??= RealHome;
        if (Overridden is not null && PathText.Same(home, RealHome)) return Overridden;
        return Path.Combine(home, ".agentbar");
    }

    /// `Root(home)/rel`.
    public static string Url(string rel, string? home = null) => Path.Combine(Root(home), rel);

    /// The process environment as a case-insensitive map (Windows variables are).
    public static IReadOnlyDictionary<string, string> ProcessEnvironment()
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
            if (e.Key is string k && e.Value is string v) d[k] = v;
        return d;
    }

    public static readonly IReadOnlyDictionary<string, string> EmptyEnvironment =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}

/// Path spellings. Everything AgentBar writes into an agent's config names its
/// scripts with forward slashes (`C:/Users/x/.agentbar/hooks/claude/update.js`):
/// node, cmd.exe, Git Bash and CreateProcess all accept them, they need no escaping
/// in JSON or TOML, and the marker every reader matches on (`/.agentbar/hooks/`) is
/// the same text the macOS app and the CLI match on. Readers still accept the
/// backslash spelling, which the first Windows build wrote.
public static class PathText
{
    /// `\` → `/`.
    public static string Forward(string path) => path.Replace('\\', '/');

    /// A config's raw text with every slash spelling flattened to `/`: JSON's `\\`
    /// and `\/` escapes and a bare `\`. For searching text for a marker, never for
    /// writing.
    public static string Flatten(string text) =>
        text.Replace("\\\\", "/").Replace("\\/", "/").Replace('\\', '/');

    /// Whether `text` names `marker` (a `/`-spelled path fragment), whichever way
    /// its slashes are written. Case-insensitive: so are Windows paths.
    public static bool Mentions(string? text, string marker) =>
        text is not null && Flatten(text).Contains(marker, StringComparison.OrdinalIgnoreCase);

    /// `~` and `~/…` against `home`, then `%VARS%`.
    public static string ExpandTilde(string path, string home)
    {
        if (path == "~") path = home;
        else if (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
            path = Path.Combine(home, path[2..]);
        return Environment.ExpandEnvironmentVariables(path);
    }

    /// Two paths naming the same place, compared by their full form, ignoring case
    /// and a trailing separator.
    public static bool Same(string a, string b)
    {
        static string Norm(string p)
        {
            try { p = Path.GetFullPath(p); } catch { /* keep as is */ }
            return p.TrimEnd('/', '\\');
        }
        return string.Equals(Norm(a), Norm(b), StringComparison.OrdinalIgnoreCase);
    }

    /// A path with every link along it resolved, the way `realpath(3)` does; null
    /// when it does not exist. nvm-windows' `nodejs` folder is a directory symlink
    /// into the version's folder, so the components matter, not only the last one.
    public static string? RealPath(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            if (!File.Exists(full) && !Directory.Exists(full)) return null;
            var root = Path.GetPathRoot(full) ?? "";
            var parts = full[root.Length..].Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
            var current = root;
            for (var hops = 0; ; )
            {
                var restart = false;
                for (var i = 0; i < parts.Length; i++)
                {
                    var next = Path.Combine(current, parts[i]);
                    FileSystemInfo info = Directory.Exists(next) ? new DirectoryInfo(next) : new FileInfo(next);
                    if (info.LinkTarget is string target)
                    {
                        if (++hops > 40) return null;
                        var resolved = Path.IsPathRooted(target) ? target : Path.Combine(current, target);
                        var rest = parts.Skip(i + 1);
                        full = Path.GetFullPath(Path.Combine(new[] { resolved }.Concat(rest).ToArray()));
                        root = Path.GetPathRoot(full) ?? "";
                        parts = full[root.Length..].Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
                        current = root;
                        restart = true;
                        break;
                    }
                    current = next;
                }
                if (!restart) return current;
            }
        }
        catch { return null; }
    }

    /// Whether `path` is a program this OS will start: on Windows an existing file
    /// with an executable extension, elsewhere an existing file with an execute bit.
    public static bool IsExecutableFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            if (OperatingSystem.IsWindows())
            {
                var ext = Path.GetExtension(path).ToLowerInvariant();
                return ext is ".exe" or ".cmd" or ".bat" or ".com";
            }
            var mode = File.GetUnixFileMode(path);
            return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        catch { return false; }
    }
}

/// The JSON the installer reads and writes. Strict on the way in — no comments, no
/// trailing commas, no repeated keys — because a file the installer cannot parse is
/// the person's, and rewriting it from `{}` would destroy it. On the way out: keys
/// sorted, two-space indent, nothing escaped that JSON does not require (`/` and
/// non-ASCII stay as they are), the same shape the macOS installer writes.
public static class JsonText
{
    private static readonly JsonSerializerOptions Out = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonSerializerOptions Compact = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// Any JSON value, or null when the text is not strict JSON.
    public static JsonNode? ParseAny(string text, out bool ok)
    {
        ok = false;
        try
        {
            if (text.Length > 0 && text[0] == '\uFEFF') text = text[1..];
            var node = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
            });
            Materialize(node);
            ok = true;
            return node;
        }
        catch { return null; }
    }

    /// The text as an object, or null when it is not strict JSON or not an object.
    public static JsonObject? ParseObject(string text) => ParseAny(text, out var ok) is JsonObject o && ok ? o : null;

    /// Bytes as UTF-8 (strict), then `ParseObject`.
    public static JsonObject? ParseObject(byte[] data) =>
        Utf8(data) is string s ? ParseObject(s) : null;

    /// Strict UTF-8, or null.
    public static string? Utf8(byte[] data)
    {
        try { return new UTF8Encoding(false, true).GetString(data); }
        catch { return null; }
    }

    /// `JsonObject` builds its dictionary lazily and only then notices a repeated
    /// key. Walking it here turns that into a parse failure instead of an exception
    /// in the middle of a pass.
    private static void Materialize(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var kv in o) Materialize(kv.Value);
                break;
            case JsonArray a:
                foreach (var v in a) Materialize(v);
                break;
        }
    }

    /// Pretty, sorted, as the installer writes every agent config.
    public static string Serialize(JsonNode node) => Sorted(node)!.ToJsonString(Out);

    /// One line, sorted — for comparing what two files hold.
    public static string Canonical(JsonNode? node) => node is null ? "null" : Sorted(node)!.ToJsonString(Compact);

    private static JsonNode? Sorted(JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => KeyValuePair.Create(kv.Key, Sorted(kv.Value)))),
        JsonArray a => new JsonArray(a.Select(Sorted).ToArray()),
        null => null,
        _ => node.DeepClone(),
    };

    /// The string a node holds, or null.
    public static string? Str(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    /// `as? [[String: Any]]`: the array's elements when every one is an object, else null.
    public static List<JsonObject>? Objects(JsonNode? node)
    {
        if (node is not JsonArray a) return null;
        var out_ = new List<JsonObject>(a.Count);
        foreach (var v in a)
        {
            if (v is not JsonObject o) return null;
            out_.Add(o);
        }
        return out_;
    }

    /// A fresh array of clones, for putting nodes under a new parent.
    public static JsonArray ArrayOf(IEnumerable<JsonNode?> nodes) =>
        new(nodes.Select(n => n?.DeepClone()).ToArray());
}

/// The one log line a pass leaves. Debug output on Windows (DebugView, the IDE);
/// replaceable by the app.
public static class WiringLog
{
    public static Action<string> Sink { get; set; } = line => Trace.WriteLine(line);

    public static void Write(string line) => Sink("AgentBar: " + line);
}

/// Runs a program with a deadline and hands back its stdout, or null. A `.cmd`
/// shim (npm's `claude.cmd`) goes through `cmd.exe /c`, the only way Windows starts
/// one.
public static class ProcessRunner
{
    public static string? Run(string file, IEnumerable<string> args, string workingDirectory, TimeSpan timeout)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = workingDirectory,
            };
            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (OperatingSystem.IsWindows() && ext is ".cmd" or ".bat")
            {
                psi.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
                psi.ArgumentList.Add("/d");
                psi.ArgumentList.Add("/c");
                psi.ArgumentList.Add(file);
            }
            else
            {
                psi.FileName = file;
            }
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return null;
            var stdout = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit((int)timeout.TotalMilliseconds))
            {
                try { p.Kill(entireProcessTree: true); } catch { /* gone */ }
                return null;
            }
            return stdout.Wait(1000) ? stdout.Result : null;
        }
        catch { return null; }
    }

    /// The first `name` (with each of PATHEXT's extensions on Windows) in a PATH
    /// directory.
    public static string? OnPath(string name, IReadOnlyDictionary<string, string> environment)
    {
        if (!environment.TryGetValue("PATH", out var path) || string.IsNullOrEmpty(path)) return null;
        var exts = OperatingSystem.IsWindows()
            ? (environment.TryGetValue("PATHEXT", out var pe) && !string.IsNullOrEmpty(pe) ? pe : ".COM;.EXE;.BAT;.CMD")
                .Split(';', StringSplitOptions.RemoveEmptyEntries)
            : new[] { "" };
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var d = dir.Trim().Trim('"');
            if (d.Length == 0) continue;
            foreach (var ext in exts)
            {
                string candidate;
                try { candidate = Path.Combine(d, name + ext.ToLowerInvariant()); } catch { continue; }
                if (PathText.IsExecutableFile(candidate)) return candidate;
            }
        }
        return null;
    }
}
