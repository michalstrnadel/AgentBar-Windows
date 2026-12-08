using AgentBar.Core.Agents;
using AgentBar.Core.Text;

namespace AgentBar.Core.Sessions;

/// Crossed paths: two sessions editing the same file within minutes of each other.
///
/// Two agents in one repository rarely collide on purpose. They collide because nobody
/// saw that Codex rewrote `auth.swift` four minutes after Claude did — and the second
/// change was made against a file the first one had already moved. This says so, and
/// only says so: in Your Day as a moment on the card, and live through `Collisions`
/// (Collision Radar), which marks the rows. Nothing opens and nothing is stopped; the
/// person decides whether it matters.
///
/// Pure: every function here takes the edits it is given — from transcripts, from
/// rollouts, from the `edits` ring a row carries (`docs/protocol.md`).
public static class Flyby
{
    /// One file edit, and whose it was.
    public sealed record EditEvent(double Ts, string Path, string Session, string Agent);

    /// Two sessions that edited one file, `Gap` seconds apart.
    public sealed record Crossing(string Path, EditEvent First, EditEvent Second)
    {
        public double Gap => Second.Ts - First.Ts;
        /// The file's name, or "the same file" for a crossing whose path was taken out
        /// for sharing (`DayWrap.shareSafe`).
        public string File => Path.Length == 0 ? "the same file" : PathText.LastComponent(Path);

        /// "Codex and Claude both edited auth.swift, 4 min apart" — the later one first,
        /// because it is the one that may have written over the other.
        public string Sentence(string? name = null) =>
            $"{Who(Second.Agent, First.Agent)} both edited {name ?? File}, {Apart(Gap)}";
    }

    /// How close two edits must be to count. Ten minutes is a turn or two: close enough
    /// that neither agent read the other's change before making its own.
    public const double Window = 10 * 60;

    /// The same file, however each writer spelled it: `.`/`..` resolved, a trailing
    /// separator dropped, and case folded — the Mac's disks are case-insensitive, and so
    /// is NTFS as Windows mounts it.
    public static string Normalised(string path) => PathText.Standardize(path).ToLowerInvariant();

    /// Every pair of edits to one file by two different sessions within `window`, one
    /// per file and pair of sessions (the closest), oldest first.
    public static List<Crossing> Pairs(IEnumerable<EditEvent> events, double window = Window)
    {
        var byPath = new Dictionary<string, List<EditEvent>>(StringComparer.Ordinal);
        foreach (var e in events)
        {
            if (e.Path.Length == 0 || e.Session.Length == 0) continue;
            var key = Normalised(e.Path);
            if (!byPath.TryGetValue(key, out var list)) byPath[key] = list = new();
            list.Add(e);
        }
        var best = new Dictionary<string, Crossing>(StringComparer.Ordinal);
        foreach (var (path, list) in byPath)
        {
            var sorted = list.OrderBy(e => e.Ts).ThenBy(e => e.Session, StringComparer.Ordinal).ToList();
            for (var i = 0; i < sorted.Count; i++)
            {
                var a = sorted[i];
                // Sorted by time: the first edit past the window ends the search.
                for (var j = i + 1; j < sorted.Count; j++)
                {
                    var b = sorted[j];
                    if (b.Ts - a.Ts > window) break;
                    if (b.Session == a.Session) continue;
                    var ids = new[] { a.Session, b.Session }.OrderBy(x => x, StringComparer.Ordinal);
                    var key = path + "\0" + string.Join("\0", ids);
                    var c = new Crossing(a.Path, a, b);
                    if (best.TryGetValue(key, out var old) && old.Gap <= c.Gap) continue;
                    best[key] = c;
                }
            }
        }
        return best.Values.OrderBy(c => c.Second.Ts).ThenBy(c => c.Path, StringComparer.Ordinal).ToList();
    }

    /// How long a crossing stays on a live row: the later edit is this recent. The live
    /// half — the rows, the note, the click — is `Collisions`.
    public const double Fresh = 15 * 60;

    // MARK: - Words

    /// "Codex and Claude", or "Two Claude sessions" when both are the same agent.
    public static string Who(string a, string b)
    {
        string na = Agent.ById(a).Name, nb = Agent.ById(b).Name;
        return a == b ? $"Two {na} sessions" : $"{na} and {nb}";
    }

    /// "4 min apart", "under a minute apart".
    public static string Apart(double gap) => gap < 60 ? "under a minute apart" : $"{(int)(gap / 60)} min apart";

    /// "3m", "<1m".
    public static string Ago(double seconds) => seconds < 60 ? "<1m" : $"{(int)(seconds / 60)}m";
}
