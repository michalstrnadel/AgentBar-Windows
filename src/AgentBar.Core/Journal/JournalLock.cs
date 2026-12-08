namespace AgentBar.Core.Journal;

/// The lock around every append to and every prune of the two journals,
/// `history.jsonl` and `decisions.jsonl`, shared with the CLI.
///
/// A prune reads the file and renames a shorter copy over it. An append that lands
/// between the read and the rename goes into the file being replaced and is gone — a
/// rule's ledger row included, which is the row rule 3 promises always exists. An
/// in-process lock closes that inside the app; the CLI on a shared home writes the same
/// files, so the lock has to be one both halves can see.
///
/// It is held on a sidecar, `<journal>.lock` (docs/protocol.md, "Locking the
/// journals"). A sidecar because the journal itself is replaced by every prune: a lock
/// on the old file would not exclude a writer that opened the new one.
///
/// **How it is held differs by platform**, and both are released by the kernel when the
/// holder dies, so there is no stale lock to detect and no pid to trust:
/// - Windows: the sidecar is opened with `FileShare.None` — a share-mode lock. Any other
///   open of the sidecar fails while it is held, whoever asks. Nothing reads the
///   sidecar, so the only difference from `flock` is that it is mandatory rather than
///   advisory. A Windows writer that wants the same lock must open the sidecar without
///   sharing too (Node: `fs.openSync(p, "r+")` does share; it would have to use a
///   helper — the CLI has no Windows half today).
/// - macOS and Linux: .NET implements `FileShare.None` as `flock(LOCK_EX | LOCK_NB)` on
///   the descriptor, which is exactly the lock the macOS app and the CLI take — so the
///   same code interoperates with both.
///
/// The wait is bounded. Nothing in the app may hang on a CLI that was stopped while
/// holding it: past `Wait`, an append goes ahead the way it always did, and a prune
/// steps aside until next time — the other writer is the one pruning.
public static class JournalLock
{
    public enum Outcome
    {
        /// Held across processes for the whole body.
        Held,
        /// Somebody else held it for the whole wait.
        Busy,
        /// The sidecar could not be opened, so there is nothing to coordinate on.
        Unavailable,
    }

    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(2);

    public static string Sidecar(string journal) => journal + ".lock";

    /// Runs `body` holding `inProcess` and, if it can be had within `wait`, the
    /// cross-process lock on `journal`'s sidecar. `body` learns which.
    public static T Around<T>(string journal, object inProcess, Func<Outcome, T> body, TimeSpan? wait = null)
    {
        lock (inProcess)
        {
            try
            {
                if (Path.GetDirectoryName(journal) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            var deadline = DateTime.UtcNow + (wait ?? Wait);
            while (true)
            {
                FileStream? fs;
                try
                {
                    fs = new FileStream(Sidecar(journal), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch (Exception e) when (e is UnauthorizedAccessException or DirectoryNotFoundException
                                              or PathTooLongException or NotSupportedException or ArgumentException)
                {
                    return body(Outcome.Unavailable);
                }
                catch (IOException)
                {
                    // Held by somebody else (a sharing violation on Windows, EWOULDBLOCK
                    // from flock elsewhere): wait a little and ask again.
                    if (DateTime.UtcNow >= deadline) return body(Outcome.Busy);
                    Thread.Sleep(10);
                    continue;
                }
                // Closing the handle is what releases the lock, so there is no unlock path
                // to forget.
                using (fs) return body(Outcome.Held);
            }
        }
    }

    public static void Around(string journal, object inProcess, Action<Outcome> body, TimeSpan? wait = null) =>
        Around<int>(journal, inProcess, o => { body(o); return 0; }, wait);
}
