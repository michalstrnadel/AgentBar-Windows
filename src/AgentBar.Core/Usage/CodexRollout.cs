using System.Text;
using System.Text.Json;
using AgentBar.Core.Json;
using AgentBar.Core.Requests;
using AgentBar.Core.Sessions;
using AgentBar.Core.Text;

namespace AgentBar.Core.Usage;

/// What a Codex rollout says about the session beside its feed: how full the
/// context is, and which subagents are working for the current turn. The same two
/// things the Claude Code mod reports through `mods.d`, read here out of the file
/// Codex already writes (`%USERPROFILE%\.codex\sessions\YYYY\MM\DD\rollout-…-<thread-id>.jsonl`).
///
/// Measured on rollouts from Codex CLI 0.153–0.157:
///
/// - **Context.** Every model response is followed by an `event_msg` /
///   `token_count` whose `info` holds `total_token_usage` (cumulative for the
///   thread), `last_token_usage` (that one request) and `model_context_window`
///   (258 400 on every line measured). `info` is `null` on a few lines; those say
///   nothing and the figure before them stands. The fill is
///   `last_token_usage.total_tokens / model_context_window`: what the last request
///   put into the window (its whole input) plus what it wrote back, which is what
///   the next request starts from. `total_token_usage` is a running sum over every
///   request — tens of millions on a long thread — and is no measure of a window.
///   Codex counts cached input *inside* `input_tokens` (cached never exceeded input
///   on any of 961 lines), so input plus cached would count the cache twice.
///   Codex's own "context left" is believed to subtract a fixed baseline for its
///   system prompt before dividing; that is not applied here, so this figure can
///   read a few points higher than Codex's own. A compaction shows as the drop it
///   is, which is what `ContextTrend` resets on.
///
/// - **Subagents** (0.153+). A `spawn_agent` call is followed by an `event_msg` /
///   `item_completed` whose item is `SubAgentActivity` with `kind` `started`, the
///   child's `agent_thread_id` and `agent_path` (`/root/<task_name>`). A message to
///   a running child is `interacted`; a finished child is `completed`, also in the
///   parent's rollout. A subagent counts while its last word is `started` or
///   `interacted` and no `completed` followed — inside the current turn only. A
///   turn that ended (`task_complete`, `turn_aborted`) clears them: one measured
///   turn sent follow-ups to three children and ended with no `completed` for any
///   of them, so after a turn ends the file cannot tell running from abandoned, and
///   saying nothing beats a row that claims work forever. Rollouts older than 0.153
///   carry no `SubAgentActivity` and show none.
///
/// A mutable fold (a Swift value type): `Clone` before advancing a copy that is shared.
public sealed class CodexRollout
{
    /// Whole percent of the window, 0–100; null until a `token_count` said.
    public int? ContextPercent { get; private set; }

    private List<ModReport.Subagent> _agents = new();
    private List<string> _paths = new();   // `agent_path` of each entry in `_agents`
    private List<WorkSpans.Edit> _patches = new();

    /// The current turn's subagents still at work, oldest first.
    public IReadOnlyList<ModReport.Subagent> Agents => _agents;

    /// The files its `apply_patch` calls touched lately, as the patch spelled
    /// them, newest last — for `Collisions`. Codex's hooks report no edits of
    /// their own (its PostToolUse names `apply_patch`, not a file), so this is
    /// where a Codex row's `edits` come from.
    public IReadOnlyList<WorkSpans.Edit> Patches => _patches;
    public const int PatchRing = 40;

    public CodexRollout() { }

    /// Folds lines in file order.
    public CodexRollout(IEnumerable<string> lines)
    {
        foreach (var line in lines) { Feed(line); FeedPatch(line); }
    }

    public CodexRollout Clone() => new()
    {
        ContextPercent = ContextPercent,
        _agents = _agents.ToList(),
        _paths = _paths.ToList(),
        _patches = _patches.ToList(),
    };

    /// An `apply_patch` line (`CodexFeed.PatchTouches`), into the ring.
    public void FeedPatch(string line)
    {
        var touched = CodexFeed.PatchTouches(line);
        if (touched.Count == 0) return;
        _patches = JsonRead.Suffix(_patches.Concat(touched).ToList(), PatchRing);
    }

    /// Cheap substring checks first: a rollout is megabytes of world state and
    /// compaction, and only a few kinds of line matter here.
    public void Feed(string line)
    {
        if (!line.Contains("\"event_msg\"", StringComparison.Ordinal)) return;
        if (!(line.Contains("token_count", StringComparison.Ordinal) || line.Contains("SubAgentActivity", StringComparison.Ordinal)
              || line.Contains("task_started", StringComparison.Ordinal) || line.Contains("task_complete", StringComparison.Ordinal)
              || line.Contains("turn_aborted", StringComparison.Ordinal))) return;
        using var doc = JsonRead.Parse(Encoding.UTF8.GetBytes(line));
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object) return;
        var o = doc.RootElement;
        if (JsonRead.AsString(JsonRead.Get(o, "type")) != "event_msg"
            || JsonRead.Get(o, "payload") is not { ValueKind: JsonValueKind.Object } p) return;
        switch (JsonRead.AsString(JsonRead.Get(p, "type")))
        {
            case "token_count":
                if (Percent(JsonRead.Get(p, "info")) is { } pct) ContextPercent = pct;
                break;
            case "task_started" or "task_complete" or "turn_aborted":
                _agents = new List<ModReport.Subagent>();
                _paths = new List<string>();
                break;
            case "item_completed":
                if (JsonRead.Get(p, "item") is not { ValueKind: JsonValueKind.Object } item
                    || JsonRead.AsString(JsonRead.Get(item, "type")) != "SubAgentActivity") return;
                Activity(item, Seconds(JsonRead.Get(p, "started_at_ms")) ?? Seconds(JsonRead.Get(p, "completed_at_ms")));
                break;
        }
    }

    /// `last_token_usage.total_tokens` over `model_context_window` (see above).
    public static int? Percent(JsonElement? info)
    {
        if (info is not { ValueKind: JsonValueKind.Object } i
            || JsonRead.AsNumberNotBool(JsonRead.Get(i, "model_context_window")) is not { } window || window <= 0
            || JsonRead.Get(i, "last_token_usage") is not { ValueKind: JsonValueKind.Object } last) return null;
        var used = JsonRead.AsNumberNotBool(JsonRead.Get(last, "total_tokens"))
            ?? (JsonRead.AsNumberNotBool(JsonRead.Get(last, "input_tokens")) is { } input
                ? input + (JsonRead.AsNumberNotBool(JsonRead.Get(last, "output_tokens")) ?? 0) : null);
        if (used is not { } u || u < 0) return null;
        return (int)Math.Min(100, Math.Max(0, Math.Round(u / window * 100, MidpointRounding.AwayFromZero)));
    }

    private void Activity(JsonElement item, double? at)
    {
        if (JsonRead.AsString(JsonRead.Get(item, "agent_path")) is not { } path) return;
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length <= 1) return;  // `/root` is the parent itself
        var i = _paths.IndexOf(path);
        switch (JsonRead.AsString(JsonRead.Get(item, "kind")))
        {
            case "started" or "interacted":
                if (i >= 0) return;  // already counted, since its start
                _paths.Add(path);
                _agents.Add(new ModReport.Subagent
                {
                    Type = "agent",
                    What = Chars.Prefix(ApprovalRequest.OneLine(parts[^1]), 60),
                    Since = at ?? 0,
                });
                break;
            case "completed":
                if (i >= 0) { _paths.RemoveAt(i); _agents.RemoveAt(i); }
                break;
            default:
                return;  // a kind not measured: change nothing rather than guess
        }
    }

    private static double? Seconds(JsonElement? v) =>
        JsonRead.AsNumberNotBool(v) is { } n && n > 0 ? n / 1000 : null;
}

/// Reads each Codex row's rollout as it grows: only the bytes appended since the
/// last pass, folded into the `CodexRollout` kept for that file. A rollout runs to
/// megabytes (the first read of an 8 MB one measured ~0.3 s on a Mac), so reads run on
/// the thread pool and land on the next store pass; every later read is a few
/// kilobytes. A file that shrank (replaced) is read again from the start.
/// `Merge` is the store's `CodexMerge` seam; everything it touches is under one lock.
public sealed class CodexRolloutReader
{
    public static CodexRolloutReader Shared { get; } = new();

    /// The store's `CodexMerge` seam: `store.CodexMerge = CodexRolloutReader.SharedMerge`.
    public static IReadOnlyList<Session> SharedMerge(IReadOnlyList<Session> sessions) => Shared.Merge(sessions);

    public sealed class FileState
    {
        public long Offset;
        public DateTime Mtime = DateTime.MinValue;
        public CodexRollout Fold = new();

        public FileState Clone() => new() { Offset = Offset, Mtime = Mtime, Fold = Fold.Clone() };
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, FileState> _files = new(StringComparer.Ordinal);
    private readonly HashSet<string> _reading = new(StringComparer.Ordinal);
    private readonly string? _codexBase;
    private readonly bool _inline;

    /// `codexBase` and `inline` are for tests: where `.codex` is, and whether a read
    /// finishes inside `Merge` instead of landing on the next pass.
    public CodexRolloutReader(string? codexBase = null, bool inline = false)
    {
        _codexBase = codexBase;
        _inline = inline;
    }

    /// Codex rows the Claude mod did not report for, given what their rollouts
    /// said as of the last finished read. A cloud row, or a row whose file is not
    /// found or not read yet, comes back untouched.
    public IReadOnlyList<Session> Merge(IReadOnlyList<Session> sessions)
    {
        var live = new HashSet<string>(StringComparer.Ordinal);
        var outRows = new List<Session>(sessions.Count);
        foreach (var s in sessions)
        {
            if (s.AgentId != "codex" || s.ModSeen || s.Entrypoint == "cloud"
                || CodexFeed.Rollout(Thread(s.Id), _codexBase) is not { } path)
            {
                outRows.Add(s);
                continue;
            }
            live.Add(path);
            Refresh(path);
            FileState? f;
            lock (_gate) f = _files.TryGetValue(path, out var x) ? x : null;
            outRows.Add(f is null ? s : Apply(f.Fold, s));
        }
        lock (_gate)
            foreach (var p in _files.Keys.Where(k => !live.Contains(k)).ToList()) _files.Remove(p);
        return outRows;
    }

    public static string Thread(string id) => CodexFeed.RolloutThread(id);

    /// Pure: the rollout's figures onto the row. A figure the rollout lacks leaves
    /// the row's own (null, empty) in place rather than writing a zero.
    public static Session Apply(CodexRollout r, Session s)
    {
        var outRow = s with
        {
            ContextPercent = r.ContextPercent ?? s.ContextPercent,
            SubagentDetails = r.Agents.ToList(),
        };
        // Its patches, made absolute against the row's directory, alongside any
        // edits a writer already put on the row: one entry per file, the newest.
        var patched = r.Patches.Select(e => CodexFeed.Resolve(e, s.Cwd)).OfType<WorkSpans.Edit>().ToList();
        if (patched.Count == 0) return outRow;
        var newest = new Dictionary<string, WorkSpans.Edit>(StringComparer.Ordinal);
        foreach (var e in s.Edits.Concat(patched))
            if ((newest.TryGetValue(e.Path, out var n) ? n.Ts : -1) <= e.Ts) newest[e.Path] = e;
        var sorted = newest.Values.OrderBy(e => e.Ts).ThenBy(e => e.Path, StringComparer.Ordinal).ToList();
        return outRow with { Edits = JsonRead.Suffix(sorted, 20) };
    }

    /// Starts a read when the file moved on since the last one and none is running.
    private void Refresh(string path)
    {
        FileState? prior;
        lock (_gate)
        {
            if (_reading.Contains(path) || Mtime(path) is not { } mtime
                || (_files.TryGetValue(path, out var known) && known.Mtime == mtime)) return;
            _reading.Add(path);
            prior = known;
        }
        void Work()
        {
            FileState? next = null;
            try { next = Advance(prior, path); }
            finally
            {
                lock (_gate)
                {
                    _reading.Remove(path);
                    if (next is not null) _files[path] = next;
                }
            }
        }
        if (_inline) Work(); else Task.Run(Work);
    }

    /// The same read, synchronously — for tests; the store's pass never calls it.
    public CodexRollout? Read(string path)
    {
        FileState? prior;
        lock (_gate) prior = _files.TryGetValue(path, out var p) ? p : null;
        if (Advance(prior, path) is not { } next) return prior?.Fold;
        lock (_gate) _files[path] = next;
        return next.Fold;
    }

    /// Asked of the file system each time: never a cached value.
    private static DateTime? Mtime(string path)
    {
        try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static ReadOnlySpan<byte> EventMsg => "\"event_msg\""u8;
    private static ReadOnlySpan<byte> ApplyPatch => "apply_patch"u8;

    /// `prior` advanced over what was appended since; null when the file is gone. The
    /// prior state is never changed: a copy is advanced.
    public static FileState? Advance(FileState? prior, string path)
    {
        if (Mtime(path) is not { } mtime) return null;
        if (prior is not null && prior.Mtime == mtime) return prior;
        byte[] data;
        var f = prior?.Clone() ?? new FileState();
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var size = fs.Length;
            if (size < f.Offset) f = new FileState();
            fs.Seek(f.Offset, SeekOrigin.Begin);
            using var ms = new MemoryStream();
            fs.CopyTo(ms);
            data = ms.ToArray();
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        // Only whole lines: a line still being appended is read on the next pass.
        var lastNewline = Array.LastIndexOf(data, (byte)'\n');
        if (lastNewline >= 0)
        {
            var start = 0;
            while (start <= lastNewline)
            {
                var nl = Array.IndexOf(data, (byte)'\n', start, lastNewline + 1 - start);
                var line = data.AsSpan(start, nl - start);   // the rest is never decoded
                if (line.Length > 0)
                {
                    if (line.IndexOf(EventMsg) >= 0) f.Fold.Feed(Encoding.UTF8.GetString(line));
                    else if (line.IndexOf(ApplyPatch) >= 0) f.Fold.FeedPatch(Encoding.UTF8.GetString(line));
                }
                start = nl + 1;
            }
            f.Offset += lastNewline + 1;
        }
        f.Mtime = mtime;
        return f;
    }
}
