using System.Globalization;
using AgentBar.Core.Home;

namespace AgentBar.Core.Sessions;

/// Where Claude Code keeps its transcripts, and how their times are written — the part
/// of `Weight.swift`'s `WeightReader` that the session units need (`StalledTurn`,
/// `WorkSpans`). The token accounting itself (`Weight`, `WeightReader.claude/codex`) is
/// not ported here; the class is `partial` so that port can join it in a file of its own.
public static partial class WeightReader
{
    private static readonly string[] IsoFormats =
    {
        "yyyy-MM-dd'T'HH:mm:ssK",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK",
    };

    /// An ISO-8601 internet date-time with a zone (`Z` or `±hh:mm`), with or without
    /// fractional seconds; null for anything else.
    public static DateTimeOffset? ParseISO(string s) =>
        DateTimeOffset.TryParseExact(s, IsoFormats, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var d) ? d : null;

    /// `ParseISO` as Unix seconds, sub-second part kept.
    public static double? ParseISOSeconds(string s) =>
        ParseISO(s) is { } d ? (d.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / (double)TimeSpan.TicksPerSecond : null;

    /// Every `.claude*` directory that holds a `projects` folder, link-resolved and
    /// deduped.
    ///
    /// Globbed rather than listed, because the split-config layouts are named by
    /// whoever set them up: one machine has `.claude`, `.claude-work`,
    /// `.claude-personal` **and** `.claude-science`, and a hard-coded list of three
    /// silently ignored the fourth. Resolution matters because these are commonly
    /// linked to one another, and enumerating the same transcripts under two path
    /// strings counted every token twice.
    public static List<string> ClaudeRoots(string? home = null)
    {
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var outp = new List<string>();
        foreach (var dir in ClaudeConfigDirs(home))
        {
            var projects = Path.Combine(dir, "projects");
            if (!Directory.Exists(projects)) continue;
            var resolved = Collisions.Canonical(projects);
            if (seen.Add(resolved)) outp.Add(resolved);
        }
        return outp;
    }

    /// Every Claude Code config directory on the machine, transcripts or not —
    /// `.claude` plus any `.claude-<something>` a `CLAUDE_CONFIG_DIR` created.
    /// `ClaudeRoots` is this list narrowed to the ones holding transcripts; things that
    /// live beside the transcripts (the credential file, the version marker) need the
    /// unnarrowed one. One rule for "where does Claude Code live", in one place, because
    /// two would disagree the first time someone adds a suffix.
    public static List<string> ClaudeConfigDirs(string? home = null)
    {
        home ??= AgentBarHome.RealHome;
        string[] items;
        try { items = Directory.GetFileSystemEntries(home).Select(Path.GetFileName).OfType<string>().ToArray(); }
        catch (IOException) { return new(); }
        catch (UnauthorizedAccessException) { return new(); }
        return items.Where(n => n == ".claude" || n.StartsWith(".claude-", StringComparison.Ordinal))
            .OrderBy(n => n, StringComparer.Ordinal)
            .Select(n => Path.Combine(home, n))
            .ToList();
    }

    /// Claude Code's session id **is** its transcript's file name. So the lookup is
    /// exact, with no matching heuristics: derive the project slug from `cwd` for the
    /// common case, and fall back to walking the project folders when that does not land
    /// (a session that moved, or a slug rule that changed).
    public static string? Transcript(string sessionId, string cwd, string? home = null)
    {
        var roots = ClaudeRoots(home);
        var file = sessionId + ".jsonl";
        if (!string.IsNullOrEmpty(cwd))
        {
            var slug = Slugify(cwd);
            foreach (var root in roots)
            {
                var guess = Path.Combine(root, slug, file);
                if (File.Exists(guess)) return guess;
            }
        }
        foreach (var root in roots)
        {
            string[] dirs;
            try { dirs = Directory.GetDirectories(root); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            foreach (var dir in dirs)
            {
                if (Path.GetFileName(dir).StartsWith('.')) continue;   // skipsHiddenFiles
                var candidate = Path.Combine(dir, file);
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }

    /// `/Users/me/src/My App` → `-Users-me-src-My-App`; `C:\src\My App` → `C--src-My-App`.
    /// Claude Code's own rule for naming a project folder: every character that is not a
    /// letter, digit or underscore becomes a dash.
    public static string Slugify(string path)
    {
        var sb = new System.Text.StringBuilder(path.Length);
        foreach (var r in path.EnumerateRunes())
            sb.Append(System.Text.Rune.IsLetterOrDigit(r) || r.Value == '_' ? r.ToString() : "-");
        return sb.ToString();
    }
}
