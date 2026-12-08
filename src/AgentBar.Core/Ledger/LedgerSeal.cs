using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentBar.Core.Json;
using AgentBar.Core.Rules;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Ledger;

/// What loading the key came to.
public abstract record LedgerKeyLoad
{
    public sealed record Existing(byte[] Key) : LedgerKeyLoad;
    /// There was none, and this one was just made.
    public sealed record Created(byte[] Key) : LedgerKeyLoad;
    public sealed record Unavailable(string Why) : LedgerKeyLoad;
}

/// Where the seal's key and the chain's head are kept. On Windows the app's store keeps
/// both under DPAPI (`ProtectedData`, CurrentUser) in a file of its own — the platform
/// half lives in the app project, behind this interface; tests hand in their own, so no
/// test ever reaches the person's key.
///
/// Every implementation must never show anything on screen and never ask where to keep
/// the key: a store that cannot keep it says so (`Unavailable`), and rows go in
/// unsealed.
public interface ILedgerKeyStore
{
    /// The key, made the first time. An existing key that cannot be read is NEVER
    /// replaced: that would make every seal it made unverifiable.
    LedgerKeyLoad LoadKey();
    LedgerSeal.HeadMark? Head(string account);
    bool SetHead(LedgerSeal.HeadMark head, string account);
}

/// No key, ever: every row goes in chained and unsealed.
public sealed class UnavailableLedgerKeyStore : ILedgerKeyStore
{
    public string Reason { get; }
    public UnavailableLedgerKeyStore(string reason) => Reason = reason;
    public LedgerKeyLoad LoadKey() => new LedgerKeyLoad.Unavailable(Reason);
    public LedgerSeal.HeadMark? Head(string account) => null;
    public bool SetHead(LedgerSeal.HeadMark head, string account) => false;
}

/// A key and heads in memory. For tests, and for nothing else.
public sealed class MemoryLedgerKeyStore : ILedgerKeyStore
{
    private readonly object _lock = new();
    private byte[]? _key;
    private readonly Dictionary<string, LedgerSeal.HeadMark> _heads = new();

    public MemoryLedgerKeyStore(byte[]? key = null) => _key = key;

    public LedgerKeyLoad LoadKey()
    {
        lock (_lock)
        {
            if (_key is { } k) return new LedgerKeyLoad.Existing(k);
            var made = RandomNumberGenerator.GetBytes(32);
            _key = made;
            _heads.Clear();       // as the real store does on a new key
            return new LedgerKeyLoad.Created(made);
        }
    }

    /// The key gone, the way deleting the store's item would leave it.
    public void DeleteKey()
    {
        lock (_lock) _key = null;
    }

    public LedgerSeal.HeadMark? Head(string account)
    {
        lock (_lock) return _heads.TryGetValue(account, out var h) ? h : null;
    }

    public bool SetHead(LedgerSeal.HeadMark head, string account)
    {
        lock (_lock) _heads[account] = head;
        return true;
    }
}

/// The seal on `decisions.jsonl`: a hash chain through every row, and on the rows
/// AgentBar writes, an HMAC under a key only AgentBar holds.
///
/// The ledger is the record of every permission an agent was given. A record like that
/// is only worth showing somebody if it can also say nobody has quietly edited it since,
/// and a plain JSON Lines file says nothing of the kind. So each row carries two things
/// (`docs/protocol.md`, "The chain"):
///
/// - `prev`, the SHA-256 of the line before it, exactly as it sits in the file. A row
///   edited, removed, inserted or moved breaks the link of the row after it.
/// - `mac`, an HMAC-SHA256 over the row's own bytes, `prev` included, under a 32-byte
///   key AgentBar made once and keeps protected for the signed-in user. Without the key
///   a link can be forged and a seal cannot.
///
/// The last row AgentBar sealed is also kept beside the key (`HeadMark`), so cutting the
/// tail off, or replacing the file with an older copy, is caught as well as an edit is.
///
/// **This file never decides whether a row is written.** It turns rows into bytes and
/// nothing more. It never waits on the key store: the key is loaded once, off the
/// approval path, and until it is there — or when the store says no — rows go in
/// chained but unsealed, which `LedgerVerify` reports as exactly that. The head is saved
/// on a queue of its own after the row is already on disk. A seal that cannot be made
/// costs the seal, never the row and never the answer it records (rule 3).
public sealed class LedgerSeal
{
    /// The last line AgentBar sealed: its hash, where it was, and when.
    public sealed record HeadMark(string Hash, int Line, double Ts)
    {
        public string ToJson() => new JsonObject { ["hash"] = Hash, ["line"] = Line, ["ts"] = Ts }.ToJsonString();

        public static HeadMark? FromJson(string text)
        {
            using var doc = JsonRead.Parse(Encoding.UTF8.GetBytes(text));
            if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            var o = doc.RootElement;
            if (JsonRead.AsString(JsonRead.Get(o, "hash")) is not { } hash || JsonRead.AsInt(JsonRead.Get(o, "line")) is not { } line
                || JsonRead.AsNumberNotBool(JsonRead.Get(o, "ts")) is not { } ts)
                return null;
            return new HeadMark(hash, (int)Math.Clamp(line, 0, int.MaxValue), ts);
        }
    }

    /// No key until the app hands in its store (`Install`): a test process and any other
    /// host of this code get no key at all, so nothing but AgentBar itself can ever touch
    /// its key — and a test that wants a seal hands in its own store.
    public static LedgerSeal Shared { get; private set; } =
        new(new UnavailableLedgerKeyStore("only AgentBar holds the key"));

    /// Called once by the app at launch, before anything is written, with its own store.
    public static void Install(ILedgerKeyStore store) => Shared = new LedgerSeal(store);

    public ILedgerKeyStore Store { get; }

    private enum KeyPhase { Unknown, Loading, Ready, Unavailable }

    private readonly object _lock = new();
    private KeyPhase _phase = KeyPhase.Unknown;
    private byte[]? _key;
    private string _why = "";
    private DateTime _failedAt;
    /// Set when the key was made in this run while the file already holds seals made
    /// under another: the next append starts a new segment (`reason: "rekey"`).
    private bool _rekeyPending;
    private string? _headError;
    private readonly Dictionary<string, (FileIdentity Id, Tail Tail)> _tails = new();
    private readonly SemaphoreSlim _keyTurn = new(1, 1);
    private readonly object _headQueue = new();
    private Task _headTail = Task.CompletedTask;

    /// How long a refusal from the store stands before it is asked again.
    public static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(300);

    public LedgerSeal(ILedgerKeyStore store) => Store = store;

    // MARK: - The key

    /// Loads the key, making it the first time, waiting for it. Never from the approval
    /// path: at launch, and from verification. Every load takes one turn, so two can
    /// never both find no key and both make one.
    public void Warm()
    {
        _keyTurn.Wait();
        try { Load(); }
        finally { _keyTurn.Release(); }
    }

    public void WarmInBackground() => Task.Run(Warm);

    private void Load()
    {
        lock (_lock)
        {
            if (_phase == KeyPhase.Ready) return;
            _phase = KeyPhase.Loading;
        }
        LedgerKeyLoad loaded;
        try { loaded = Store.LoadKey(); }
        catch (Exception e) { loaded = new LedgerKeyLoad.Unavailable(e.Message); }
        lock (_lock)
        {
            switch (loaded)
            {
                case LedgerKeyLoad.Existing { Key.Length: 32 } x:
                    _key = x.Key;
                    _phase = KeyPhase.Ready;
                    break;
                case LedgerKeyLoad.Created { Key.Length: 32 } c:
                    _key = c.Key;
                    _phase = KeyPhase.Ready;
                    _rekeyPending = true;
                    break;
                case LedgerKeyLoad.Unavailable u:
                    _why = u.Why;
                    _phase = KeyPhase.Unavailable;
                    _failedAt = DateTime.UtcNow;
                    break;
                default:
                    _why = "a key of the wrong length";
                    _phase = KeyPhase.Unavailable;
                    _failedAt = DateTime.UtcNow;
                    break;
            }
        }
    }

    /// The key if it is already in memory. Never waits: a row written before the key is
    /// loaded, or while the store refuses, goes in unsealed, and the loading is started
    /// (or retried) for the next one.
    public byte[]? Key
    {
        get
        {
            lock (_lock)
            {
                switch (_phase)
                {
                    case KeyPhase.Ready:
                        return _key;
                    case KeyPhase.Loading:
                        return null;
                    case KeyPhase.Unknown:
                        _phase = KeyPhase.Loading;
                        WarmInBackground();
                        return null;
                    default:
                        if (DateTime.UtcNow - _failedAt > RetryAfter)
                        {
                            _phase = KeyPhase.Loading;
                            WarmInBackground();
                        }
                        return null;
                }
            }
        }
    }

    /// The key, waiting for it if need be — for verification only, which runs off the
    /// UI thread and answers nothing.
    public byte[]? KeyForVerifying()
    {
        if (Key is { } k) return k;
        Warm();
        lock (_lock) return _phase == KeyPhase.Ready ? _key : null;
    }

    /// Why rows are going in unsealed, when they are. Null while all is well.
    public string? Trouble
    {
        get
        {
            lock (_lock)
            {
                if (_phase == KeyPhase.Unavailable) return $"No key: {_why}.";
                if (_headError is { } h) return $"The chain head could not be saved: {h}.";
                return null;
            }
        }
    }

    // MARK: - The head

    public HeadMark? Head(string path)
    {
        try { return Store.Head(Account(path)); }
        catch (Exception) { return null; }
    }

    /// One record per ledger file, so a sandbox copy (`AGENTBAR_HOME`) and the real one
    /// never compare their files against each other's head.
    public static string Account(string path)
    {
        string full;
        try { full = System.IO.Path.GetFullPath(path); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { full = path; }
        return "head-" + Hash(Encoding.UTF8.GetBytes(full))[..16];
    }

    /// Saved after the row is on disk, on a queue of its own: the store is never between
    /// a decision and its answer. The latest wins; a crash in between costs at most the
    /// tail since the last save, which then reads as unsealed, not lost.
    private void SaveHead(HeadMark head, string path)
    {
        var account = Account(path);
        lock (_headQueue)
        {
            _headTail = _headTail.ContinueWith(_ =>
            {
                bool ok;
                try { ok = Store.SetHead(head, account); }
                catch (Exception) { ok = false; }
                lock (_lock) _headError = ok ? null : "the store refused the write";
            }, TaskScheduler.Default);
        }
    }

    /// For tests: waits until every head save so far has landed, and any key load.
    public void Flush()
    {
        Task t;
        lock (_headQueue) t = _headTail;
        t.Wait();
        _keyTurn.Wait();
        _keyTurn.Release();
    }

    // MARK: - The format

    public static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public static string Mac(ReadOnlySpan<byte> body, byte[] key) =>
        Convert.ToHexString(HMACSHA256.HashData(key, body)).ToLowerInvariant();

    /// `,"mac":"` + 64 hex + `"}`.
    public const int MacSuffixLength = 74;
    private static readonly byte[] MacPrefix = Encoding.ASCII.GetBytes(",\"mac\":\"");

    /// The row with its seal: the body's closing brace becomes `,"mac":"…"}`. The seal
    /// goes last and is taken off the same way, so checking it needs no canonical JSON —
    /// the bytes on disk are the bytes that were sealed, in any language that writes them.
    public static byte[] Sealed(byte[] body, byte[]? key)
    {
        if (key is null || body.Length == 0 || body[^1] != (byte)'}') return body;
        var suffix = Encoding.ASCII.GetBytes($",\"mac\":\"{Mac(body, key)}\"}}");
        var output = new byte[body.Length - 1 + suffix.Length];
        body.AsSpan(0, body.Length - 1).CopyTo(output);
        suffix.CopyTo(output, body.Length - 1);
        return output;
    }

    /// The bytes that were sealed and the seal, when the line ends in one.
    public static (byte[] Body, string Mac)? Unsealed(byte[] line)
    {
        if (line.Length <= MacSuffixLength + 1) return null;
        var tail = line.AsSpan(line.Length - MacSuffixLength);
        if (!tail.StartsWith(MacPrefix) || tail[^1] != (byte)'}' || tail[^2] != (byte)'"') return null;
        var hex = tail.Slice(8, 64);
        foreach (var b in hex)
            if (!(b is >= 48 and <= 57 || b is >= 97 and <= 102)) return null;
        var body = new byte[line.Length - MacSuffixLength + 1];
        line.AsSpan(0, line.Length - MacSuffixLength).CopyTo(body);
        body[^1] = (byte)'}';
        return (body, Encoding.ASCII.GetString(hex));
    }

    /// Sorted keys, compact — the shape the macOS app writes a row in. (Only ever compared
    /// as bytes on disk, so another writer's spacing is equally fine.)
    public static byte[]? Serialize(JsonObject o)
    {
        try { return Encoding.UTF8.GetBytes(RulesStore.Sorted(o)!.ToJsonString()); }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException) { return null; }
    }

    /// One line of the file: its number as an editor numbers it, where it starts, and its
    /// bytes up to the newline, never re-encoded — a hash is only worth something over
    /// the exact bytes.
    public sealed record LineBytes(int Number, int Offset, byte[] Bytes);

    /// The non-empty lines of `data`.
    public static List<LineBytes> Lines(byte[] data)
    {
        var output = new List<LineBytes>();
        var number = 0;
        var start = 0;
        while (start <= data.Length)
        {
            var rel = Array.IndexOf(data, (byte)0x0A, start);
            var end = rel < 0 ? data.Length : rel;
            number++;
            if (end > start) output.Add(new LineBytes(number, start, data[start..end]));
            if (end == data.Length) break;
            start = end + 1;
        }
        return output;
    }

    /// Whether this line is the chain's own bookkeeping rather than a decision.
    public static bool IsCheckpoint(byte[] line)
    {
        using var doc = JsonRead.Parse(line);
        return doc is not null && doc.RootElement.ValueKind == JsonValueKind.Object
            && JsonRead.AsString(JsonRead.Get(doc.RootElement, "kind")) == "checkpoint";
    }

    // MARK: - Appending

    /// What a scan of the file found: enough to link the next row to it.
    public sealed record Tail
    {
        public int Size { get; init; }
        public int Lines { get; init; }
        public byte[]? Last { get; init; }
        /// Some line already carries a link: the chain has begun.
        public bool Chained { get; init; }
        /// Some line already carries a seal.
        public bool SealedAny { get; init; }
        public bool EndsWithNewline { get; init; } = true;
    }

    public static Tail TailOf(byte[] data)
    {
        var all = Lines(data);
        return new Tail
        {
            Size = data.Length,
            Lines = all.Count,
            Last = all.Count > 0 ? all[^1].Bytes : null,
            Chained = data.AsSpan().IndexOf("\"prev\":\""u8) >= 0,
            SealedAny = data.AsSpan().IndexOf(",\"mac\":\""u8) >= 0,
            EndsWithNewline = data.Length == 0 || data[^1] == 0x0A,
        };
    }

    /// Bytes ready to append, and what they leave behind.
    public sealed class Prepared
    {
        public List<byte> Data { get; } = new();
        public int Lines { get; set; }
        public byte[]? Last { get; set; }
        public bool LastSealed { get; set; }
        public bool Chained { get; set; }
        public bool SealedAny { get; set; }

        internal void Emit(JsonObject obj, bool seal, byte[]? key)
        {
            var o = (JsonObject)obj.DeepClone();
            o["prev"] = Last is { } l ? Hash(l) : "";
            if (Serialize(o) is not { } body) return;
            var sealIt = seal && key is not null;
            var line = sealIt ? Sealed(body, key) : body;
            Data.AddRange(line);
            Data.Add(0x0A);
            Last = line;
            Lines++;
            LastSealed = sealIt;
            Chained = true;
            SealedAny = SealedAny || sealIt;
        }
    }

    /// The rows as linked (and, with the key, sealed) lines that follow on from what
    /// `path` holds now. Called under the journal lock. Never fails: a file it cannot
    /// read is treated as empty, so the row still goes in, starting a chain the verifier
    /// will report as cut off.
    public Prepared Chain(IReadOnlyList<JsonObject> rows, string path, double now)
    {
        var key = Key;
        var (tail, whole) = CurrentTail(path);
        var p = new Prepared { Lines = tail.Lines, Last = tail.Last, Chained = tail.Chained, SealedAny = tail.SealedAny };
        if (!tail.EndsWithNewline) p.Data.Add(0x0A);

        // Everything already in the file, as it will be once the newline is in.
        string Before()
        {
            var bytes = (whole ?? Array.Empty<byte>()).ToList();
            if (!tail.EndsWithNewline) bytes.Add(0x0A);
            return Hash(bytes.ToArray());
        }

        bool rekey;
        lock (_lock)
        {
            rekey = _rekeyPending && key is not null && tail.SealedAny;
            if (_rekeyPending && key is not null) _rekeyPending = false;
        }

        if (!tail.Chained && tail.Lines > 0)
        {
            // Rows from before the chain: frozen as they are by the line that starts it.
            p.Emit(Checkpoint("start", now, Before()), true, key);
        }
        else if (rekey)
        {
            // A key made in this run, over seals made with another: say so, sealed with
            // the new one, so what came before is reported as unverifiable rather than
            // as edited.
            p.Emit(Checkpoint("rekey", now, Before()), true, key);
        }
        foreach (var r in rows) p.Emit(r, true, key);
        return p;
    }

    public static JsonObject Checkpoint(string reason, double now, string before, JsonObject? extra = null)
    {
        var o = new JsonObject
        {
            ["v"] = 1, ["kind"] = "checkpoint", ["reason"] = reason, ["ts"] = (long)now,
            ["before"] = before, ["by"] = "app",
        };
        if (extra is not null)
            foreach (var kv in extra) o[kv.Key] = kv.Value?.DeepClone();
        return o;
    }

    /// What tells one file from its replacement: created when, written when, how long.
    /// (macOS used the inode; NTFS's file index needs a handle, and a replaced file has a
    /// new creation time anyway.)
    private readonly record struct FileIdentity(long Created, long Written, long Size);

    private static FileIdentity? Identity(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return null;
            return new FileIdentity(info.CreationTimeUtc.Ticks, info.LastWriteTimeUtc.Ticks, info.Length);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// The file's tail, from memory when nothing else has written since our last append
    /// (same file, same size), else from a fresh read. The whole file is handed back
    /// only when it was read.
    private (Tail, byte[]?) CurrentTail(string path)
    {
        var id = Identity(path);
        (FileIdentity Id, Tail Tail) cached;
        bool have;
        bool rekeyWanted;
        lock (_lock)
        {
            have = _tails.TryGetValue(path, out cached);
            rekeyWanted = _rekeyPending;
        }
        // A file that has not begun its chain is read whole: it needs the bytes for the
        // line that begins it.
        if (id is { } i && have && cached.Id == i && (cached.Tail.Chained || cached.Tail.Lines == 0)
            && !(cached.Tail.SealedAny && rekeyWanted))
            return (cached.Tail, null);
        byte[] data;
        try { data = File.ReadAllBytes(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
                                      or NotSupportedException)
        {
            return (new Tail(), null);
        }
        return (TailOf(data), data);
    }

    /// After the bytes reached the file: remember where the chain ends, and save the head
    /// when the last line is one of ours.
    public void DidWrite(Prepared p, string path, double now)
    {
        if (Identity(path) is not { } id) return;
        var t = new Tail
        {
            Size = (int)Math.Min(id.Size, int.MaxValue), Lines = p.Lines, Last = p.Last, Chained = p.Chained,
            SealedAny = p.SealedAny, EndsWithNewline = true,
        };
        lock (_lock) _tails[path] = (id, t);
        if (p.LastSealed && p.Last is { } last) SaveHead(new HeadMark(Hash(last), p.Lines, now), path);
    }

    /// Forget what is cached about `path`: it was replaced by something else.
    public void ForgetTail(string path)
    {
        lock (_lock) _tails.Remove(path);
    }

    // MARK: - Pruning

    /// The pruned file: the lines this version cannot read, word for word, then a
    /// checkpoint saying what was dropped and how the record stood before the drop, then
    /// the rows that stay, linked again from the checkpoint.
    ///
    /// A row is sealed again only when AgentBar can vouch for it: its own seal was
    /// checked and matched, or the chain was intact up to a seal after it that was. A
    /// record that was already broken stays broken: the checkpoint says so, sealed, and
    /// every later verification repeats it. A prune does not launder an edit.
    ///
    /// `head` is read by the caller before it takes the journal lock.
    public Prepared Pruned(byte[] old, IReadOnlyList<byte[]> unread, IReadOnlyList<(JsonObject Row, int Line)> kept,
                           int dropped, HeadMark? head, string path, double now)
    {
        var key = Key;
        var prior = LedgerVerify.Verify(old, key, head);
        var oldLines = Lines(old);
        var p = new Prepared();
        foreach (var u in unread)
        {
            p.Data.AddRange(u);
            p.Data.Add(0x0A);
            p.Last = u;
            p.Lines++;
        }
        var priorState = prior.Status switch
        {
            LedgerVerify.Status.Broken => "broken",
            LedgerVerify.Status.Partial => key is null ? "unchecked" : "partial",
            _ => key is null ? "unchecked" : "intact",
        };
        var extra = new JsonObject
        {
            ["dropped"] = dropped, ["prior"] = priorState,
            ["replaced"] = oldLines.Count > 0 ? Hash(oldLines[^1].Bytes) : "",
        };
        if (prior.Status is LedgerVerify.Status.Broken or LedgerVerify.Status.Partial) extra["priorNote"] = prior.Summary;
        p.Emit(Checkpoint("prune", now, Hash(p.Data.ToArray()), extra), true, key);
        foreach (var k in kept)
        {
            var vouched = prior.CheckedLines.Contains(k.Line)
                || (prior.Status != LedgerVerify.Status.Broken && k.Line < prior.LastCheckedLine);
            p.Emit(k.Row, vouched, key);
        }
        lock (_lock) _rekeyPending = false;
        return p;
    }

    // MARK: - Checking

    /// The whole file checked, with the key and the head when they can be had.
    public LedgerVerify.Report Verify(string path)
    {
        byte[]? data;
        try { data = File.ReadAllBytes(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { data = null; }
        return LedgerVerify.Verify(data, KeyForVerifying(), Head(path));
    }

    /// Verifies and leaves the verdict next to the ledger (`decisions.verified.json`) for
    /// `agentbar ledger verify`, which cannot read the key: the CLI checks the links
    /// itself and takes the seals' verdict from here, saying that it did. The app's own
    /// launch and six-hourly pass call this; nothing on screen does.
    public LedgerVerify.Report VerifyAndRecord(string path, string appVersion = "dev", double? now = null)
    {
        var r = Verify(path);
        var o = new JsonObject
        {
            ["v"] = 1, ["ts"] = (long)(now ?? Session.UnixNow()), ["status"] = r.Status.Raw(),
            ["line"] = r.HeadLine, ["hash"] = r.Head, ["summary"] = r.Summary,
            ["sealsChecked"] = r.SealsChecked, ["by"] = $"AgentBar {appVersion}",
        };
        if (r.FirstBreak is { } b)
        {
            o["brokenAt"] = b.Line;
            o["why"] = b.Why;
        }
        var output = VerifiedPath(path);
        try
        {
            var tmp = output + $".{Environment.ProcessId}.tmp";
            File.WriteAllText(tmp, RulesStore.Sorted(o)!.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, output, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return r;
    }

    public static string VerifiedPath(string ledger) =>
        System.IO.Path.Combine(System.IO.Path.GetDirectoryName(ledger) ?? ".", "decisions.verified.json");

    internal static string Day(double ts) =>
        ts <= 0
            ? "an unknown day"
            : TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds((long)(ts * 1000)), TimeZoneInfo.Local)
                .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
