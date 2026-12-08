using System.Globalization;
using AgentBar.Core.Games;
using AgentBar.Core.Home;

namespace AgentBar.Core.Settings;

/// What changed, for the person whose AgentBar just changed under them.
///
/// An update installs itself at a quiet moment (`UpdateChecker`), so the release that
/// arrives is one nobody chose to read about. The notes are the CHANGELOG — the same
/// text the GitHub release carries — shipped beside the exe, so they are the notes of
/// the code that is running and readable offline. Nothing announces them: a row in the
/// menu and a dot in the Settings sidebar wait until they are looked at (CLAUDE.md rule
/// 2 — a window that opens itself after an update is exactly what that rule forbids).
///
/// This file is pure: parsing, and the bookkeeping of what has been seen. Drawing is
/// `ReleaseNotesView`; the page is Settings ▸ What's New.
public static class ReleaseNotes
{
    /// The handful of Markdown shapes the changelog is written in. Anything else — an
    /// HTML line for the GitHub page's picture — is left out rather than shown as source.
    public abstract record Block
    {
        public sealed record Heading(string Text) : Block;
        public sealed record Paragraph(string Text) : Block;
        public sealed record Bullet(string Text, int Level) : Block;
    }

    public sealed record Release(string Version, string? Date, IReadOnlyList<Block> Blocks)
    {
        public bool Equals(Release? other) =>
            other is not null && Version == other.Version && Date == other.Date && Blocks.SequenceEqual(other.Blocks);
        public override int GetHashCode() => HashCode.Combine(Version, Date, Blocks.Count);
    }

    // MARK: - Parsing

    /// Every versioned section, newest first, the way the file is written. `## Unreleased`
    /// and anything before the first version are skipped: a dev build must not present
    /// work in progress as something that shipped.
    public static List<Release> Parse(string markdown)
    {
        var output = new List<Release>();
        (string Version, string? Date, List<Block> Blocks)? current = null;
        var para = new List<string>();
        (List<string> Text, int Level)? bullet = null;

        void Flush()
        {
            if (bullet is { } b && b.Text.Count > 0) current?.Blocks.Add(new Block.Bullet(string.Join(" ", b.Text), b.Level));
            bullet = null;
            if (para.Count > 0) current?.Blocks.Add(new Block.Paragraph(string.Join(" ", para)));
            para.Clear();
        }
        void Close()
        {
            Flush();
            if (current is { } r) output.Add(new Release(r.Version, r.Date, r.Blocks));
            current = null;
        }

        foreach (var line in markdown.Replace("\r\n", "\n").Split('\n'))
        {
            var trimmed = line.Trim(' ', '\t');
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                Close();
                if (VersionHeader(line) is { } vh) current = (vh.Version, vh.Date, new List<Block>());
                continue;
            }
            if (current is null) continue;
            if (trimmed.Length == 0) { Flush(); continue; }
            if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                Flush();
                current.Value.Blocks.Add(new Block.Heading(line[4..].Trim(' ', '\t')));
                continue;
            }
            if (trimmed.StartsWith('<')) continue;
            var indent = line.TakeWhile(c => c == ' ').Count();
            if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal))
            {
                Flush();
                bullet = (new List<string> { trimmed[2..] }, indent >= 2 ? 1 : 0);
                continue;
            }
            if (bullet is not null && indent > 0)
            {
                bullet.Value.Text.Add(trimmed);
                continue;
            }
            if (bullet is not null) Flush();
            para.Add(trimmed);
        }
        Close();
        return output;
    }

    /// `## 1.38.0 - 2026-10-05` → ("1.38.0", "2026-10-05"). A heading that does not
    /// start with a version is not a release.
    public static (string Version, string? Date)? VersionHeader(string line)
    {
        var rest = line[3..].Trim(' ', '\t');
        var version = new string(rest.TakeWhile(c => char.IsDigit(c) || c == '.').ToArray());
        var parts = version.Split('.');
        if (parts.Length != 3 || parts.Any(p => p.Length == 0)) return null;
        var tail = rest[version.Length..].Trim(' ', '\t');
        string? date = null;
        if (tail.StartsWith('-') || tail.StartsWith('—'))
        {
            var d = tail[1..].Trim(' ', '\t');
            if (d.Length >= 10) date = d[..10];
        }
        return (version, date);
    }

    /// Numeric semver compare, tolerant of stray suffixes ("1.6.0-beta" → 1.6.0) — the
    /// same rule as `UpdateChecker.IsNewer`.
    public static bool IsNewer(string a, string b)
    {
        static int[] Nums(string s) => s.Split('.')
            .Select(part => int.TryParse(new string(part.TakeWhile(char.IsDigit).ToArray()), out var n) ? n : 0)
            .ToArray();
        var x = Nums(a);
        var y = Nums(b);
        for (var i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            var l = i < x.Length ? x[i] : 0;
            var r = i < y.Length ? y[i] : 0;
            if (l != r) return l > r;
        }
        return false;
    }

    /// The releases newer than `old` and no newer than `upTo`, newest first. `old == null`
    /// means everything up to `upTo`.
    public static List<Release> Between(IEnumerable<Release> all, string? old, string upTo) =>
        all.Where(r => !IsNewer(r.Version, upTo) && (old is null || IsNewer(r.Version, old))).ToList();

    /// The newest release older than `version` — where someone who upgraded before
    /// AgentBar kept track most likely came from.
    public static string? Previous(string version, IEnumerable<Release> all) =>
        all.FirstOrDefault(r => IsNewer(version, r.Version))?.Version;

    /// `CHANGELOG.md` beside the exe.
    public static string BundledPath => Path.Combine(AppContext.BaseDirectory, "CHANGELOG.md");

    private static readonly Lazy<List<Release>> bundled = new(() => Load(BundledPath));

    /// The running copy's own changelog, parsed once. Empty when the file is missing (a
    /// `dotnet run` build may not carry it): the page then says so instead of showing
    /// nothing.
    public static IReadOnlyList<Release> Bundled => bundled.Value;

    /// A changelog on disk; empty when it is missing, unreadable or absurdly large.
    public static List<Release> Load(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length >= 4 << 20) return new List<Release>();
            return Parse(File.ReadAllText(path));
        }
        catch (IOException) { return new List<Release>(); }
        catch (UnauthorizedAccessException) { return new List<Release>(); }
    }

    public const string AllReleasesUrl = "https://github.com/" + AgentBar.Core.Extras.Update.UpdateRelease.Repo + "/releases";

    private static readonly CultureInfo EnGb = CultureInfo.GetCultureInfo("en-GB");

    /// "5 October 2026" for "2026-10-05"; the raw text if it will not parse.
    public static string DisplayDate(string ymd) =>
        DateTime.TryParseExact(ymd, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d.ToString("d MMMM yyyy", EnGb) : ymd;

    // MARK: - What has been seen

    /// Raised when the notes went from unread to read, so the sidebar dot and the menu
    /// row can drop it.
    public static event Action? Changed;

    /// How long the menu offers a release's notes. The page keeps them for good, and its
    /// sidebar dot stays until they are opened; a menu row that never went away would
    /// become furniture nobody reads.
    public const double MenuOffer = 14 * 86_400;

    public const string SeenKey = "releaseNotesSeen";
    /// Unix seconds, as invariant text (the store has no dates).
    public const string SinceKey = "releaseNotesUnseenSince";

    /// The newest version whose notes were looked at, or that never needed it (the
    /// version first installed). Null only before the first launch that knew.
    public static string? Seen(IPrefsStore d) => d.GetString(SeenKey) is { Length: > 0 } s ? s : null;

    private static double? Since(IPrefsStore d) =>
        double.TryParse(d.GetString(SinceKey), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    /// Called once per launch, before anything is drawn. A fresh install has nothing to
    /// catch up on — the welcome window is its introduction. A copy upgraded from before
    /// this bookkeeping existed has no record of where it came from, so the newest
    /// release's notes count as unseen and older ones as read: offering a month of
    /// changelog to someone who lived through it is noise.
    public static void NoteLaunch(string current, bool existingInstall, IReadOnlyList<Release> releases,
                                  IPrefsStore d, double now)
    {
        if (Seen(d) is null)
            d.SetString(SeenKey, existingInstall ? Previous(current, releases) ?? "0" : current);
        if (IsNewer(current, Seen(d) ?? current))
        {
            if (Since(d) is null) d.SetString(SinceKey, now.ToString("R", CultureInfo.InvariantCulture));
        }
        else
        {
            d.SetString(SinceKey, "");
        }
    }

    /// The releases this person has not seen the notes of, newest first. Empty after a
    /// downgrade, a fresh install, or once the page was opened.
    public static List<Release> Unseen(string current, IReadOnlyList<Release> releases, IPrefsStore d)
    {
        if (Seen(d) is not { } s || !IsNewer(current, s)) return new List<Release>();
        return Between(releases, s, current);
    }

    /// The version the menu offers notes for, while it still does.
    public static string? MenuOfferVersion(string current, IReadOnlyList<Release> releases, IPrefsStore d, double now)
    {
        if (Unseen(current, releases, d).Count == 0 || Since(d) is not { } since || now - since >= MenuOffer) return null;
        return current;
    }

    /// The page was shown: everything up to `current` has been seen.
    public static void MarkSeen(string current, IPrefsStore d)
    {
        var had = Since(d) is not null || IsNewer(current, Seen(d) ?? current);
        if (!IsNewer(Seen(d) ?? "0", current)) d.SetString(SeenKey, current);
        d.SetString(SinceKey, "");
        if (had) Changed?.Invoke();
    }

    /// Whether this PC ran AgentBar before this launch: a preference only the app writes
    /// (`domain` is the keys settings.json held when this launch started), or the hook
    /// copies it keeps in its folder.
    public static bool LooksLikeExistingInstall(IReadOnlyCollection<string>? domain, string? root = null)
    {
        foreach (var key in new[] { "presentationMode", "showWelcomeOnLaunch", "autoUpdate", "updateInstallAttempt" })
            if (domain?.Contains(key) == true) return true;
        return Directory.Exists(Path.Combine(root ?? AgentBarHome.Root(), "hooks"));
    }
}

/// The updater's state as What's New words it. The app maps its `UpdateChecker` onto
/// this, so the sentences are tested here.
public enum UpdatePhase { Idle, Checking, UpToDate, Available, Downloading, Ready, Failed }

/// The words on Settings ▸ What's New, worked out without a window.
public static class WhatsNewPage
{
    /// The releases shown below the unread ones: enough to see what came just before,
    /// and no more — the full history is a link away.
    public const int OlderNotesShown = 3;

    public const string NoBundledNotes = "This build carries no release notes — every release's are on GitHub.";
    public const string NoUpcomingNotes = "Its release came without notes.";

    public static string UpcomingHeader(string v) => $"Coming in {v}";

    public static string InstalledHeader(int unread) => unread switch
    {
        0 => "Recent releases",
        1 => "New since you last looked",
        _ => $"New since you last looked — {unread} releases",
    };

    /// The line under the version: what the updater is doing, in a sentence.
    public static string StatusLine(UpdatePhase s, string version, bool autoUpdate, string reason = "") => s switch
    {
        UpdatePhase.Available => autoUpdate ? $"{version} is out and downloads by itself. Its notes are below."
                                            : $"{version} is out. Its notes are below.",
        UpdatePhase.Downloading => $"Downloading {version}…",
        UpdatePhase.Ready => $"{version} is ready and installs itself once nothing is waiting on you.",
        UpdatePhase.Checking => "Checking for updates…",
        UpdatePhase.UpToDate => "This is the newest release.",
        UpdatePhase.Failed => (reason.Length == 0 ? "The check failed" : reason) + ".",
        _ => autoUpdate ? "Updates install themselves when nothing is waiting on you."
                        : "Updates wait for you to install them — Settings ▸ General.",
    };

    public static string ButtonTitle(UpdatePhase s) => s switch
    {
        UpdatePhase.Available => "Install & Relaunch",
        UpdatePhase.Ready => "Relaunch now",
        UpdatePhase.Downloading => "Downloading…",
        UpdatePhase.Checking => "Checking…",
        UpdatePhase.UpToDate => "Up to date",
        _ => "Check for Updates",
    };

    public static bool ButtonEnabled(UpdatePhase s) =>
        s is not (UpdatePhase.Downloading or UpdatePhase.Checking or UpdatePhase.UpToDate);

    /// The click: install what is on offer, otherwise check.
    public static bool ButtonInstalls(UpdatePhase s) => s is UpdatePhase.Available or UpdatePhase.Ready;

    /// The installed releases the page lists: every unread one, then up to `older`
    /// before them. Never one newer than the running copy — a dev build's changelog may
    /// run ahead of its version.
    public static (List<ReleaseNotes.Release> Unread, List<ReleaseNotes.Release> Older) Shown(
        IReadOnlyList<ReleaseNotes.Release> all, string current, IReadOnlySet<string> unread, int older)
    {
        var installed = ReleaseNotes.Between(all, null, current);
        var fresh = installed.Where(r => unread.Contains(r.Version)).ToList();
        var rest = installed.Where(r => !unread.Contains(r.Version)).ToList();
        // With nothing unread the running release leads, so the page is never empty.
        return (fresh, rest.Take(fresh.Count == 0 ? older + 1 : older).ToList());
    }
}
