using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace AgentBar.Core.Home;

/// How the hooks know the Windows app is running, so somebody can answer.
///
/// On macOS a hook asks `pgrep -x AgentBar`. Windows has no cheap, dependable
/// equivalent a hook could run on every event, so the app says so itself, the way the
/// CLI's `watch` mode does (`docs/protocol.md`, "watcher.json"): `<root>/watcher.json`
/// holds `{"pid": <pid>, "ts": <unix seconds>}`, and a hook counts the app as present
/// while `ts` is under 60 s old (`scripts/hooks/claude/lifecycle.js` `running`,
/// `permission.js` `appRunning`). Without it the permission hook never blocks and the
/// approval cards never appear — rule 4's "only while somebody can answer".
///
/// The beat is written every 15 s, atomically (a temp file renamed over the old one, so
/// a hook never reads half of one), and removed on a clean exit — but only while it
/// still names this process: a CLI `watch` may have taken it over meanwhile, and its
/// heartbeat is not ours to delete. A crash leaves the file behind, and it goes stale on
/// its own within a minute.
///
/// It also records `<root>/app-path`, the exe a hook starts when nothing is running
/// (Windows has no launch-by-identity; `lifecycle.js` `relaunch`).
public sealed class AppHeartbeat : IDisposable
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);

    public string Root { get; }
    public int Pid { get; }
    public string? ExePath { get; }
    public string WatcherFile => Path.Combine(Root, "watcher.json");
    public string AppPathFile => Path.Combine(Root, "app-path");

    private readonly Func<double> _clock;
    private readonly TimeSpan _interval;
    private Timer? _timer;
    private readonly object _gate = new();

    /// `root` defaults to `AgentBarHome.Root()`, `pid` to this process, `exePath` to
    /// `Environment.ProcessPath`.
    public AppHeartbeat(string? root = null, int? pid = null, string? exePath = null,
                        Func<double>? clock = null, TimeSpan? interval = null)
    {
        Root = root ?? AgentBarHome.Root();
        Pid = pid ?? Environment.ProcessId;
        ExePath = exePath ?? Environment.ProcessPath;
        _clock = clock ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0);
        _interval = interval ?? Interval;
    }

    /// Records the app's path, beats once, and keeps beating until `Stop`.
    public void Start()
    {
        WriteAppPath();
        Beat();
        lock (_gate) _timer ??= new Timer(_ => Beat(), null, _interval, _interval);
    }

    /// Writes `app-path`: the exe a hook relaunches.
    public bool WriteAppPath()
    {
        if (string.IsNullOrEmpty(ExePath)) return false;
        return WriteAtomic(AppPathFile, ExePath);
    }

    /// One heartbeat: `{"pid":…,"ts":…}`, whole seconds.
    public bool Beat()
    {
        var ts = (long)Math.Floor(_clock());
        return WriteAtomic(WatcherFile,
            "{\"pid\":" + Pid.ToString(CultureInfo.InvariantCulture) + ",\"ts\":" + ts.ToString(CultureInfo.InvariantCulture) + "}");
    }

    /// Stops beating and removes the heartbeat if it is still this process's.
    public void Stop()
    {
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
        }
        if (OwnsHeartbeat()) TryDelete(WatcherFile);
    }

    /// Whether `watcher.json` names this process.
    public bool OwnsHeartbeat()
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(WatcherFile));
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("pid", out var p)
                && p.ValueKind == JsonValueKind.Number && p.TryGetInt64(out var n) && n == Pid;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    /// Whether a heartbeat at `root` is fresh enough for a hook to count somebody as
    /// present: the hooks' own test (`now - ts < 60`).
    public static bool IsFresh(string root, double now)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "watcher.json")));
            return doc.RootElement.TryGetProperty("ts", out var t) && t.ValueKind == JsonValueKind.Number
                && now - t.GetDouble() < 60;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private bool WriteAtomic(string path, string text)
    {
        var tmp = $"{path}.{Pid}.tmp";
        try
        {
            Directory.CreateDirectory(Root);
            File.WriteAllText(tmp, text);
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            TryDelete(tmp);
            Trace.WriteLine($"AgentBar: could not write {Path.GetFileName(path)}: {e.Message}");
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose() => Stop();
}
