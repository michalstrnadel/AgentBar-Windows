using System.Diagnostics;
using System.Globalization;
using AgentBar.Core.Home;
using AgentBar.Core.Watching;

namespace AgentBar.Core.Sessions;

/// Hands what Claude Code decided without asking — a sidecar's decisions, or a row's
/// auto-mode refusals dressed as one — to the decision ledger, once per tool call
/// (`ClaudeDecisionIngest` on macOS, which a later port provides). `projects` maps a
/// session id to its project; `onDisk` is every session whose file is still there.
public interface IDecisionIngest
{
    void Ingest(IReadOnlyList<ModReport> changed, IReadOnlyDictionary<string, string> projects,
                IReadOnlySet<string> onDisk);
}

/// Watches `.agentbar/state.d/` and publishes the current set of live sessions. The
/// folder is the whole protocol: hooks write one JSON per session, remove it on end.
public sealed class SessionStore : IDisposable
{
    public static string DefaultStateDir => AgentBarHome.StateDir();

    /// Raised with sessions sorted by (priority, recency), most urgent first — on the
    /// synchronization context the store was given (or found at `Start`), only when
    /// something visible changed, and always once for the first pass.
    public event Action<IReadOnlyList<Session>>? Changed;

    /// The last list `Changed` carried.
    public IReadOnlyList<Session> Sessions { get; private set; } = Array.Empty<Session>();

    // Seams for the units a later port provides. All optional: unset, the store does
    // what it would with nobody listening.

    /// The mod's decisions to the ledger (`ClaudeDecisionIngest.shared`).
    public IDecisionIngest? Ingest { get; set; }
    /// What auto mode refused (`refused` on a Claude Code row), to the ledger the same
    /// way: once per tool call, as Claude Code's decision and never yours
    /// (`ClaudeDecisionIngest.refusals`).
    public IDecisionIngest? Refusals { get; set; }
    /// Every sidecar report on each pass, for the account's live quota (`ClaudeLiveQuota`).
    public Action<IReadOnlyCollection<ModReport>>? LiveQuota { get; set; }
    /// Codex has no mod: the same context, subagents and edits out of its rollout
    /// (`CodexRolloutReader.merge`). Runs after the mods merge and before collisions.
    public Func<IReadOnlyList<Session>, IReadOnlyList<Session>>? CodexMerge { get; set; }
    /// Settings ▸ General ▸ Collision Radar. On by default: it only marks rows.
    public Func<bool> CollisionRadarEnabled { get; set; } = () => true;
    /// Whether a session's cost has reached the person's budget (`CostBudget.isOver`): a
    /// budget crossed is a visible change of its own.
    public Func<double?, bool>? IsOverBudget { get; set; }
    /// The file-system answers Collision Radar uses (cached disk by default).
    public Collisions.PathQuestions? CollisionPaths { get; set; }
    /// Where the `.claude*` folders are, for `StalledTurn` (the real home when null).
    public string? ClaudeHome { get; set; }
    /// Unix seconds now. Replaceable for tests.
    public Func<double> Clock { get; set; } = Session.UnixNow;

    public string StateDir { get; }
    private readonly ModSidecars _mods;
    private readonly IProcessProbe? _probe;
    private SynchronizationContext? _context;
    private FolderWatch? _watch;
    private readonly object _gate = new();

    /// Session id → the refusal ids its row carried on the last pass, so a ring is
    /// handed over only when it changed.
    private Dictionary<string, List<string>> _lastRefused = new(StringComparer.Ordinal);
    /// null until the first refresh, so the launch snapshot always reaches `Changed` —
    /// even when it is empty. Consumers that prime on the first delivery (sounds) would
    /// otherwise mistake the first real session for the launch state.
    private List<string>? _lastSnapshot;
    /// Paths already reported as unreadable — `Refresh` runs on every fs event, so a
    /// permanently corrupt file must be logged once, not on every tick.
    private readonly HashSet<string> _loggedUnreadable = new(StringComparer.Ordinal);

    /// `stateDir` and `mods` default to the protocol's folders under `AgentBarHome`;
    /// `probe` to `ProcessProbe.Current`; `context` to the one current at `Start`.
    public SessionStore(string? stateDir = null, ModSidecars? mods = null, IProcessProbe? probe = null,
                        SynchronizationContext? context = null)
    {
        StateDir = stateDir ?? DefaultStateDir;
        _mods = mods ?? new ModSidecars(stateDir is null ? null : Path.Combine(Path.GetDirectoryName(StateDir)!, "mods.d"));
        _probe = probe;
        _context = context;
    }

    private IProcessProbe Probe => _probe ?? ProcessProbe.Current;

    public void Start()
    {
        _context ??= SynchronizationContext.Current;
        try { Directory.CreateDirectory(StateDir); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        _watch = new FolderWatch(StateDir, Refresh, _context);
        _watch.Start();
        if (_context is { } ctx) ctx.Post(_ => Refresh(), null);
        else Refresh();
    }

    public void Refresh()
    {
        lock (_gate) RefreshLocked();
    }

    private void RefreshLocked()
    {
        var now = Clock();
        string[] files;
        try { files = Directory.GetFiles(StateDir, "*.json"); }
        catch (IOException) { files = Array.Empty<string>(); }
        catch (UnauthorizedAccessException) { files = Array.Empty<string>(); }
        var sessions = new List<Session>();
        var present = new HashSet<string>(StringComparer.Ordinal);
        // Every row still on disk, shown or not: a sidecar is an orphan only once its row
        // is gone, and a row that is unreadable or not started is not gone.
        var rowIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (!file.EndsWith(".json", StringComparison.Ordinal)) continue;   // `*.json` also matches `.jsonx` on Windows
            present.Add(file);
            rowIds.Add(Path.GetFileNameWithoutExtension(file));
            if (Session.FromFile(file) is not { } s)
            {
                // A torn write self-heals on the next hook write; a corrupt one would
                // otherwise make the session invisible with no trace at all.
                if (_loggedUnreadable.Add(file))
                    Trace.WriteLine($"AgentBar: unreadable session file, skipped: {Path.GetFileName(file)}");
                continue;
            }
            _loggedUnreadable.Remove(file);
            if (!IsLive(s, Probe, now))
            {
                TryDelete(file);
                rowIds.Remove(s.Id);
                continue;
            }
            if (!s.Started) continue; // opened but never used: stays out of the tray
            var live = s;
            // Antigravity emits no terminal event (2.3.1 fires only PostToolUse), so a
            // working session that has gone quiet decays to done instead of animating
            // the icon forever.
            if (live.AgentId == "antigravity" && live.State.IsWorking() && now - live.Ts > 90)
                live = live with { State = SessionState.Done, Decayed = true }; // a watchdog guess, not a reported finish
            // A Claude Code turn whose Stop never landed (a full disk, a turn that died
            // on an error): quiet row, quiet transcript, nothing still running.
            if (StalledTurn.Check(live, now, ClaudeHome))
                live = live with { State = SessionState.Done, Decayed = true };
            sessions.Add(live);
        }
        IReadOnlyList<Session> rows = sessions
            .OrderByDescending(s => s.Priority).ThenByDescending(s => s.Ts).ToList();
        _loggedUnreadable.IntersectWith(present);   // a file that came back may log again
        IngestRefusals(rows, rowIds);
        rows = MergeMods(rows, rowIds, now);
        // Codex has no mod: the same context and subagents, out of its rollout.
        if (CodexMerge is { } codex) rows = codex(rows);
        // Two live sessions on one file, or in one checkout (`Collisions`): a line on
        // each row, nothing more. After the Codex merge, which brings its edits.
        rows = Collisions.Apply(rows, now, CollisionRadarEnabled(), CollisionPaths, s => IsLive(s, Probe, now));

        // Only notify when something visible changed, so the tray isn't rebuilt every
        // poll. Branch is part of the row, so a checkout must count as a visible change;
        // recap too — a second Stop can rewrite it while the state stays "done". Prompt
        // and model as well: rows are titled by prompt and show a model chip, and both
        // can change while state and label stay put (a queued prompt lands while the
        // session is already "Thinking…"). The agent's own name too: a generic agent's
        // row and mark are drawn from it. And what the mod reports: a context percentage
        // climbs while everything else on the row holds still.
        var snapshot = rows.Select(Snapshot).ToList();
        if (_lastSnapshot is not null && snapshot.SequenceEqual(_lastSnapshot)) return;
        _lastSnapshot = snapshot;
        Sessions = rows;
        Changed?.Invoke(rows);
    }

    private string Snapshot(Session s)
    {
        static string N(double? v) => v is { } d ? d.ToString("R", CultureInfo.InvariantCulture) : "";
        return string.Join(":",
            s.Id, s.AgentName, s.State.Raw(), s.Label, s.Project, s.GitBranch ?? "", s.Recap, s.Prompt, s.Model,
            s.ContextPercent ?? -1, s.Subagents, string.Join(",", s.SubagentTypes), s.Todo?.Text ?? "",
            s.Background?.Text ?? "", s.Blocked?.Text ?? "",
            string.Join(";", s.SubagentDetails.Select(a => a.Type + "|" + a.What)), s.FailedSubagents,
            N(s.CostUsd), IsOverBudget?.Invoke(s.CostUsd) ?? false,
            s.Collision is { } m ? $"{m.Kind}|{m.Path}|{string.Join(",", m.Others.Select(o => o.Id))}" : "");
    }

    /// One pass over `mods.d`: the figures onto the rows they belong to, the windows to
    /// the live quota, new decisions to the ledger, and orphans out of the folder. Rows
    /// the mod never wrote for come back untouched.
    private IReadOnlyList<Session> MergeMods(IReadOnlyList<Session> sessions, IReadOnlySet<string> rowIds, double now)
    {
        var pass = _mods.Refresh(rowIds, now);
        LiveQuota?.Invoke(pass.Reports.Values);
        if (pass.Changed.Count > 0 && Ingest is { } ingest)
        {
            var projects = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var s in sessions) projects[s.Id] = s.Project;
            ingest.Ingest(pass.Changed, projects, pass.Reports.Keys.ToHashSet(StringComparer.Ordinal));
        }
        return Merge(pass.Reports, sessions);
    }

    /// The rows whose `refused` ring changed since the last pass, to the ledger as Claude
    /// Code's own `deny`s. Dressed as a sidecar's report so they go through the one path
    /// that already writes Claude Code's decisions — its shape, its display line, its
    /// once-per-id memory.
    private void IngestRefusals(IReadOnlyList<Session> sessions, IReadOnlySet<string> rowIds)
    {
        var current = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var changed = new List<ModReport>();
        var projects = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var s in sessions)
        {
            if (s.Refused.Count == 0) continue;
            var ids = s.Refused.Select(d => d.Id).ToList();
            current[s.Id] = ids;
            if (_lastRefused.TryGetValue(s.Id, out var before) && before.SequenceEqual(ids)) continue;
            changed.Add(RefusalReport(s));
            projects[s.Id] = s.Project;
        }
        _lastRefused = current;
        if (changed.Count > 0) Refusals?.Ingest(changed, projects, rowIds);
    }

    public static ModReport RefusalReport(Session s) =>
        new() { SessionId = s.Id, Ts = s.Ts, Cwd = s.Cwd, Decisions = s.Refused };

    /// The mod's figures onto the rows they belong to; a held call turns a working row
    /// into a waiting one.
    public static IReadOnlyList<Session> Merge(IReadOnlyDictionary<string, ModReport> reports, IReadOnlyList<Session> sessions)
    {
        if (reports.Count == 0) return sessions;
        return sessions.Select(s =>
        {
            if (!reports.TryGetValue(s.Id, out var r)) return s;
            var outp = s with
            {
                ModSeen = true,
                ContextPercent = r.Context?.Percent,
                Subagents = r.Subagents,
                SubagentDetails = r.Agents,
                FailedSubagents = r.FailedAgents,
                CostUsd = r.CostUsd,
            };
            if (r.Held is { } held && IsHeld(s, held.Since))
                outp = outp with { State = SessionState.Permission, Label = HeldLabel(held), HeldByMod = true };
            return outp;
        }).ToList();
    }

    /// A hold counts while the session is still where it was when the call began:
    /// working, and its row not written since. Any later event means the call moved on,
    /// and a `held` left behind by a session that died mid-hold is not a wait.
    public static bool IsHeld(Session s, double since) => s.State.IsWorking() && s.Ts <= since;

    /// "Held before it runs: rm -r build" — what the person will find in the terminal.
    public static string HeldLabel(ModReport.HeldCall h)
    {
        var what = h.Command.Length > 0 ? h.Command : h.FilePath.Length > 0 ? $"{h.Tool} {h.FilePath}" : h.Tool;
        var cut = Text.Chars.Count(what) > 80 ? Text.Chars.Prefix(what, 79) + "…" : what;
        return $"Held before it runs: {cut}";
    }

    /// Prune rule: the owning agent process is gone, or the file is ancient (24h).
    public static bool IsLive(Session s, IProcessProbe? probe = null, double? now = null)
    {
        var dead = s.Pid > 0 && !(probe ?? ProcessProbe.Current).IsAlive(s.Pid);
        var stale = s.Ts > 0 && (now ?? Session.UnixNow()) - s.Ts > 86_400;
        return !dead && !stale;
    }

    /// Live sessions on disk that are waiting on the human, read without a running store
    /// and without pruning anything — for the updater at launch.
    public static int WaitingOnDisk(string? stateDir = null, IProcessProbe? probe = null)
    {
        string[] files;
        try { files = Directory.GetFiles(stateDir ?? DefaultStateDir, "*.json"); }
        catch (IOException) { return 0; }
        catch (UnauthorizedAccessException) { return 0; }
        return files.Where(f => f.EndsWith(".json", StringComparison.Ordinal))
            .Select(Session.FromFile).OfType<Session>()
            .Count(s => IsLive(s, probe) && s.State.WaitsOnHuman());
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }            // another writer or frontend raced us
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose() => _watch?.Dispose();
}
