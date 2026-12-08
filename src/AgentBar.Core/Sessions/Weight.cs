using System.Globalization;
using System.Text;
using System.Text.Json;
using AgentBar.Core.Home;
using AgentBar.Core.Json;
using AgentBar.Core.Usage;

namespace AgentBar.Core.Sessions;

/// What a session cost, read out of the agent's own local files.
///
/// Three of the ten agents keep an honest per-session number on disk and the other
/// seven keep nothing, so the type has to make "we could not measure this" a first
/// class answer rather than a zero. Every reader here returns null on a miss; none of
/// them estimates, and none of them touches the network.
///
/// **The four components are stored separately on purpose.** The agents do not agree
/// on what "tokens" means: Claude's `usage` reports cache reads alongside the rest,
/// Codex folds cached input *into* its input count, Copilot keeps every category apart.
/// On one real session the difference between including cache reads and not is 2.1 M
/// against 222.9 M — a hundred-fold, from one definitional choice. Summing them into a
/// single integer at the point of writing would bake that choice into the file where
/// nobody could see it.
public readonly record struct Weight(long Input = 0, long Output = 0, long CacheWrite = 0,
                                     long CacheRead = 0, string Source = "")
{
    /// Which reader produced this, so a surprising number can be traced to a file.
    public string Source { get; init; } = Source ?? "";

    /// The number the UI shows. Cache reads are left out: they dwarf everything else and
    /// reflect how long a conversation is, not how much work it did. This is the same
    /// formula `UsageCenter` already uses for the island's Claude line, so the live quota
    /// and the day's account cannot quietly disagree.
    public long Total => Input + Output + CacheWrite;

    public bool IsEmpty => Input == 0 && Output == 0 && CacheWrite == 0 && CacheRead == 0;

    public static Weight operator +(Weight a, Weight b) =>
        new(a.Input + b.Input, a.Output + b.Output, a.CacheWrite + b.CacheWrite, a.CacheRead + b.CacheRead,
            string.IsNullOrEmpty(a.Source) ? b.Source : a.Source);

    /// The `weight` object of a history record.
    public Dictionary<string, object> Json() => new()
    {
        ["in"] = Input, ["out"] = Output, ["cacheWrite"] = CacheWrite, ["cacheRead"] = CacheRead, ["src"] = Source,
    };

    /// Null unless `json` is an object; missing or non-numeric fields read as zero.
    public static Weight? FromJson(JsonElement? json)
    {
        if (json is not { ValueKind: JsonValueKind.Object } o) return null;
        return new Weight(
            JsonRead.NSNumberIntValue(JsonRead.Get(o, "in")) ?? 0,
            JsonRead.NSNumberIntValue(JsonRead.Get(o, "out")) ?? 0,
            JsonRead.NSNumberIntValue(JsonRead.Get(o, "cacheWrite")) ?? 0,
            JsonRead.NSNumberIntValue(JsonRead.Get(o, "cacheRead")) ?? 0,
            JsonRead.AsString(JsonRead.Get(o, "src")) ?? "");
    }
}

/// The token accounting half of `Weight.swift`'s `WeightReader` (the transcript lookup
/// lives in `WeightReader.cs`).
public static partial class WeightReader
{
    /// The one entry point. `agent` and `sessionId` come straight off the history
    /// record; `cwd` only fast-paths Claude's transcript lookup.
    ///
    /// Blocking file I/O — call it off the UI thread. `HistoryStore` does.
    public static Weight? Read(string agent, string sessionId, string cwd) => agent switch
    {
        "claude" => Claude(sessionId, cwd),
        "codex" => Codex(sessionId),
        "copilot" => Copilot(sessionId),
        _ => null,
    };

    // MARK: - The shared transcript decode

    /// The four numbers one assistant transcript line reports.
    ///
    /// The **only** place `message.usage` is decoded. `UsageCenter` sums it over a rolling
    /// five-hour window and this file sums it over one session; two copies of these field
    /// names would drift the moment a provider adds a fifth category.
    ///
    /// Null for every line that is not an assistant message carrying usage — which is
    /// most of them.
    public static (string? Id, DateTimeOffset? At, Weight Weight)? Usage(JsonElement o)
    {
        if (JsonRead.AsString(JsonRead.Get(o, "type")) != "assistant") return null;
        if (JsonRead.Get(o, "message") is not { ValueKind: JsonValueKind.Object } message) return null;
        if (JsonRead.Get(message, "usage") is not { ValueKind: JsonValueKind.Object } u) return null;
        var w = new Weight(JsonRead.AsInt(JsonRead.Get(u, "input_tokens")) ?? 0,
                           JsonRead.AsInt(JsonRead.Get(u, "output_tokens")) ?? 0,
                           JsonRead.AsInt(JsonRead.Get(u, "cache_creation_input_tokens")) ?? 0,
                           JsonRead.AsInt(JsonRead.Get(u, "cache_read_input_tokens")) ?? 0,
                           "claude-transcript");
        var at = JsonRead.AsString(JsonRead.Get(o, "timestamp")) is { } ts ? ParseISO(ts) : null;
        return (JsonRead.AsString(JsonRead.Get(message, "id")), at, w);
    }

    // MARK: - Claude Code

    private sealed class ClaudeState
    {
        public long Offset;
        public Weight Weight;
        public HashSet<string> Seen = new(StringComparer.Ordinal);
    }

    private static readonly object CacheLock = new();
    /// Per transcript: how far we have read, the running total, and the message ids
    /// already counted. A session is written to `history.jsonl` once per turn, so without
    /// this the last turn of a long session re-parses tens of megabytes.
    private static readonly Dictionary<string, ClaudeState> ClaudeCache = new(StringComparer.Ordinal);

    public static Weight? Claude(string sessionId, string cwd, string? home = null)
    {
        if (Transcript(sessionId, cwd, home) is not { } path) return null;
        long size;
        try { size = new FileInfo(path).Length; }
        catch (IOException) { size = 0; }
        catch (UnauthorizedAccessException) { size = 0; }

        ClaudeState state;
        lock (CacheLock)
        {
            state = ClaudeCache.TryGetValue(path, out var s)
                ? new ClaudeState { Offset = s.Offset, Weight = s.Weight, Seen = new HashSet<string>(s.Seen, StringComparer.Ordinal) }
                : new ClaudeState();
        }
        // A transcript that shrank was replaced, not appended to; start over.
        if (state.Offset > size) state = new ClaudeState();

        if (state.Offset < size)
        {
            var (w, ids, consumed) = Scan(path, state.Offset, state.Seen);
            state.Weight += w;
            state.Seen.UnionWith(ids);
            state.Offset += consumed;
        }

        lock (CacheLock) ClaudeCache[path] = state;

        if (state.Weight.IsEmpty) return null;
        return state.Weight with { Source = "claude-transcript" };
    }

    /// Reads the bytes appended since `offset` and folds them into one weight.
    ///
    /// One assistant message spans several transcript lines — one per content block —
    /// each repeating the same `usage` object verbatim, so the same numbers appear two or
    /// three times. Deduping by `message.id` is not a nicety: on a real session it is the
    /// difference between 665 messages and 1329 lines.
    private static (Weight, HashSet<string>, long) Scan(string path, long offset, IReadOnlySet<string> seen)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        byte[] data;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            fs.Seek(offset, SeekOrigin.Begin);
            using var ms = new MemoryStream();
            fs.CopyTo(ms);
            data = ms.ToArray();
        }
        catch (IOException) { return (default, ids, 0); }
        catch (UnauthorizedAccessException) { return (default, ids, 0); }
        if (data.Length == 0) return (default, ids, 0);
        // Everything after the last newline is a line still being written.
        var lastBreak = Array.LastIndexOf(data, (byte)'\n');
        if (lastBreak < 0) return (default, ids, 0);
        var complete = lastBreak + 1;

        var total = new Weight();
        foreach (var line in Encoding.UTF8.GetString(data, 0, complete).Split('\n'))
        {
            if (line.Length == 0 || !line.Contains("\"usage\"", StringComparison.Ordinal)
                || !line.Contains("\"assistant\"", StringComparison.Ordinal)) continue;
            using var doc = JsonRead.Parse(Encoding.UTF8.GetBytes(line));
            if (doc is null || Usage(doc.RootElement) is not { } parsed) continue;
            if (parsed.Id is { } id)
            {
                if (seen.Contains(id) || !ids.Add(id)) continue;
            }
            total += parsed.Weight;
        }
        return (total, ids, complete);
    }

    // MARK: - Codex

    /// Codex writes one rollout file per thread and stamps a cumulative
    /// `total_token_usage` into it on every turn, so the last one is the session total.
    ///
    /// The fragile step is the identity, not the numbers: AgentBar's adapter writes
    /// `codex-<thread-id>` (`scripts/hooks/codex/notify.js`), and its two fallbacks — a
    /// turn id and a pid — match no rollout file at all. So this looks the file up and
    /// returns null when it is not there. A wrong number would be worse than none.
    public static Weight? Codex(string sessionId, string? @base = null)
    {
        var id = sessionId.StartsWith("codex-", StringComparison.Ordinal) ? sessionId[6..] : sessionId;
        if (id.Length == 0 || Rollout(id, @base) is not { } path) return null;
        string text;
        try { text = ReadShared(path); }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        return CodexRollout(text);
    }

    /// `%CODEX_HOME%`, or `%USERPROFILE%\.codex`. Passed in by tests, which must not depend
    /// on whichever of those the machine running them happens to have.
    public static string CodexHome() =>
        Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } h ? h : Path.Combine(AgentBarHome.RealHome, ".codex");

    /// The rollout file `rollout-…-<id>.jsonl` anywhere under `<base>/sessions`, or null.
    public static string? Rollout(string id, string? @base = null)
    {
        var sessions = Path.Combine(@base ?? CodexHome(), "sessions");
        if (!Directory.Exists(sessions)) return null;
        var suffix = "-" + id + ".jsonl";
        try
        {
            var opts = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System, IgnoreInaccessible = true };
            foreach (var f in Directory.EnumerateFiles(sessions, "*.jsonl", opts))
            {
                var name = Path.GetFileName(f);
                if (name.StartsWith('.')) continue;
                if (name.EndsWith(suffix, StringComparison.Ordinal)) return f;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return null;
    }

    /// Pure, over the rollout's text. `total_token_usage` is cumulative for the file, so
    /// the last `token_count` event wins and nothing is summed.
    ///
    /// Codex counts cached input *inside* `input_tokens`, unlike the other two, so it is
    /// split back out here — otherwise the same conversation would look bigger under Codex
    /// than under Claude purely because of how the provider phrases its report.
    public static Weight? CodexRollout(string text)
    {
        Weight? outp = null;
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!line.Contains("token_count", StringComparison.Ordinal)) continue;
            using var doc = JsonRead.Parse(Encoding.UTF8.GetBytes(line));
            if (doc is null) continue;
            var o = doc.RootElement;
            if (JsonRead.Get(o, "payload") is not { ValueKind: JsonValueKind.Object } payload) continue;
            if (JsonRead.AsString(JsonRead.Get(payload, "type")) != "token_count") continue;
            if (JsonRead.Get(payload, "info") is not { ValueKind: JsonValueKind.Object } info) continue;
            if (JsonRead.Get(info, "total_token_usage") is not { ValueKind: JsonValueKind.Object } t) continue;
            var cached = JsonRead.AsInt(JsonRead.Get(t, "cached_input_tokens")) ?? 0;
            outp = new Weight(Math.Max(0, (JsonRead.AsInt(JsonRead.Get(t, "input_tokens")) ?? 0) - cached),
                              JsonRead.AsInt(JsonRead.Get(t, "output_tokens")) ?? 0,
                              JsonRead.AsInt(JsonRead.Get(t, "cache_write_input_tokens")) ?? 0,
                              cached,
                              "codex-rollout");
        }
        return outp is { IsEmpty: false } w ? w : null;
    }

    /// Reads a file another process may still be appending to.
    internal static string ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(fs, Encoding.UTF8);
        return r.ReadToEnd();
    }

    // MARK: - Copilot

    /// Copilot CLI keeps a SQLite database whose `assistant_usage_events` rows carry the
    /// session id verbatim — the same string AgentBar already writes into
    /// `history.jsonl`, so there is nothing to match up.
    ///
    /// Opened **read-only**, and that is not a precaution about our own writes: a normal
    /// open of a WAL database can checkpoint the log of the process that owns it.
    /// Read-only or not at all.
    public static Weight? Copilot(string sessionId, string? @base = null)
    {
        if (sessionId.Length == 0) return null;
        using var db = OpenCopilotDB(@base);
        if (db is null) return null;
        const string sql = """
            SELECT coalesce(sum(input_tokens), 0), coalesce(sum(output_tokens), 0),
                   coalesce(sum(cache_write_tokens), 0), coalesce(sum(cache_read_tokens), 0)
            FROM assistant_usage_events WHERE session_id = ?
            """;
        if (Sqlite.QueryRow(db, sql, 4, sessionId) is not { } r) return null;
        var w = new Weight(r[0], r[1], r[2], r[3], "copilot-db");
        return w.IsEmpty ? null : w;
    }

    /// `%COPILOT_HOME%`, or `%USERPROFILE%\.copilot`.
    public static string CopilotHome() =>
        Environment.GetEnvironmentVariable("COPILOT_HOME") is { Length: > 0 } h ? h : Path.Combine(AgentBarHome.RealHome, ".copilot");

    /// **Read-only, and it has to stay that way.** One opener, so there is no second
    /// place for that promise to be forgotten (`Sqlite.OpenReadOnly`).
    public static Sqlite.Db? OpenCopilotDB(string? @base = null) =>
        Sqlite.OpenReadOnly(Path.Combine(@base ?? CopilotHome(), "session-store.db"));

    /// What Copilot charged itself over one **local** day, in the unit it bills in.
    public readonly record struct CopilotSpend(long NanoAIU = 0, long Tokens = 0, long Events = 0);

    /// `created_at` is UTC ISO-8601 text, so the boundary is computed here and passed as a
    /// range: a string prefix would take somebody else's day on either side of midnight,
    /// and be wrong by a whole evening in half the world.
    public static CopilotSpend? CopilotSpendOn(DateTimeOffset? day = null, TimeZoneInfo? zone = null, string? @base = null)
    {
        using var db = OpenCopilotDB(@base);
        if (db is null) return null;
        zone ??= TimeZoneInfo.Local;
        var (start, end) = DayBounds(day ?? DateTimeOffset.Now, zone);
        const string sql = """
            SELECT coalesce(sum(total_nano_aiu), 0),
                   coalesce(sum(input_tokens + output_tokens + cache_write_tokens), 0),
                   count(*)
            FROM assistant_usage_events WHERE created_at >= ? AND created_at < ?
            """;
        // Cache reads are left out of `tokens` for the same reason `Weight.Total` leaves
        // them out: they are two orders of magnitude larger than the rest and are not
        // what a turn spends.
        if (Sqlite.QueryRow(db, sql, 3, UtcStamp(start), UtcStamp(end)) is not { } r) return null;
        return new CopilotSpend(r[0], r[1], r[2]);
    }

    /// The start of `day`'s local day in `zone`, and the start of the next one — a DST
    /// day is 23 or 25 hours, not 24.
    public static (DateTimeOffset Start, DateTimeOffset End) DayBounds(DateTimeOffset day, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(day, zone).DateTime.Date;
        return (AtLocal(local, zone), AtLocal(local.AddDays(1), zone));
    }

    /// A wall-clock time in `zone` as an instant. A time skipped by a DST jump moves
    /// forward an hour (Calendar does the same); an ambiguous one takes the earlier.
    public static DateTimeOffset AtLocal(DateTime wall, TimeZoneInfo zone)
    {
        wall = DateTime.SpecifyKind(wall, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(wall)) wall = wall.AddHours(1);
        var offset = zone.IsAmbiguousTime(wall) ? zone.GetAmbiguousTimeOffsets(wall).Max() : zone.GetUtcOffset(wall);
        return new DateTimeOffset(wall, offset);
    }

    /// The exact text shape the column uses ("2026-09-16T19:36:51.160Z"), so the
    /// comparison is a plain lexicographic one and SQLite needs no date support.
    public static string UtcStamp(DateTimeOffset d) =>
        d.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
}
