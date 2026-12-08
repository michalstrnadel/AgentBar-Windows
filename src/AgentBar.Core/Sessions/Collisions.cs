using AgentBar.Core.Text;

namespace AgentBar.Core.Sessions;

/// Collision Radar: two live sessions working on top of each other.
///
/// Parallel agents are how people work now — Claude Code in one terminal, Codex in the
/// next — and the way it goes wrong is quiet: both edit `auth.ts`, or both pile
/// uncommitted changes into one checkout, and whichever writes last wins. Neither agent
/// can see the other. AgentBar is the one thing that sees every vendor's sessions at
/// once, so it says so — and only says so. A row gets a marker and a line; a click on
/// the line brings the *other* session's terminal forward. Nothing is paused, nothing is
/// answered (CLAUDE.md rule 3).
///
/// Two strengths, and the difference matters:
///
/// - **File collision.** Two sessions edited the same file within `Window` of each
///   other, and the later edit is fresh. The edits come from the `edits` ring the Claude
///   Code hook writes (`docs/protocol.md`) and, for Codex, from its rollout's
///   `apply_patch` calls (`CodexRollout`) — no hook of its own.
/// - **Tree overlap.** Two sessions are both at work in one git working tree. A linked
///   worktree has its own toplevel, so agents run in separate worktrees — the right way
///   to run them side by side — never overlap. Weaker, and drawn quieter: same tree is
///   not yet same file.
///
/// What "at work in a tree" means depends on what the agent tells us: a session whose
/// writer reports edits counts in the trees its recent edits landed in; one whose writer
/// cannot (Gemini, Cursor, OpenCode, …) counts in its `cwd`'s tree while it is working.
/// The detection is pure over the sessions it is given and a `PathQuestions` that
/// answers the two file-system questions, so a test can hand it real temp directories
/// and a demo can hand it none.
public static class Collisions
{
    public enum Kind { File, Tree }

    /// The other side of a collision, as a row names it.
    public sealed record Other(string Id, string Who, string Project, double At)
    {
        /// "Codex · AgentBar".
        public string Label => Project.Length == 0 ? Who : $"{Who} · {Project}";
    }

    /// What a row carries: the strongest collision it is in.
    public sealed record Mark(Kind Kind, string Path, IReadOnlyList<Other> Others)
    {
        public string Name => PathText.LastComponent(Path);
        /// The session a click brings forward: the newest of the others.
        public string Target => Others[0].Id;
        public string More => Others.Count > 1 ? $" +{Others.Count - 1}" : "";

        /// "also editing auth.ts: Codex · AgentBar" / "same working tree: Codex · AgentBar".
        public string Note => Kind == Kind.File
            ? $"also editing {Name}: {Others[0].Label}{More}"
            : $"same working tree: {Others[0].Label}{More}";

        public string Tooltip(double now)
        {
            var first = Others[0];
            var who = Chars.Prefix(first.Who, 1).ToUpperInvariant() + first.Who[Chars.Prefix(first.Who, 1).Length..];
            var tail = $"\n\nClick to bring {first.Who}'s terminal forward. Nothing is paused or answered.";
            return Kind == Kind.File
                ? $"{who}{(first.Project.Length == 0 ? "" : $" in {first.Project}")} edited {Path} "
                  + $"{Flyby.Ago(now - first.At)} ago, within {(int)(Window / 60)} minutes of this "
                  + "session — whichever writes last wins." + tail
                : $"{who} is working in the same checkout ({Path}), not a worktree of its own — "
                  + "uncommitted changes from both land in one tree." + tail;
        }

        /// What a screen reader says for the line.
        public string Spoken => Kind == Kind.File
            ? $"Also editing {Name}: {string.Join(", ", Others.Select(o => o.Label))}"
            : $"Same working tree as {string.Join(", ", Others.Select(o => o.Label))}";

        public bool Equals(Mark? other) =>
            other is not null && Kind == other.Kind && Path == other.Path && Others.SequenceEqual(other.Others);

        public override int GetHashCode() => HashCode.Combine(Kind, Path, Others.Count);
    }

    /// Two edits this close count as one collision: a turn or two, close enough that
    /// neither agent read the other's change before making its own.
    public const double Window = Flyby.Window;
    /// How long a collision stays on the rows: the later edit is this recent.
    public const double Fresh = Flyby.Fresh;

    /// The setting's key (Settings ▸ General). On by default: it only marks rows.
    public const string PrefKey = "collisionRadar";

    /// The demo request's session (`DemoApproval.sessionID` on macOS): never a
    /// collision, whatever it carries.
    public const string DemoSessionId = "agentbar-demo";

    /// Agents whose rows tell us what they edit even before they have edited anything:
    /// Claude Code (and what shares its hook scripts) through `edits`, Codex through its
    /// rollout. Any row that carries an edit counts too.
    public static readonly IReadOnlySet<string> EditReporters = new HashSet<string> { "claude", "codex" };

    public static bool ReportsEdits(Session s) => s.Edits.Count > 0 || EditReporters.Contains(s.AgentId);

    // MARK: - Paths

    /// The two questions detection asks the file system, behind one seam (`Paths` on
    /// macOS).
    public sealed record PathQuestions(Func<string, string> Canonical, Func<string, string?> Toplevel)
    {
        /// Spelling only, no disk: for fixtures whose paths do not exist.
        public static readonly PathQuestions Literal = new(PathText.Standardize, _ => null);

        /// The disk, uncached.
        public static readonly PathQuestions Disk = new(Collisions.Canonical, Collisions.Toplevel);
    }

    /// The live answers, cached: a pass runs every two seconds over every row's twenty
    /// edits. Forgotten each minute, so a `git init` or a new worktree is seen without a
    /// relaunch. Locked: the store may refresh from a timer thread.
    public sealed class Resolver
    {
        public static readonly Resolver Shared = new();
        private readonly Dictionary<string, string> _canon = new();
        private readonly Dictionary<string, string> _tops = new();   // "" = none
        private DateTime _since = DateTime.UtcNow;
        private readonly object _lock = new();

        public PathQuestions Paths => new(CanonicalOf, ToplevelOf);

        private void Expire()
        {
            var now = DateTime.UtcNow;
            if ((now - _since).TotalSeconds <= 60 && _canon.Count + _tops.Count <= 4_000) return;
            _canon.Clear(); _tops.Clear(); _since = now;
        }

        public string CanonicalOf(string path)
        {
            lock (_lock)
            {
                Expire();
                if (_canon.TryGetValue(path, out var hit)) return hit;
                return _canon[path] = Canonical(path);
            }
        }

        public string? ToplevelOf(string dir)
        {
            lock (_lock)
            {
                Expire();
                if (_tops.TryGetValue(dir, out var hit)) return hit.Length == 0 ? null : hit;
                var outp = Toplevel(dir);
                _tops[dir] = outp ?? "";
                return outp;
            }
        }
    }

    /// The real path of `path` (`realpath(3)` on macOS): every link along it resolved, or
    /// that of its nearest existing ancestor with the rest put back — a file an agent
    /// deleted still names the same place. On Windows a junction or symbolic link is
    /// resolved the same way; 8.3 short names are not expanded.
    public static string Canonical(string path)
    {
        var std = PathText.Standardize(path);
        if (!PathText.IsAbsolute(std)) return std;
        return Resolve(std, 0);
    }

    private static string Resolve(string std, int depth)
    {
        if (depth > 40) return std;   // a loop of links: give the spelling back
        var root = Path.GetPathRoot(std) ?? "";
        var rest = std[root.Length..].Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                                             StringSplitOptions.RemoveEmptyEntries);
        var current = root;
        for (var i = 0; i < rest.Length; i++)
        {
            var next = Path.Combine(current, rest[i]);
            FileSystemInfo info = Directory.Exists(next) ? new DirectoryInfo(next) : new FileInfo(next);
            bool exists;
            string? target;
            try
            {
                exists = info.Exists || info.LinkTarget is not null;
                target = info.LinkTarget;
            }
            catch (IOException) { exists = false; target = null; }
            catch (UnauthorizedAccessException) { exists = false; target = null; }
            if (!exists)
            {
                // Nothing here: the rest is put back as spelled.
                return PathText.Standardize(Path.Combine(new[] { current }.Concat(rest.Skip(i)).ToArray()));
            }
            if (target is not null)
            {
                var resolved = Path.IsPathFullyQualified(target)
                    ? target : Path.Combine(PathText.Parent(next), target);
                resolved = PathText.Standardize(resolved);
                var remaining = rest.Skip(i + 1).ToArray();
                var joined = remaining.Length == 0 ? resolved : Path.Combine(new[] { resolved }.Concat(remaining).ToArray());
                return Resolve(PathText.Standardize(joined), depth + 1);
            }
            current = ActualCase(next);
        }
        return PathText.TrimTrailingSeparators(current);
    }

    /// On Windows, the component as the disk spells it, so `C:\Repo` and `c:\repo` come
    /// out the same; elsewhere the spelling given.
    private static string ActualCase(string path)
    {
        if (!OperatingSystem.IsWindows()) return path;
        try
        {
            var parent = Path.GetDirectoryName(path);
            if (parent is null) return path;
            var name = Path.GetFileName(path);
            foreach (var e in Directory.EnumerateFileSystemEntries(parent, name))
                return Path.Combine(parent, Path.GetFileName(e));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return path;
    }

    /// The nearest ancestor of `dir` (itself included) holding a `.git` entry, file or
    /// directory.
    public static string? Toplevel(string dir)
    {
        var d = dir;
        while (PathText.IsAbsolute(d))
        {
            var git = Path.Combine(d, ".git");
            if (File.Exists(git) || Directory.Exists(git) || IsLink(git)) return d;
            var up = Path.GetDirectoryName(PathText.TrimTrailingSeparators(d));
            if (string.IsNullOrEmpty(up) || up == d) return null;
            d = up;
        }
        return null;
    }

    private static bool IsLink(string path)
    {
        try { return new FileInfo(path).LinkTarget is not null; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    // MARK: - Detection

    /// Every live session's strongest collision, by session id. Sessions in none are
    /// absent. `isLive` is the store's own test; a row it drops is ignored even if it is
    /// still on the list, and so are cloud rows (no checkout here) and the demo
    /// request's row.
    public static Dictionary<string, Mark> Detect(IReadOnlyList<Session> sessions, double now, PathQuestions paths,
                                                  Func<Session, bool>? isLive = null)
    {
        isLive ??= s => SessionStore.IsLive(s);
        var live = sessions.Where(s => s.Started && s.Entrypoint != "cloud" && s.Id != DemoSessionId && isLive(s)).ToList();
        var outp = new Dictionary<string, Mark>(StringComparer.Ordinal);
        if (live.Count <= 1) return outp;
        var byId = new Dictionary<string, Session>(StringComparer.Ordinal);
        foreach (var s in live) byId.TryAdd(s.Id, s);

        // Canonical paths once per edit; both halves below read them.
        var edits = new Dictionary<string, List<WorkSpans.Edit>>(StringComparer.Ordinal);
        foreach (var s in live)
            edits[s.Id] = s.Edits.Where(e => now - e.Ts <= Fresh + Window && e.Ts <= now + 60)
                .Select(e => new WorkSpans.Edit(e.Ts, paths.Canonical(e.Path))).ToList();

        Other? OtherOf(string id, Session me, double at)
        {
            if (!byId.TryGetValue(id, out var them)) return null;
            var same = them.AgentId == me.AgentId && them.AgentName == me.AgentName;
            return new Other(id, same ? $"another {them.Agent.Name}" : them.Agent.Name, them.Project, at);
        }

        static List<Other> Newest(IEnumerable<Other> list) =>
            list.OrderByDescending(o => o.At).ThenByDescending(o => o.Id, StringComparer.Ordinal).ToList();

        // Files: the crossings `Flyby` finds, the later edit still fresh.
        var files = new Dictionary<string, Dictionary<string, Dictionary<string, double>>>(StringComparer.Ordinal);
        var events = live.SelectMany(s => edits[s.Id].Select(e => new Flyby.EditEvent(e.Ts, e.Path, s.Id, s.AgentId))).ToList();
        foreach (var c in Flyby.Pairs(events, Window))
        {
            if (now - c.Second.Ts > Fresh) continue;
            var key = Flyby.Normalised(c.Path);
            foreach (var (mine, theirs) in new[] { (c.First, c.Second), (c.Second, c.First) })
            {
                if (!files.TryGetValue(mine.Session, out var byPath)) files[mine.Session] = byPath = new(StringComparer.Ordinal);
                if (!byPath.TryGetValue(key, out var others)) byPath[key] = others = new(StringComparer.Ordinal);
                others[theirs.Session] = Math.Max(others.GetValueOrDefault(theirs.Session), theirs.Ts);
            }
        }
        var asSpelled = new Dictionary<string, string>(StringComparer.Ordinal);   // normalised → as the newest edit spelled it
        foreach (var e in events.OrderBy(e => e.Ts)) asSpelled[Flyby.Normalised(e.Path)] = e.Path;

        foreach (var (id, byPath) in files)
        {
            if (!byId.TryGetValue(id, out var me)) continue;
            var marks = byPath.Select(kv =>
            {
                var list = Newest(kv.Value.Select(o => OtherOf(o.Key, me, o.Value)).OfType<Other>());
                return list.Count == 0 ? null : new Mark(Kind.File, asSpelled.GetValueOrDefault(kv.Key) ?? kv.Key, list);
            }).OfType<Mark>().ToList();
            // The freshest file wins the row; the tooltip of a busy pair names one.
            if (marks.Count > 0)
                outp[id] = marks.OrderByDescending(m => m.Others[0].At)
                    .ThenBy(m => m.Path, StringComparer.Ordinal).First();
        }

        // Trees: who is at work in which checkout, and since when.
        var trees = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);   // toplevel → session → latest activity
        var spelled = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var s in live)
        {
            var mine = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var e in edits[s.Id])
            {
                if (now - e.Ts > Window) continue;
                if (paths.Toplevel(PathText.Parent(e.Path)) is not { } top) continue;
                mine[top] = Math.Max(mine.GetValueOrDefault(top), e.Ts);
            }
            if (!ReportsEdits(s) && s.State.IsWorking() && s.Cwd.Length > 0
                && paths.Toplevel(paths.Canonical(s.Cwd)) is { } cwdTop)
                mine[cwdTop] = now;
            foreach (var (top, at) in mine)
            {
                var key = Flyby.Normalised(top);
                spelled[key] = top;
                if (!trees.TryGetValue(key, out var members)) trees[key] = members = new(StringComparer.Ordinal);
                members[s.Id] = Math.Max(members.GetValueOrDefault(s.Id), at);
            }
        }
        // Visited in a fixed order, so a session in two shared trees keeps the same one
        // from pass to pass.
        foreach (var (key, members) in trees.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (members.Count <= 1) continue;
            foreach (var id in members.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                if (outp.TryGetValue(id, out var existing) && existing.Kind == Kind.File) continue;
                if (!byId.TryGetValue(id, out var me)) continue;
                var list = Newest(members.Where(m => m.Key != id).Select(m => OtherOf(m.Key, me, m.Value)).OfType<Other>());
                if (list.Count == 0) continue;
                var mark = new Mark(Kind.Tree, spelled.GetValueOrDefault(key) ?? key, list);
                // A session in two shared trees keeps the busier, then the newer.
                if (existing is not null
                    && (existing.Others.Count > list.Count
                        || (existing.Others.Count == list.Count && existing.Others[0].At >= list[0].At))) continue;
                outp[id] = mark;
            }
        }
        return outp;
    }

    /// The rows with their collisions on them — none when the radar is off (`mark` on
    /// macOS).
    public static IReadOnlyList<Session> Apply(IReadOnlyList<Session> sessions, double now, bool enabled = true,
                                               PathQuestions? paths = null, Func<Session, bool>? isLive = null)
    {
        var found = enabled ? Detect(sessions, now, paths ?? Resolver.Shared.Paths, isLive)
                            : new Dictionary<string, Mark>();
        if (found.Count == 0 && !sessions.Any(s => s.Collision is not null)) return sessions;
        return sessions.Select(s => s with { Collision = found.GetValueOrDefault(s.Id) }).ToList();
    }

    // MARK: - Announcing (Notifier)

    /// One file collision between two sessions, the unit a banner is about.
    public sealed record Pair(string Key, string Path, Session Later, Session Earlier);

    /// The file collisions on the rows, each pair once. `Key` is
    /// `file|<path>|<id>|<id>`, ids sorted: the same pair seen from either row. `Later`
    /// is the session whose edit came second — the one that may have written over the
    /// other.
    public static List<Pair> Pairs(IReadOnlyList<Session> sessions)
    {
        var byId = new Dictionary<string, Session>(StringComparer.Ordinal);
        foreach (var s in sessions) byId.TryAdd(s.Id, s);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var outp = new List<Pair>();
        foreach (var s in sessions)
        {
            if (s.Collision is not { Kind: Kind.File } m) continue;
            foreach (var o in m.Others)
            {
                if (!byId.TryGetValue(o.Id, out var them)) continue;
                var ids = new[] { s.Id, o.Id }.OrderBy(x => x, StringComparer.Ordinal).ToArray();
                var key = $"file|{Flyby.Normalised(m.Path)}|{ids[0]}|{ids[1]}";
                if (!seen.Add(key)) continue;
                // `o.At` is their edit; ours is on their row, when they carry it.
                var mine = them.Collision?.Others.FirstOrDefault(x => x.Id == s.Id)?.At ?? 0;
                outp.Add(o.At >= mine ? new Pair(key, m.Path, them, s) : new Pair(key, m.Path, s, them));
            }
        }
        return outp;
    }
}
