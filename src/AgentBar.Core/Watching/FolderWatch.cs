namespace AgentBar.Core.Watching;

/// The folder-is-the-protocol loop both stores run: a directory watch for
/// responsiveness, plus a fallback poll that catches what no event announces (a pid
/// dying, a file ageing past a limit) and re-arms a dropped watch — the directory can be
/// gone at the moment the re-arm runs, and without a retry the watch would silently stay
/// dead (the macOS stores' `DispatchSource` + `Timer` pair).
///
/// Every tick runs on `context` when one is given — the app hands in the UI thread's
/// (`DispatcherSynchronizationContext`), so a store's `Changed` arrives where the UI can
/// use it, without Core knowing what a Dispatcher is. Without one, ticks run on the
/// thread pool, one at a time. Bursts of file events are coalesced: at most one tick is
/// queued at any moment.
public sealed class FolderWatch : IDisposable
{
    private readonly string _directory;
    private readonly Action _tick;
    private readonly SynchronizationContext? _context;
    private readonly TimeSpan _poll;
    private readonly object _gate = new();
    private FileSystemWatcher? _watcher;
    private Timer? _timer;
    private int _queued;
    private bool _disposed;

    public FolderWatch(string directory, Action tick, SynchronizationContext? context, TimeSpan? poll = null)
    {
        _directory = directory;
        _tick = tick;
        _context = context;
        _poll = poll ?? TimeSpan.FromSeconds(2);
    }

    /// Arms the watch and the poll. The first tick is the caller's to run.
    public void Start()
    {
        Arm();
        _timer = new Timer(_ =>
        {
            if (Volatile.Read(ref _watcher) is null) Arm();
            Queue();
        }, null, _poll, _poll);
    }

    private void Arm()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _watcher?.Dispose();
            _watcher = null;
            if (!Directory.Exists(_directory)) return;   // missing right now; the poll retries
            try
            {
                var w = new FileSystemWatcher(_directory)
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                    IncludeSubdirectories = false,
                };
                w.Created += (_, _) => Queue();
                w.Changed += (_, _) => Queue();
                w.Deleted += (_, _) => Queue();
                w.Renamed += (_, _) => Queue();
                // An overflowed buffer or a directory replaced under the watch: drop it,
                // and the next poll arms a new one on whatever is there now.
                w.Error += (_, _) =>
                {
                    lock (_gate) { if (ReferenceEquals(_watcher, w)) { _watcher = null; w.Dispose(); } }
                    Queue();
                };
                w.EnableRaisingEvents = true;
                _watcher = w;
            }
            catch (ArgumentException) { }
            catch (IOException) { }
            catch (PlatformNotSupportedException) { }
        }
    }

    private void Queue()
    {
        if (Interlocked.Exchange(ref _queued, 1) == 1) return;
        if (_context is { } ctx) ctx.Post(_ => Run(), null);
        else ThreadPool.QueueUserWorkItem(_ => Run());
    }

    private void Run()
    {
        Interlocked.Exchange(ref _queued, 0);
        lock (_gate)
        {
            if (_disposed) return;
        }
        _tick();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _timer?.Dispose();
            _watcher?.Dispose();
            _watcher = null;
        }
    }
}
