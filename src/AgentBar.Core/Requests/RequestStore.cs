using System.Globalization;
using AgentBar.Core.Home;
using AgentBar.Core.Sessions;
using AgentBar.Core.Watching;

namespace AgentBar.Core.Requests;

/// Watches `.agentbar/requests.d/` — one JSON per permission request a blocking hook is
/// currently waiting on. Same folder-is-the-protocol pattern as `SessionStore`.
public sealed class RequestStore : IDisposable
{
    public static string DefaultRequestsDir => AgentBarHome.RequestsDir();
    public static string DefaultAnswersDir => AgentBarHome.AnswersDir();

    /// Longest a request can be pending: the hook's default 600s wait plus slack. (A
    /// raised AGENTBAR_APPROVAL_TIMEOUT outlives this and gets pruned early — accepted:
    /// the hook still answers the terminal prompt path on its own.)
    public const double MaxAge = 660;

    /// Answers nobody consumed (hook died between click and pickup) go after this long.
    public const double OrphanAnswerAge = 60;

    public IReadOnlyList<ApprovalRequest> Requests { get; private set; } = Array.Empty<ApprovalRequest>();

    /// Raised with the pending requests, newest first, on the store's synchronization
    /// context, whenever the set changed.
    public event Action<IReadOnlyList<ApprovalRequest>>? Changed;

    /// Asked about every request before it is published. Returning true means it has
    /// been answered already — by a rule the human wrote — and must not be shown as
    /// pending. Asked *before* publication on purpose: a card that appears and vanishes
    /// 100 ms later is a worse way to learn a rule fired than never seeing it, and the
    /// rule's own trace is where that belongs.
    ///
    /// The store itself knows nothing about rules; the app supplies this.
    public Func<ApprovalRequest, bool>? AnsweredElsewhere { get; set; }

    /// Every live request's `Identity`, whoever ends up answering it, on each pass: the
    /// memory that stops a rule answering the same request twice is pruned to this
    /// (`RuleEngine.shared.forget(keeping:)` on macOS).
    public Action<IReadOnlySet<string>>? LiveIdentities { get; set; }

    /// Unix seconds now. Replaceable for tests.
    public Func<double> Clock { get; set; } = Session.UnixNow;

    public string RequestsDir { get; }
    public string AnswersDir { get; }
    private readonly IProcessProbe? _probe;
    private SynchronizationContext? _context;
    private FolderWatch? _watch;
    private readonly object _gate = new();
    private List<string> _lastSnapshot = new();

    public RequestStore(string? requestsDir = null, string? answersDir = null, IProcessProbe? probe = null,
                        SynchronizationContext? context = null)
    {
        RequestsDir = requestsDir ?? DefaultRequestsDir;
        AnswersDir = answersDir ?? DefaultAnswersDir;
        _probe = probe;
        _context = context;
    }

    private IProcessProbe Probe => _probe ?? ProcessProbe.Current;

    public void Start()
    {
        _context ??= SynchronizationContext.Current;
        // A request carries the whole command and the tool's input, and an answer
        // decides one: both folders are this user's alone. On Windows the profile's ACL
        // already says so (`%USERPROFILE%` is the user's and SYSTEM's); elsewhere the
        // folders are made 0700, including ones an older version made with the default.
        foreach (var dir in new[] { RequestsDir, AnswersDir }) EnsurePrivateDirectory(dir);
        _watch = new FolderWatch(RequestsDir, Refresh, _context);
        _watch.Start();
        if (_context is { } ctx) ctx.Post(_ => Refresh(), null);
        else Refresh();
    }

    public static void EnsurePrivateDirectory(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Refresh()
    {
        lock (_gate) RefreshLocked();
    }

    private void RefreshLocked()
    {
        var now = Clock();
        string[] files;
        try { files = Directory.GetFiles(RequestsDir, "*.json"); }
        catch (IOException) { files = Array.Empty<string>(); }
        catch (UnauthorizedAccessException) { files = Array.Empty<string>(); }
        var found = new List<ApprovalRequest>();
        foreach (var file in files)
        {
            if (!file.EndsWith(".json", StringComparison.Ordinal)) continue;
            if (ApprovalRequest.FromFile(file) is not { } r) continue;
            if (!IsLive(r, Probe, now))
            {
                TryDelete(file);
                continue;
            }
            found.Add(r);
        }
        // Every live request, whoever ends up answering it: the memory that stops a rule
        // answering the same request twice is keyed off this.
        var live = found.Select(r => r.Identity).ToHashSet(StringComparer.Ordinal);
        if (AnsweredElsewhere is { } answered) found.RemoveAll(r => answered(r));
        LiveIdentities?.Invoke(live);
        found = found.OrderByDescending(r => r.Ts).ToList();
        PruneOrphanAnswers(found.Select(r => r.FileName).ToHashSet(StringComparer.Ordinal), now);

        // Name, timestamp AND the waiting hook's pid: a request replaced under the same
        // file name (the hook reuses session+prompt ids within a turn) is a different
        // request, and frontends must see it — stale wizard state keyed to the old one
        // has to reset. `Ts` alone is not enough: it has one-second resolution, so a fast
        // replacement looks identical. Two hook processes never share a pid.
        var snapshot = found.Select(r => $"{r.FileName}:{r.Ts.ToString("R", CultureInfo.InvariantCulture)}:{r.HookPid}").ToList();
        if (snapshot.SequenceEqual(_lastSnapshot)) return;
        _lastSnapshot = snapshot;
        Requests = found;
        Changed?.Invoke(found);
    }

    /// Whether a hook is still waiting on this request. Orphans are the ones whose hook
    /// died (a killed process leaves no cleanup) or that outlived the longest wait.
    public static bool IsLive(ApprovalRequest r, IProcessProbe? probe = null, double? now = null)
    {
        var watched = r.HookPid > 0 ? r.HookPid : r.Pid;
        var dead = watched > 0 && !(probe ?? ProcessProbe.Current).IsAlive(watched);
        var expired = r.Ts > 0 && (now ?? Session.UnixNow()) - r.Ts > MaxAge;
        return !dead && !expired;
    }

    /// Live requests on disk, read without a running store and without touching
    /// anything — for the updater at launch, before any store has started. A request a
    /// rule is about to answer still counts: waiting is the safe guess.
    public static int PendingOnDisk(string? requestsDir = null, IProcessProbe? probe = null)
    {
        string[] files;
        try { files = Directory.GetFiles(requestsDir ?? DefaultRequestsDir, "*.json"); }
        catch (IOException) { return 0; }
        catch (UnauthorizedAccessException) { return 0; }
        return files.Where(f => f.EndsWith(".json", StringComparison.Ordinal))
            .Select(ApprovalRequest.FromFile).OfType<ApprovalRequest>()
            .Count(r => IsLive(r, probe));
    }

    /// Answers nobody consumed (hook died between click and pickup): delete after 60s.
    private void PruneOrphanAnswers(IReadOnlySet<string> liveNames, double now)
    {
        string[] files;
        try { files = Directory.GetFiles(AnswersDir); }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }
        foreach (var file in files)
        {
            if (liveNames.Contains(Path.GetFileName(file))) continue;
            double modified;
            try { modified = new DateTimeOffset(File.GetLastWriteTimeUtc(file), TimeSpan.Zero).ToUnixTimeMilliseconds() / 1000.0; }
            catch (IOException) { continue; }
            if (now - modified > OrphanAnswerAge) TryDelete(file);
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }            // another writer or poller raced us
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose() => _watch?.Dispose();
}
