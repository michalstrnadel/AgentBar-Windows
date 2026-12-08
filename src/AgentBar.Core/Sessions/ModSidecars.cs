using AgentBar.Core.Json;
using System.Diagnostics;
using AgentBar.Core.Home;

namespace AgentBar.Core.Sessions;

/// The `mods.d/` folder: one sidecar per Claude Code session the AgentBar mod sees, read
/// for `SessionStore` and tidied up after (`docs/protocol.md`, "mods.d").
///
/// Two things make it different from `state.d`. The mod rewrites its file **in place** —
/// Claude Code gives a mod no rename — so a read can land on half a file; the answer is
/// to keep the last report that parsed and wait for the next write, which is never more
/// than a few seconds off. And the mod **cannot delete** its file, so this is where a
/// sidecar is removed: once its session's `state.d` row is gone and either the session
/// ended or the file is a day old.
///
/// Polled, not watched. `SessionStore` already refreshes on every `state.d` event — and
/// Claude Code's hooks write `state.d` on every turn — plus a 2 s timer, and that is the
/// cadence this needs: a context percentage and a quota window move over minutes. A
/// directory watch would not reliably see the writes (an in-place rewrite touches the
/// file, not the folder), and one watch per file would fire mid-write, which is exactly
/// when the file is least worth reading. A pass costs one `stat` per sidecar; a file is
/// read again only when its size or mtime moved.
public sealed class ModSidecars
{
    public static string DefaultDirectory => AgentBarHome.ModsDir();

    /// What a pass found. `Reports` holds the last good report of every sidecar on disk;
    /// `Changed` only those whose content differs from the previous pass, so the ledger
    /// ingest and the quota look at what moved; `Pruned` the sessions whose files this
    /// pass removed.
    public sealed class Pass
    {
        public Dictionary<string, ModReport> Reports { get; init; } = new(StringComparer.Ordinal);
        public List<ModReport> Changed { get; } = new();
        public List<string> Pruned { get; } = new();
    }

    /// The mod cannot remove its own file, so a frontend does once the session row is
    /// gone and the file has been quiet this long (or says the session ended).
    public const double OrphanAge = 86_400;
    /// A file that will not parse is read again on every pass for this long — long
    /// enough for the writer to finish — and then left alone until it changes.
    public const double TornGrace = 10;

    public const string PromptedPrefix = ".prompted-";

    public string Directory { get; }
    private readonly Dictionary<string, (double Mtime, long Size)> _stamps = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ModReport> _reports = new(StringComparer.Ordinal);
    private readonly HashSet<string> _loggedUnreadable = new(StringComparer.Ordinal);

    public ModSidecars(string? directory = null) => Directory = directory ?? DefaultDirectory;

    /// One pass. `sessionIds` are the `state.d` rows still on disk — whatever their
    /// state, started or not — because a sidecar is an orphan only once its row is gone.
    public Pass Refresh(IReadOnlySet<string> sessionIds, double? now = null)
    {
        var t = now ?? Session.UnixNow();
        string[] files;
        try { files = System.IO.Directory.GetFiles(Directory); }
        catch (IOException) { files = Array.Empty<string>(); }
        catch (UnauthorizedAccessException) { files = Array.Empty<string>(); }
        var pass = new Pass();
        var present = new HashSet<string>(StringComparer.Ordinal);
        // `.prompted-<id>`, the permission hook's note to the mod that a prompt was due
        // (docs/protocol.md, "mods.d"). Its session's row gone, it is done with.
        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            if (!name.StartsWith(PromptedPrefix, StringComparison.Ordinal)) continue;
            if (!sessionIds.Contains(name[PromptedPrefix.Length..])) TryDelete(file);
        }
        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            // Our own `.ingested.json` is not a sidecar.
            if (!name.EndsWith(".json", StringComparison.Ordinal) || name.StartsWith('.')) continue;
            var id = Path.GetFileNameWithoutExtension(name);
            present.Add(id);
            (double Mtime, long Size) stamp;
            try
            {
                var info = new FileInfo(file);
                stamp = (new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero).ToUnixTimeMilliseconds() / 1000.0, info.Length);
            }
            catch (IOException) { stamp = (0, 0); }
            if (!_stamps.TryGetValue(id, out var old) || old != stamp)
            {
                ModReport? report = null;
                if (stamp.Size <= ModReport.MaxBytes)
                {
                    try { report = ModReport.Decode(JsonRead.ReadShared(file), id); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                if (report is not null)
                {
                    if (!_reports.TryGetValue(id, out var before) || !before.Equals(report)) pass.Changed.Add(report);
                    _reports[id] = report;
                    _stamps[id] = stamp;
                    _loggedUnreadable.Remove(id);
                }
                else if (t - stamp.Mtime > TornGrace)
                {
                    // Not a write in progress: it has been like this for a while. Left
                    // alone until it changes, and said once.
                    _stamps[id] = stamp;
                    if (_loggedUnreadable.Add(id))
                        Trace.WriteLine($"AgentBar: unreadable mod sidecar, skipped: {name}");
                }
                // Otherwise a torn write: the last good report stands, and the file is
                // read again on the next pass.
            }
            if (!sessionIds.Contains(id) && IsOrphan(_reports.GetValueOrDefault(id), stamp.Mtime, t))
            {
                TryDelete(file);
                present.Remove(id);
                pass.Pruned.Add(id);
            }
        }
        // Whatever is no longer on disk — pruned here, or by another frontend — takes its
        // memory with it.
        foreach (var id in _reports.Keys.Where(k => !present.Contains(k)).ToList()) _reports.Remove(id);
        foreach (var id in _stamps.Keys.Where(k => !present.Contains(k)).ToList()) _stamps.Remove(id);
        _loggedUnreadable.IntersectWith(present);
        foreach (var (k, v) in _reports) pass.Reports[k] = v;
        return pass;
    }

    /// A sidecar with no session row is removed once the session said it ended, or once
    /// it has been quiet for a day. One that never parsed goes by the file's own age, so
    /// junk does not stay forever.
    public static bool IsOrphan(ModReport? report, double fileMtime, double now)
    {
        if (report is not null) return report.Ended || now - report.Ts > OrphanAge;
        return fileMtime > 0 && now - fileMtime > OrphanAge;
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
