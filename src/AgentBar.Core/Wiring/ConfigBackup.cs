using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using AgentBar.Core.Home;

namespace AgentBar.Core.Wiring;

/// What AgentBar keeps before it writes into an agent's settings, and what it
/// remembers having written.
///
/// The installer has always been careful about *how* it writes — it refuses a file
/// it cannot parse, it writes atomically, it skips a write that changes nothing.
/// What it never did was leave the person a way back or a way to look. It runs on
/// every launch, it edits `~/.claude/settings.json` and half a dozen files like it,
/// and the only trace was one log line nobody reads. A user who found their settings
/// reformatted had no original to compare against and no record of what moved.
///
/// So every real write goes through here, and three things happen in order:
///
/// 1. The file as it was is copied **next to itself**, named
///    `settings.json.agentbar-bak-20261001-142233` (local time). Next to it rather
///    than under `.agentbar`, because that is where somebody looks for it, and
///    because Claude's settings can carry API keys in `env` — a copy that stays in
///    the same directory, with the same permissions, is not a new place for a
///    secret to live. The suffix also matters for the directories an agent *scans*:
///    Copilot loads every `*.json` under `hooks\`, and a name ending in a timestamp
///    is not one of them.
/// 2. Only the newest `Keep` of AgentBar's own backups of that file stay, and nothing
///    that does not carry exactly this suffix-and-stamp is ever deleted.
/// 3. The unified diff is appended to `.agentbar\config-changes.json`, which is what
///    **Settings ▸ Diagnostics ▸ What changed…** reads.
///
/// None of it happens on a write that would change nothing: no backup, no record,
/// no mtime touched.
public static class ConfigBackup
{
    public const string Marker = ".agentbar-bak-";
    /// Three: enough to step back past a launch that went wrong and the one before.
    public const int Keep = 3;
    /// The record keeps the last this-many writes.
    public const int RecordLimit = 20;
    /// A diff bigger than this is stored cut, with a line saying so. The backup is
    /// the archive; the record is a list for reading.
    public const int DiffLimit = 64 * 1024;

    public static string DefaultLog => AgentBarHome.PathOf("config-changes.json");

    /// One write AgentBar made (or, from a preview pass, would make).
    public sealed record Record
    {
        /// The file written.
        [JsonPropertyName("path"), JsonRequired] public string Path { get; init; } = "";
        /// The copy of what was there before. Null when there was nothing: a file
        /// AgentBar created has no original to keep.
        [JsonPropertyName("backup")] public string? Backup { get; init; }
        /// Seconds since 1970.
        [JsonPropertyName("ts"), JsonRequired] public double Ts { get; init; }
        /// `diff -u` of before → after.
        [JsonPropertyName("diff"), JsonRequired] public string Diff { get; init; } = "";
        /// The agent whose settings these are. Absent in records written before the
        /// macOS app's 1.32, and left out again when null, so old and new
        /// `config-changes.json` read each other.
        [JsonPropertyName("agent")] public string? Agent { get; init; }

        /// A deletion: what `Remove` records.
        [JsonIgnore]
        public bool IsRemoval => Diff.Contains("\n+++ /dev/null", StringComparison.Ordinal)
                                 || Diff.StartsWith("+++ /dev/null", StringComparison.Ordinal);
    }

    private static readonly JsonSerializerOptions RecordJson = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // MARK: - Names

    /// `yyyyMMdd-HHmmss`, local time, fixed width — which is what makes the names
    /// sort by age as plain strings.
    public static string Stamp(DateTimeOffset date) =>
        date.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);

    /// The backup's file name. Two writes in the same second get `-1`, `-2` rather
    /// than one overwriting the other — the earlier copy is the person's original.
    public static string BackupName(string file, DateTimeOffset date, IReadOnlySet<string>? taken = null)
    {
        var b = file + Marker + Stamp(date);
        if (taken is null || !taken.Contains(b)) return b;
        var n = 1;
        while (taken.Contains($"{b}-{n}")) n++;
        return $"{b}-{n}";
    }

    private static readonly Regex StampShape = new(@"\A[0-9]{8}-[0-9]{6}(-[0-9]+)?\z", RegexOptions.CultureInvariant);

    /// AgentBar's own backups of `file` among `names`, oldest first. Only names that
    /// are exactly `file` + marker + a stamp (+ an optional `-n`) count — a file the
    /// person called `settings.json.agentbar-bak-mine` is theirs and stays.
    public static List<string> Backups(string file, IEnumerable<string> names)
    {
        var prefix = file + Marker;
        return names.Where(n => n.StartsWith(prefix, StringComparison.Ordinal) && StampShape.IsMatch(n[prefix.Length..]))
            .OrderBy(n => n, Comparer<string>.Create(OlderFirst)).ToList();
    }

    /// The backups past the newest `keep`, which is what rotation deletes.
    public static List<string> Expired(string file, IEnumerable<string> names, int keep = Keep)
    {
        var ours = Backups(file, names);
        return ours.Take(Math.Max(0, ours.Count - keep)).ToList();
    }

    /// By stamp, then by the same-second counter as a number — `-10` is newer than
    /// `-9`, which a plain string compare gets backwards.
    private static int OlderFirst(string a, string b)
    {
        static (string Stamp, int N) Key(string s)
        {
            var tail = s[(s.LastIndexOf(Marker, StringComparison.Ordinal) + Marker.Length)..];
            var stamp = tail.Length >= 15 ? tail[..15] : tail;
            var n = tail.Length > 16 && int.TryParse(tail[16..], out var k) ? k : 0;
            return (stamp, n);
        }
        var (ka, kb) = (Key(a), Key(b));
        var c = string.CompareOrdinal(ka.Stamp, kb.Stamp);
        return c != 0 ? c : ka.N.CompareTo(kb.N);
    }

    // MARK: - Writing

    /// One lock for every pass: a launch and a **Re-install** click can run at the
    /// same moment, and both append to the same record.
    private static readonly object Gate = new();

    private static byte[]? ReadOrNull(string path)
    {
        try { return File.Exists(path) ? File.ReadAllBytes(path) : null; }
        catch { return null; }
    }

    private static string Names(string dir, out HashSet<string> names)
    {
        try { names = Directory.EnumerateFileSystemEntries(dir).Select(System.IO.Path.GetFileName).OfType<string>().ToHashSet(); }
        catch { names = new HashSet<string>(); }
        return dir;
    }

    private static double Seconds(DateTimeOffset d) => d.ToUnixTimeMilliseconds() / 1000.0;

    /// What writing `data` to `path` would change, without writing it. Null when it
    /// would change nothing.
    public static Record? Preview(byte[] data, string path, DateTimeOffset? now = null, string? agent = null)
    {
        var before = ReadOrNull(path);
        if (before is not null && before.AsSpan().SequenceEqual(data)) return null;
        return new Record
        {
            Path = path, Backup = null, Ts = Seconds(now ?? DateTimeOffset.Now),
            Diff = Diff(before, data, path), Agent = agent,
        };
    }

    /// What deleting `path` would change. Null when there is no file to delete.
    public static Record? PreviewRemoval(string path, DateTimeOffset? now = null, string? agent = null)
    {
        var before = ReadOrNull(path);
        if (before is null) return null;
        return new Record
        {
            Path = path, Backup = null, Ts = Seconds(now ?? DateTimeOffset.Now),
            Diff = Diff(before, null, path), Agent = agent,
        };
    }

    /// Back up, write atomically, record. Returns null — and has done nothing at all —
    /// when the file already holds exactly `data`. `log` null keeps no record.
    public static Record? Write(byte[] data, string path, DateTimeOffset? now = null,
                                string? log = "", int keep = Keep, string? agent = null)
    {
        if (log == "") log = DefaultLog;
        var when = now ?? DateTimeOffset.Now;
        lock (Gate)
        {
            // A dotfiles setup makes `settings.json` a link into a repo, and an atomic
            // write *replaces* the path it is given — the link would become a plain
            // file and the repo would stop being the settings. So the write goes to
            // what the link points at. The backup still goes next to the link: that
            // is where somebody looks for it, and a copy of settings that can hold API
            // keys has no business appearing as a new untracked file in a git repo.
            var destination = LinkTarget(path);
            var before = ReadOrNull(destination);
            if (before is not null && before.AsSpan().SequenceEqual(data)) return null;

            string? backup = null;
            if (before is not null)
            {
                var dir = Names(System.IO.Path.GetDirectoryName(path)!, out var names);
                var target = System.IO.Path.Combine(dir, BackupName(System.IO.Path.GetFileName(path), when, names));
                // A copy, not a move: the original stays in place until the atomic
                // write replaces it, so an agent reading its settings mid-pass never
                // finds none. `File.Copy` keeps the original's permissions.
                File.Copy(destination, target);
                backup = target;
            }
            AtomicFile.Write(destination, data);
            if (backup is not null) Rotate(path, keep);

            var record = new Record
            {
                Path = path, Backup = backup, Ts = Seconds(when),
                Diff = Diff(before, data, path), Agent = agent,
            };
            if (log is not null) Append(record, log);
            return record;
        }
    }

    /// A file AgentBar owns outright (Copilot's `hooks\agentbar.json`, OpenCode's
    /// plugin) taken away when its agent is switched off: kept beside itself first,
    /// exactly as a rewrite would be, then deleted, then recorded. Null — and nothing
    /// done — when there is no file.
    public static Record? Remove(string path, DateTimeOffset? now = null, string? log = "",
                                 int keep = Keep, string? agent = null)
    {
        if (log == "") log = DefaultLog;
        var when = now ?? DateTimeOffset.Now;
        lock (Gate)
        {
            var destination = LinkTarget(path);
            var before = ReadOrNull(destination);
            if (before is null) return null;
            var dir = Names(System.IO.Path.GetDirectoryName(path)!, out var names);
            var target = System.IO.Path.Combine(dir, BackupName(System.IO.Path.GetFileName(path), when, names));
            File.Copy(destination, target);
            // The path itself, not what a link points at: removing the link is what
            // takes the file out of the directory the agent scans.
            File.Delete(path);
            Rotate(path, keep);
            var record = new Record
            {
                Path = path, Backup = target, Ts = Seconds(when),
                Diff = Diff(before, null, path), Agent = agent,
            };
            if (log is not null) Append(record, log);
            return record;
        }
    }

    private static void Rotate(string path, int keep)
    {
        var dir = Names(System.IO.Path.GetDirectoryName(path)!, out var names);
        foreach (var old in Expired(System.IO.Path.GetFileName(path), names, keep))
        {
            try { File.Delete(System.IO.Path.Combine(dir, old)); } catch { /* next time */ }
        }
    }

    /// The file a path finally names, following links on its last component — the
    /// one an atomic write would replace. A relative link is relative to the
    /// directory holding it. A link whose target does not exist yet still names that
    /// target, so the write creates it there (or fails loudly) instead of replacing
    /// the link. Directory links need nothing: a write through them lands where they
    /// point already.
    public static string LinkTarget(string path)
    {
        var current = path;
        // A loop of links is not a file; forty hops is the kernel's own patience.
        for (var i = 0; i < 40; i++)
        {
            string? dest;
            try { dest = new FileInfo(current).LinkTarget; } catch { dest = null; }
            if (dest is null) break;
            current = System.IO.Path.IsPathRooted(dest)
                ? dest
                : System.IO.Path.Combine(System.IO.Path.GetDirectoryName(current)!, dest);
        }
        return System.IO.Path.GetFullPath(current);
    }

    /// `after` null is a deletion, labelled the way `diff -u` labels one.
    public static string Diff(byte[]? before, byte[]? after, string path)
    {
        var old = before is null ? "" : JsonText.Utf8(before) ?? "";
        var @new = after is null ? "" : JsonText.Utf8(after) ?? "";
        var text = UnifiedDiff.Unified(old, @new,
                                       before is null ? "/dev/null" : path,
                                       after is null ? "/dev/null" : path);
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length <= DiffLimit) return text;
        var cut = Encoding.UTF8.GetString(bytes, 0, DiffLimit);
        return cut + "\n⋯ cut here; the backup beside the file has all of it\n";
    }

    // MARK: - The record

    /// Newest first. An unreadable or missing record is an empty one — it is a
    /// convenience for reading, and the backups beside the files do not depend on it.
    public static List<Record> Recent(string? log = null)
    {
        log ??= DefaultLog;
        var rows = Decode(ReadOrNull(log));
        if (rows is null) return new List<Record>();
        rows.Reverse();
        return rows;
    }

    private static List<Record>? Decode(byte[]? data)
    {
        if (data is null) return null;
        try
        {
            var rows = JsonSerializer.Deserialize<List<Record?>>(data, RecordJson);
            if (rows is null || rows.Any(r => r is null)) return null;
            return rows.Select(r => r!).ToList();
        }
        catch { return null; }
    }

    private static void Append(Record record, string log)
    {
        // A record that is there and does not decode is set aside before it is
        // written over: otherwise one bad byte turns a hundred diffs into one.
        var existing = ReadOrNull(log);
        if (existing is not null && Decode(existing) is null)
        {
            var aside = System.IO.Path.ChangeExtension(log, null)
                        + $".corrupt-{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}.json";
            try
            {
                File.Move(log, aside);
                WiringLog.Write($"{System.IO.Path.GetFileName(log)} did not decode; kept as {System.IO.Path.GetFileName(aside)}");
            }
            catch (Exception e)
            {
                WiringLog.Write($"{log} did not decode and could not be set aside ({e.Message}); not recording");
                return;
            }
        }
        var rows = Recent(log);
        rows.Reverse();
        rows.Add(record);
        if (rows.Count > RecordLimit) rows.RemoveRange(0, rows.Count - RecordLimit);
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(log)!);
            // The diffs quote the settings they came from, and those can hold a
            // token. On Windows the profile's ACL already keeps `.agentbar` to its
            // owner; elsewhere the file is made the owner's alone.
            AtomicFile.Write(log, JsonSerializer.SerializeToUtf8Bytes(rows, RecordJson),
                             UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception e)
        {
            WiringLog.Write($"could not record a settings change in {log}: {e.Message}");
        }
    }
}
