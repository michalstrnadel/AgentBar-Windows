using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentBar.Core.Home;

namespace AgentBar.Core.Watching;

/// Liveness for Google Antigravity beyond its sparse hooks: the desktop engine (2.3.x)
/// fires only PostToolUse, and the `agy` CLI (2.x) loads hooks.json but never runs the
/// handlers at all — so chat-only turns, and CLI sessions entirely, emit no hook events.
/// The per-conversation turn transcript under brain\<id>\ is appended to only while the
/// agent actually generates — a fresh mtime is the "working" signal. (The conversation
/// .db files are NOT usable for this: the app also touches them during background
/// housekeeping, which kept sessions "working" forever.) The watcher upserts state files
/// on the same ~/.agentbar/state.d protocol the hooks use (hooks stay authoritative: a
/// newer hook write wins), and SessionStore's decay turns quiet sessions to done.
///
/// Windows keeps the same tree under `%USERPROFILE%\.gemini` that the hook installer
/// already wires (`HookInstaller.Agents`). One thing is left out: macOS finds the `agy`
/// process serving a CLI conversation with `lsof` (which process holds files under its
/// brain folder) and reads TERM_PROGRAM from its environment. Windows has no unprivileged
/// way to ask which process holds a file open, so a CLI row carries no pid or terminal:
/// it still shows, falls back to the preferred terminal on a click, and to the 24 h
/// staleness prune instead of dying with the process — exactly the macOS fallback while
/// its lookup has not answered yet.
public sealed class AntigravityWatcher : IDisposable
{
    /// One Antigravity install root. Each product keeps its own brain\ tree under
    /// ~\.gemini and they run side by side, so all of them have to be scanned.
    /// "antigravity-app" → row clicks focus the app; "cli" → the terminal. `History`,
    /// CLI only: JSONL of user prompts, the one place a conversation id is tied to its
    /// workspace path.
    public sealed record Root(string Brain, string Entrypoint, string? History);

    public static IReadOnlyList<Root> Roots(string home)
    {
        var gemini = Path.Combine(home, ".gemini");
        Root Make(string dir, string entrypoint, bool history = false)
        {
            var b = Path.Combine(gemini, dir);
            return new Root(Path.Combine(b, "brain"), entrypoint, history ? Path.Combine(b, "history.jsonl") : null);
        }
        return new[] { Make("antigravity", "antigravity-app"), Make("antigravity-cli", "cli", history: true) };
    }

    public const double Interval = 2.0;
    /// Appended within this many seconds: a live turn.
    public const double LiveFor = 6;
    /// Past this, a transcript is no longer read.
    public const double GiveUpAfter = 900;

    private readonly IReadOnlyList<Root> _roots;
    private readonly string _stateDir;
    private readonly Func<int?> _appPid;
    private readonly Func<double> _now;
    private Timer? _timer;
    private int _scanning;
    /// conversation id → workspace path, rebuilt when history.jsonl changes.
    private readonly Dictionary<string, string> _workspaces = new(StringComparer.Ordinal);
    private DateTime? _historyStamp;
    /// Conversations last published as waiting on the human. Past the window this
    /// watcher stops reading a transcript, so a prompt abandoned there would say
    /// "approve?" for the rest of the day; these get one `done` on the way out.
    private readonly HashSet<string> _waiting = new(StringComparer.Ordinal);

    /// `appPid` is the desktop app's process id — the liveness handle for
    /// `antigravity-app` sessions. Defaults to the first process named "Antigravity".
    public AntigravityWatcher(string? home = null, string? stateDir = null, Func<int?>? appPid = null, Func<double>? now = null)
    {
        _roots = Roots(home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        _stateDir = stateDir ?? AgentBarHome.StateDir();
        _appPid = appPid ?? FindAppPid;
        _now = now ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0);
    }

    /// Starts the two-second scan when any Antigravity is installed; false otherwise.
    public bool Start()
    {
        if (_timer is not null) return true;
        if (!_roots.Any(r => Directory.Exists(r.Brain))) return false;
        _timer = new Timer(_ =>
        {
            // One scan at a time: a slow disk must not stack them up.
            if (Interlocked.Exchange(ref _scanning, 1) == 1) return;
            try { Scan(); }
            catch (Exception e) { Trace.WriteLine($"AgentBar: Antigravity scan failed: {e.Message}"); }
            finally { Volatile.Write(ref _scanning, 0); }
        }, null, TimeSpan.FromSeconds(Interval), TimeSpan.FromSeconds(Interval));
        return true;
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _timer = null;
    }

    /// One pass over every brain folder. Public for the tests; the timer calls it.
    public void Scan()
    {
        var now = _now();
        int? appPid = null;
        var appPidRead = false;
        foreach (var r in _roots)
        {
            LoadHistory(r);
            IEnumerable<string> dirs;
            try { dirs = Directory.EnumerateDirectories(r.Brain).ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var dir in dirs)
            {
                var transcript = Path.Combine(dir, ".system_generated", "logs", "transcript_full.jsonl");
                DateTime mtime;
                try
                {
                    if (!File.Exists(transcript)) continue;
                    mtime = File.GetLastWriteTimeUtc(transcript);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
                var ts = new DateTimeOffset(mtime, TimeSpan.Zero).ToUnixTimeMilliseconds() / 1000.0;
                var age = now - ts;
                var id = Path.GetFileName(dir);
                int? Pid()
                {
                    if (!appPidRead) { appPid = _appPid(); appPidRead = true; }
                    return appPid;
                }
                if (age < LiveFor)
                {
                    // Live turn. A final MODEL …_RESPONSE without tool_calls means the
                    // agent has answered — flip to done immediately, no decay wait.
                    var last = LastEntry(transcript);
                    Upsert(id, r, ts, IsFinalResponse(last) ? "done" : "thinking", null, Pid);
                    _waiting.Remove(id);
                }
                else if (age >= GiveUpAfter)
                {
                    if (_waiting.Remove(id)) Upsert(id, r, ts, "done", null, Pid);
                }
                else if (PendingToolCall(LastEntry(transcript)) is { } tool)
                {
                    // Quiet with an unexecuted tool request as the last entry: the agent
                    // is sitting on its own approval prompt (auto-allowed tools append
                    // their result within moments). ask_permission is the prompt itself,
                    // not a tool worth naming.
                    Upsert(id, r, ts, "permission", tool == "ask_permission" ? "" : tool, Pid);
                    _waiting.Add(id);
                }
            }
        }
    }

    /// The CLI appends one line per user prompt, carrying `conversationId` and
    /// `workspace` — the only cheap source for a CLI session's project name.
    private void LoadHistory(Root r)
    {
        if (r.History is not { } history) return;
        DateTime stamp;
        try
        {
            if (!File.Exists(history)) return;
            stamp = File.GetLastWriteTimeUtc(history);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        if (stamp == _historyStamp) return;
        _historyStamp = stamp;
        string text;
        try { text = File.ReadAllText(history, Encoding.UTF8); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        foreach (var (id, ws) in Workspaces(text)) _workspaces[id] = ws;
    }

    /// Every `conversationId` → `workspace` pair in history.jsonl, later lines winning.
    public static IEnumerable<(string Id, string Workspace)> Workspaces(string text)
    {
        foreach (var line in text.Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            JsonObject? o;
            try { o = JsonNode.Parse(line) as JsonObject; }
            catch (JsonException) { continue; }
            if (o?["conversationId"] is JsonValue idv && idv.TryGetValue(out string? id)
                && o["workspace"] is JsonValue wsv && wsv.TryGetValue(out string? ws))
                yield return (id, ws);
        }
    }

    /// The transcript's last non-blank line, parsed, reading only its final 8 KB.
    public static JsonObject? LastEntry(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var size = fs.Length;
            var take = (int)Math.Min(size, 8192);
            fs.Seek(size - take, SeekOrigin.Begin);
            var buffer = new byte[take];
            var read = 0;
            while (read < take)
            {
                var n = fs.Read(buffer, read, take - read);
                if (n == 0) break;
                read += n;
            }
            var text = Encoding.UTF8.GetString(buffer, 0, read);
            var last = text.Split('\n').LastOrDefault(l => l.Trim().Length > 0);
            if (last is null) return null;
            return JsonNode.Parse(last) as JsonObject;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public static bool IsFinalResponse(JsonObject? o) =>
        o is not null
        && Str(o, "source") == "MODEL"
        && Str(o, "status") == "DONE"
        && (Str(o, "type") ?? "").EndsWith("RESPONSE", StringComparison.Ordinal)
        && !o.ContainsKey("tool_calls");

    public static string? PendingToolCall(JsonObject? o)
    {
        if (o is null || Str(o, "source") != "MODEL") return null;
        if (o["tool_calls"] is not JsonArray calls || calls.Count == 0 || calls[0] is not JsonObject first) return null;
        return Str(first, "name") ?? "tool";
    }

    /// The row a scan would write over `existing` (the state file as it is), or null
    /// when it must not write: another agent's file, or a hook's write that is newer.
    /// `appPid` is asked only when a desktop row has no pid yet.
    public static JsonObject? Merged(JsonObject? existing, string safeId, string entrypoint, double ts, string state,
                                     string? label, string? workspace, Func<int?> appPid)
    {
        var o = existing is null ? new JsonObject() : (JsonObject)existing.DeepClone();
        if ((Str(o, "agent") ?? "antigravity") != "antigravity") return null;
        // A hook write with a newer ts is authoritative; a same-ts state change
        // (thinking → permission after the quiet threshold) must still land.
        var prevTs = o["ts"] is JsonValue tv && tv.TryGetValue(out double t) ? t : 0;
        if (!(ts > prevTs || (ts >= prevTs && state != Str(o, "state")))) return null;
        o["agent"] = "antigravity";
        o["state"] = state;
        o["started"] = true;
        if (label is not null) o["label"] = label;
        // Set once; elapsed in the frontends depends on it never moving.
        if (o["started_at"] is null) o["started_at"] = (long)ts;
        o["ts"] = (long)ts;
        o["sessionId"] = safeId;
        o["entrypoint"] = entrypoint;
        if (entrypoint == "cli")
        {
            if (workspace is not null)
            {
                o["cwd"] = workspace;
                // Either separator: the workspace is the CLI's own spelling of the path.
                var trimmed = workspace.TrimEnd('/', '\\');
                o["project"] = trimmed[(trimmed.LastIndexOfAny(new[] { '/', '\\' }) + 1)..];
            }
        }
        else
        {
            // Desktop sessions belong to the app — row clicks must focus it, not a
            // terminal (an early bridge version misdetected "cli" here).
            o["term_program"] = "";
            // Liveness: without a pid the row only dies via the 24h ts prune, long after
            // the app quit. Fill the gap only — a hook write's pid (the app's language
            // server, equally mortal) stays authoritative.
            if (o["pid"] is null && appPid() is { } pid) o["pid"] = pid;
        }
        return o;
    }

    /// The conversation id as a file name: letters, digits, `-_.`, at most 64.
    public static string SafeId(string id)
    {
        var sb = new StringBuilder();
        foreach (var c in id)
        {
            if (sb.Length == 64) break;
            if (char.IsLetterOrDigit(c) || c is '-' or '_' or '.') sb.Append(c);
        }
        return sb.ToString();
    }

    private void Upsert(string id, Root r, double ts, string state, string? label, Func<int?> appPid)
    {
        var safe = SafeId(id);
        if (safe.Length == 0 || safe is "." or "..") return;
        var path = Path.Combine(_stateDir, safe + ".json");
        JsonObject? existing = null;
        try
        {
            if (File.Exists(path)) existing = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { existing = null; }
        _workspaces.TryGetValue(id, out var ws);
        if (Merged(existing, safe, r.Entrypoint, ts, state, label, ws, appPid) is not { } row) return;
        var tmp = $"{path}.{Environment.ProcessId}.tmp";
        try
        {
            Directory.CreateDirectory(_stateDir);
            File.WriteAllText(tmp, row.ToJsonString());
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(tmp); } catch (Exception) { /* best effort */ }
        }
    }

    /// The desktop app, by the name `Agent.cs` opens it by. Null when it is not running —
    /// rows then keep falling back to the 24h ts prune.
    private static int? FindAppPid()
    {
        Process[] found;
        try { found = Process.GetProcessesByName("Antigravity"); }
        catch (Exception e) when (e is InvalidOperationException or PlatformNotSupportedException) { return null; }
        try { return found.Length > 0 ? found.Min(p => p.Id) : null; }
        finally { foreach (var p in found) p.Dispose(); }
    }

    private static string? Str(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
}
