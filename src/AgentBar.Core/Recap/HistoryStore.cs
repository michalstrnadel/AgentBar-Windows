using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using AgentBar.Core.Home;
using AgentBar.Core.Journal;
using AgentBar.Core.Json;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Recap;

/// What each session did, kept after the session itself is gone.
///
/// `state.d/` cannot answer this. It is a *live* set: a row is deleted when its
/// process dies or its `ts` passes 24 h, so an agent that ran yesterday and exited
/// cleanly leaves nothing at all behind. That is fine for a status bar and useless
/// for two things that need a past — "when did this agent last report anything",
/// which is how a broken integration is told apart from an idle one, and any
/// account of a day's work.
///
/// So one append-only line per session in `%USERPROFILE%\.agentbar\history.jsonl`.
/// Append-only because a crash mid-write must cost at most the last line, and because
/// the CLI appends to the same file on Linux. Appends and prunes on both sides take
/// the journal lock on a sidecar (`JournalLock`), so neither side's prune can swallow
/// the other's append. A session is written more than once — once per turn that ends,
/// once more when it disappears — and the reader keeps the **last** line for a given
/// `sessionId`, so the newest wins and duplicates are harmless rather than something
/// to coordinate away.
///
/// Only a frontend writes here, never a hook: rule 4 says hooks exit fast, and a
/// session-ended line is exactly what several agents have no event for anyway.
public sealed class HistoryStore
{
    /// `history.jsonl` under `home`'s state root (the real one when null).
    public static string FilePath(string? home = null) => AgentBarHome.PathOf("history.jsonl", home);

    /// Dropped on launch. A month is long enough for "what did I do this sprint"
    /// and short enough that the file stays a file rather than an archive.
    public const double MaxAge = 30 * 86_400;
    /// A hard stop independent of age, in case a single day goes very wrong.
    public const int MaxRecords = 5_000;
    /// The most a line carries: the newest stretches of a very long session.
    public const int MaxSpans = 400;

    private readonly string _path;
    /// Guards the tick state below: `Observe` is called from the session fan-out, which
    /// on Windows is not guaranteed to be one thread the way the main queue is.
    private readonly object _state = new();
    /// The previous tick, by session id — the edge detector's left-hand side.
    private Dictionary<string, Session> _previous = new(StringComparer.Ordinal);
    /// False until the first tick: the launch snapshot is the baseline, not a set of
    /// sessions that just started. Same reasoning as `SessionStore.lastSnapshot`.
    private bool _primed;

    public HistoryStore(string? path = null)
    {
        _path = path ?? FilePath();
    }

    public string Path => _path;

    /// One record. Field names match the state protocol's spelling where they overlap.
    public sealed record Record
    {
        public string Agent { get; set; } = "";
        public string SessionId { get; set; } = "";
        public string Project { get; set; } = "";
        public string Cwd { get; set; } = "";
        public string Label { get; set; } = "";
        public string Prompt { get; set; } = "";
        public string Model { get; set; } = "";
        /// Unix seconds, as the line stores them.
        public double StartedAt { get; set; }
        public double EndedAt { get; set; }
        public string State { get; set; } = "";
        /// True when a watchdog synthesized the end rather than the agent reporting
        /// it — a digest that counts those as clean finishes would be lying.
        public bool Decayed { get; set; }
        /// What the session cost, when the agent keeps a number we can read. Null is
        /// the common case and means "not measured", never zero — see `Weight`.
        public Weight? Weight { get; set; }
        /// How much the repository moved while the session was open. Null whenever the
        /// span cannot be measured honestly — see `WorkDiff`.
        public RepoChange? Change { get; set; }
        /// `Session.AgentName`: what a generic agent called itself, so a day-old
        /// record can still say "Aider" rather than its id. "" for known agents,
        /// and omitted from the line then, so older readers see no new field.
        public string AgentName { get; set; } = "";
        /// The stretches AgentBar saw this session working (thinking or tool) — the
        /// real "agent time", where the session's own span is how long it was open.
        /// Null for a line written before this was kept, or by a writer that does not.
        public IReadOnlyList<WorkSpans.Span>? Spans { get; set; }
        /// What the session had cost when the line was written, in US dollars at API
        /// prices (the Claude Code mod's `cost_usd`, `Session.CostUsd`). Null means
        /// nobody measured it — never free — and the key is omitted then.
        public double? CostUsd { get; set; }
        /// Test runs that went green after a red one, and pull requests opened
        /// (`comebacks` on the row). Null when there were none.
        public int? Comebacks { get; set; }

        public Record() { }

        public Record(Session s, double endedAt)
        {
            Agent = s.AgentId;
            AgentName = s.AgentName;
            SessionId = s.Id;
            Project = s.Project;
            Cwd = s.Cwd;
            Label = s.Label;
            Prompt = s.Prompt;
            Model = s.Model;
            StartedAt = s.StartedAt;
            EndedAt = endedAt;
            State = s.State.Raw();
            Decayed = s.Decayed;
            CostUsd = s.CostUsd;
            Comebacks = s.Signals.Comebacks > 0 ? s.Signals.Comebacks : null;
        }

        /// Who the record belongs to, resolved the way a live row is.
        public global::AgentBar.Core.Agents.Agent ResolvedAgent =>
            global::AgentBar.Core.Agents.Agent.ById(Agent, AgentName);

        /// The line's object, keys sorted (the macOS writer uses `.sortedKeys`, so the
        /// two frontends' lines read the same).
        public SortedDictionary<string, object> Json()
        {
            var o = new SortedDictionary<string, object>(StringComparer.Ordinal)
            {
                ["v"] = 1, ["agent"] = Agent, ["sessionId"] = SessionId, ["project"] = Project,
                ["cwd"] = Cwd, ["label"] = Label, ["prompt"] = Prompt, ["model"] = Model,
                ["startedAt"] = Whole(StartedAt), ["endedAt"] = Whole(EndedAt),
                ["state"] = State, ["decayed"] = Decayed,
            };
            // Omitted rather than written empty: a reader must be able to tell
            // "nobody measured this" from "this cost nothing".
            if (Weight is { } w) o["weight"] = Sorted(w.Json());
            if (Change is { } c) o["change"] = Sorted(c.Json());
            if (AgentName.Length > 0) o["agentName"] = AgentName;
            if (Spans is { Count: > 0 } spans) o["spans"] = WorkSpans.Json(spans);
            if (CostUsd is { } cost) o["costUsd"] = Math.Round(cost * 10_000, MidpointRounding.AwayFromZero) / 10_000;
            if (Comebacks is { } n) o["comebacks"] = n;
            return o;
        }

        /// One line of the file, without its newline.
        public string JsonLine() => JsonSerializer.Serialize(Json(), LineOptions);

        /// The record in one line of the file, or null for a line that does not parse,
        /// is not an object, or lacks `agent`/`sessionId` as strings.
        public static Record? FromJsonLine(string jsonLine)
        {
            JsonDocument doc;
            try { doc = JsonDocument.Parse(jsonLine); }
            catch (JsonException) { return null; }
            using (doc)
            {
                var o = doc.RootElement;
                if (o.ValueKind != JsonValueKind.Object) return null;
                if (JsonRead.AsString(JsonRead.Get(o, "agent")) is not { } agent) return null;
                if (JsonRead.AsString(JsonRead.Get(o, "sessionId")) is not { } sessionId) return null;
                var r = new Record
                {
                    Agent = agent,
                    SessionId = sessionId,
                    Project = JsonRead.Str(o, "project"),
                    Cwd = JsonRead.Str(o, "cwd"),
                    Label = JsonRead.Str(o, "label"),
                    Prompt = JsonRead.Str(o, "prompt"),
                    Model = JsonRead.Str(o, "model"),
                    StartedAt = JsonRead.AsNSNumber(JsonRead.Get(o, "startedAt")) ?? 0,
                    EndedAt = JsonRead.AsNSNumber(JsonRead.Get(o, "endedAt")) ?? 0,
                    State = JsonRead.Str(o, "state"),
                    Decayed = JsonRead.AsBool(JsonRead.Get(o, "decayed")) ?? false,
                    Weight = Sessions.Weight.FromJson(JsonRead.Get(o, "weight")),
                    Change = RepoChange.FromJson(JsonRead.Get(o, "change")),
                    // Cleaned again on the way back in: the file is the user's to edit.
                    AgentName = Session.DisplayName(JsonRead.Get(o, "agentName")),
                    Spans = WorkSpans.SpansFromJson(JsonRead.Get(o, "spans")),
                };
                // The same bounds the mod's report is read with: a number that is not a
                // plausible bill reads as unmeasured.
                if (JsonRead.AsNSNumber(JsonRead.Get(o, "costUsd")) is { } cu && double.IsFinite(cu) && cu >= 0 && cu < 1e6)
                    r.CostUsd = cu;
                if (JsonRead.NSNumberIntValue(JsonRead.Get(o, "comebacks")) is { } cb && cb > 0 && cb < 1_000)
                    r.Comebacks = (int)cb;
                return r;
            }
        }

        // Value equality like the Swift struct's: `Spans` compared by content.
        public bool Equals(Record? other)
        {
            if (other is null) return false;
            if (ReferenceEquals(this, other)) return true;
            return Agent == other.Agent && SessionId == other.SessionId && Project == other.Project
                && Cwd == other.Cwd && Label == other.Label && Prompt == other.Prompt && Model == other.Model
                && StartedAt.Equals(other.StartedAt) && EndedAt.Equals(other.EndedAt) && State == other.State
                && Decayed == other.Decayed && Nullable.Equals(Weight, other.Weight)
                && Nullable.Equals(Change, other.Change) && AgentName == other.AgentName
                && (Spans is null ? other.Spans is null : other.Spans is not null && Spans.SequenceEqual(other.Spans))
                && Nullable.Equals(CostUsd, other.CostUsd) && Nullable.Equals(Comebacks, other.Comebacks);
        }

        public override int GetHashCode() => HashCode.Combine(SessionId, EndedAt, State, Agent);

        private static long Whole(double t) =>
            double.IsFinite(t) ? (long)Math.Clamp(Math.Truncate(t), -9.2e18, 9.2e18) : 0;

        private static SortedDictionary<string, object> Sorted(Dictionary<string, object> d) =>
            new(d, StringComparer.Ordinal);
    }

    /// Unescaped non-ASCII, as `JSONSerialization` writes it: the file is also the
    /// thing a person reads, and a project called "Účetnictví" should say so.
    private static readonly JsonSerializerOptions LineOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // MARK: - The edge detector, kept pure so it can be tested on its own

    /// Sessions that reached an end between two ticks.
    ///
    /// Two ways that happens and both count: a turn finishing (the row is still
    /// there, its state just became terminal) and the row disappearing (the process
    /// died, or the hook removed it). The first catches the data while the session
    /// is still readable; the second is the only signal several agents give at all.
    public static List<Record> Records(IReadOnlyDictionary<string, Session> previous,
                                       IEnumerable<Session> current, double now)
    {
        var outp = new List<Record>();
        var currentList = current.ToList();
        var live = new HashSet<string>(currentList.Select(s => s.Id), StringComparer.Ordinal);

        foreach (var s in currentList)
        {
            if (!s.Started) continue;
            // `done` and `error` only — deliberately not `IsFinished`, which also counts
            // `idle`. Idle is "open and waiting", the state a Claude session sits in
            // between turns; treating it as an ending would write a record every time
            // someone paused to read the output.
            if (s.State is not (SessionState.Done or SessionState.Error)) continue;
            // Edge only: a row sitting in `done` for an hour must not be written on
            // every one of the 1800 ticks it survives. A session we have never seen
            // before that is already finished still counts — it ended, we just
            // missed the middle.
            if (previous.TryGetValue(s.Id, out var was) && was.State is SessionState.Done or SessionState.Error)
                continue;
            outp.Add(new Record(s, s.Ts > 0 ? s.Ts : now));
        }
        foreach (var (id, s) in previous)
        {
            if (live.Contains(id) || !s.Started) continue;
            outp.Add(new Record(s, s.Ts > 0 ? s.Ts : now));
        }
        // Stable order so a tick that ends several sessions writes them predictably.
        return outp.OrderBy(r => r.EndedAt).ThenBy(r => r.SessionId, StringComparer.Ordinal).ToList();
    }

    // MARK: - Wiring

    /// Where the weight and the diff are measured, off the UI thread. Serial on
    /// purpose: it is what keeps records in the order they happened, and what lets
    /// the enrichment take as long as it needs. A chain of tasks, each continuing the
    /// last — the .NET shape of a serial dispatch queue.
    ///
    /// Enriching *before* the append, rather than appending a second superseding
    /// line, is the difference between one record per ending and two. The protocol
    /// would tolerate two — the last line for a session wins — but the file is also
    /// the thing a person reads.
    private readonly object _writerLock = new();
    private Task _writer = Task.CompletedTask;

    /// Injected in tests, which must not shell out to git or read a home directory.
    public Func<Record, Record> Enrich { get; set; } = Measure;

    // MARK: - Working stretches

    /// When each session's current stretch of work began, while it lasts.
    private readonly Dictionary<string, double> _workingSince = new(StringComparer.Ordinal);
    /// Each session's stretches so far, seeded from its last history line so a
    /// relaunch carries on rather than starting the session's account over.
    private Dictionary<string, List<WorkSpans.Span>> _stretches = new(StringComparer.Ordinal);

    /// Opens and closes stretches as rows enter and leave thinking/tool.
    private void Track(IReadOnlyList<Session> sessions, double now)
    {
        var live = new HashSet<string>(sessions.Select(s => s.Id), StringComparer.Ordinal);
        foreach (var s in sessions)
        {
            if (!_stretches.ContainsKey(s.Id))
                _stretches[s.Id] = Cached(_path).LastOrDefault(r => r.SessionId == s.Id)?.Spans?.ToList() ?? new();
            if (s.State.IsWorking() && !s.Decayed)
            {
                _workingSince.TryAdd(s.Id, now);
            }
            else if (_workingSince.Remove(s.Id, out var start))
            {
                CloseStretch(s.Id, start, now);
            }
        }
        foreach (var (id, start) in _workingSince.ToList())
        {
            if (live.Contains(id)) continue;
            _workingSince.Remove(id);
            CloseStretch(id, start, now);
        }
        _stretches = _stretches.Where(kv => live.Contains(kv.Key) || _previous.ContainsKey(kv.Key))
                               .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
    }

    private void CloseStretch(string id, double start, double end)
    {
        if (end <= start) return;
        var all = WorkSpans.Joined((_stretches.GetValueOrDefault(id) ?? new()).Append(new WorkSpans.Span(start, end)));
        _stretches[id] = all.Count > MaxSpans ? all.GetRange(all.Count - MaxSpans, MaxSpans) : all;
    }

    /// One tick of the session store. `now` is Unix seconds (the current time when null).
    public void Observe(IReadOnlyList<Session> sessions, double? now = null)
    {
        var t = now ?? Session.UnixNow();
        lock (_state)
        {
            try
            {
                if (!_primed)
                {
                    _primed = true;
                    // A session already working at launch has been for a while; from here
                    // on is what can be vouched for.
                    Track(sessions, t);
                    return;
                }
                Track(sessions, t);
                var due = Records(_previous, sessions, t);
                foreach (var r in due)
                    r.Spans = _stretches.TryGetValue(r.SessionId, out var sp) ? sp.ToList() : null;
                if (due.Count == 0) return;
                // A cost seen on an earlier line outlives a later one written without it
                // (the mod's sidecar gone before the row): the last line wins, so it must
                // carry what is known, as `spans` does.
                if (due.Any(r => r.CostUsd is null))
                {
                    var prior = Cached(_path);
                    foreach (var r in due.Where(r => r.CostUsd is null))
                        r.CostUsd = prior.LastOrDefault(p => p.SessionId == r.SessionId)?.CostUsd;
                }
                var enrich = Enrich;
                Enqueue(() => Append(due.Select(enrich).ToList()));
            }
            finally
            {
                var next = new Dictionary<string, Session>(StringComparer.Ordinal);
                foreach (var s in sessions) next.TryAdd(s.Id, s);   // first wins, as `uniquingKeysWith: { a, _ in a }`
                _previous = next;
            }
        }
    }

    private void Enqueue(Action work)
    {
        lock (_writerLock)
        {
            _writer = _writer.ContinueWith(_ =>
            {
                // A failed append costs that append, never the queue behind it.
                try { work(); } catch { /* history is best-effort */ }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    /// Blocks until everything queued has been written. For tests and for a clean
    /// shutdown; no surface ever waits on history.
    public void Flush()
    {
        Task t;
        lock (_writerLock) t = _writer;
        t.Wait();
    }

    /// The default enrichment: ask each agent's own files what the session cost, and
    /// git what moved. Both answer null far more often than not.
    ///
    /// A turn-end total can undercount, because Claude Code flushes its last assistant
    /// message asynchronously and may not have written it yet. That corrects itself:
    /// every record for a session carries the running total, and the reader keeps the
    /// last line — so the next turn, or the row's disappearance, supersedes it.
    public static Record Measure(Record record) => record with
    {
        Weight = WeightReader.Read(record.Agent, record.SessionId, record.Cwd),
        Change = WorkDiff.Shared.Change(record.SessionId, record.Cwd),
    };

    private void Append(IReadOnlyList<Record> records)
    {
        var sb = new StringBuilder();
        foreach (var r in records)
        {
            try { sb.Append(r.JsonLine()).Append('\n'); }
            catch (NotSupportedException) { /* unserialisable: skipped, like compactMap */ }
        }
        if (sb.Length == 0) return;
        var data = new UTF8Encoding(false).GetBytes(sb.ToString());

        // Append mode, not read-modify-write: two frontends (the app and `agentbar
        // watch` on a shared home) must not be able to truncate each other. Under the
        // journal lock, so neither side's prune can replace the file around it; busy
        // past the wait, it appends anyway. One Write call per batch, so a crash costs
        // at most the tail of it. (Windows' FileMode.Append seeks to the end rather than
        // using O_APPEND; the journal lock is what makes that safe between processes.)
        JournalLock.Around(_path, FileLock, _ =>
        {
            try
            {
                if (System.IO.Path.GetDirectoryName(_path) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
                using var f = new FileStream(_path, FileMode.Append, FileAccess.Write,
                                             FileShare.ReadWrite | FileShare.Delete);
                f.Write(data, 0, data.Length);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        });
    }

    // MARK: - Reading and pruning

    /// Every line that still parses, oldest first, one entry per `sessionId` — the
    /// last line for an id wins, which is how a re-written session collapses.
    public static List<Record> Read(string? path = null)
    {
        string text;
        try { text = File.ReadAllText(path ?? FilePath(), Encoding.UTF8); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
                                      or NotSupportedException) { return new(); }
        var byId = new Dictionary<string, Record>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (Record.FromJsonLine(line) is not { } r) continue;  // a torn line is skipped, not fatal
            if (!byId.ContainsKey(r.SessionId)) order.Add(r.SessionId);
            byId[r.SessionId] = r;
        }
        return order.Select(id => byId[id]).ToList();
    }

    /// `Read()` memoised on the file's own `(mtime, size)`.
    ///
    /// The menu can afford a full parse — it happens when someone opens it. The
    /// island footer cannot: it is rebuilt about once a second while an agent works,
    /// and a month of history is up to 5000 lines of JSON. A stat per rebuild
    /// instead, and a re-read only when the file actually moved.
    ///
    /// The list is shared between callers: treat it as read-only.
    public static IReadOnlyList<Record> Cached(string? path = null)
    {
        var p = path ?? FilePath();
        var stamp = Stamp(p);
        lock (CacheLock)
        {
            if (_cache is { } c && c.Path == p && c.Stamp == stamp) return c.Records;
        }
        var records = Read(p);
        lock (CacheLock) _cache = (p, stamp, records);
        return records;
    }

    private static (long Ticks, long Size) Stamp(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            return fi.Exists ? (fi.LastWriteTimeUtc.Ticks, fi.Length) : (0, 0);
        }
        catch { return (0, 0); }
    }

    private static readonly object CacheLock = new();
    /// Held by append and prune, for the reason `DecisionLedger.FileLock` gives. The
    /// in-process half of `JournalLock`.
    public static readonly object FileLock = new();
    private static (string Path, (long, long) Stamp, List<Record> Records)? _cache;

    /// Called on launch and every few hours after. Rewrites the file only when
    /// something actually goes — an old session, or the earlier lines of one that
    /// was written more than once — so the common case costs a read and nothing else.
    public static void Prune(string? path = null, double? now = null)
    {
        var p = path ?? FilePath();
        var t = now ?? Session.UnixNow();
        JournalLock.Around(p, FileLock, outcome =>
        {
            // Busy past the wait means the other writer is mid-prune: not ours to redo.
            if (outcome == JournalLock.Outcome.Busy) return;
            PruneLocked(p, t);
        });
    }

    private static void PruneLocked(string path, double now)
    {
        string text;
        try { text = File.ReadAllText(path, Encoding.UTF8); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        // Counted as lines, not as sessions: `Read` collapses a session written on
        // every turn into one record, and comparing collapsed counts meant a file of
        // nothing but repeats was never compacted.
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
        var all = Read(path);
        var kept = all.Where(r => now - r.EndedAt <= MaxAge).ToList();
        if (kept.Count > MaxRecords) kept = kept.GetRange(kept.Count - MaxRecords, MaxRecords);
        if (kept.Count == lines) return;

        var body = string.Join("\n", kept.Select(r => r.JsonLine()));
        var tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(tmp, body.Length == 0 ? "" : body + "\n", new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(tmp); } catch { /* best effort */ }
        }
    }
}
