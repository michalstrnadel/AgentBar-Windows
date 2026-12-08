using System.Text.RegularExpressions;

namespace AgentBar.Core.Rules;

/// The path questions `RuleEngine` asks, answered for both spellings a path arrives in
/// on Windows: the agent's own (`C:\work\repo`, `\\server\share\repo`) and the POSIX one
/// a Bash tool running under Git Bash writes (`/usr/bin/git`, `./src/x`). macOS asked
/// `NSString` and `realpath(3)`; this is the same set of questions with the edges a
/// Windows path has, and every one of them answered towards refusing.
///
/// - Every path is compared in one spelling: separators as `/`, `.` dropped, `..`
///   applied, no trailing separator. `C:\work\` and `c:/work` are one directory.
/// - **Containment is by component, never by text.** `C:\work` does not contain
///   `C:\workshop`, the way `/a/b` does not contain `/a/bc`.
/// - On Windows — or whenever either side is a drive or UNC path — components compare
///   case-insensitively, because NTFS does: `C:\Work` and `c:\work` are one folder.
///   POSIX paths on a POSIX host compare as the Swift code did, exactly.
/// - A path written a way nobody can read the same way twice — drive-relative
///   (`C:foo`), a device or `\\?\` path, a rooted path with no drive (`\foo`) next to a
///   drive cwd — is not a path this code can judge, and callers refuse it.
/// - An MSYS path (`/c/work`) is NOT translated to `C:\work`. It is compared as the
///   POSIX path it is written as, which puts it outside every drive-letter cwd, so a
///   rule never approves through it. That costs a prompt; translating it would be one
///   more way for the text and the disk to disagree.
public static class RulePath
{
    public enum Kind
    {
        /// `/x/y`
        Posix,
        /// `C:/x/y`
        Drive,
        /// `//server/share/x`
        Unc,
        /// `x/y`, `./x`, `..`
        Relative,
        /// `C:x` (relative to drive C's own current directory), `//?/…`, `//./…`, `//server`
        /// with no share: written so that what it names depends on state nobody here sees.
        Unreadable,
    }

    /// Separators as `/`.
    public static string Slashes(string path) => path.Replace('\\', '/');

    public static Kind KindOf(string path)
    {
        var p = Slashes(path);
        if (p.Length == 0) return Kind.Relative;
        if (p.StartsWith("//", StringComparison.Ordinal))
        {
            if (p.StartsWith("//?/", StringComparison.Ordinal) || p.StartsWith("//./", StringComparison.Ordinal)
                || p.StartsWith("/??/", StringComparison.Ordinal))
                return Kind.Unreadable;
            var parts = p[2..].Split('/');
            return parts.Length >= 2 && parts[0].Length > 0 && parts[1].Length > 0 ? Kind.Unc : Kind.Unreadable;
        }
        if (p[0] == '/') return Kind.Posix;
        if (p.Length >= 2 && char.IsAsciiLetter(p[0]) && p[1] == ':')
            return p.Length >= 3 && p[2] == '/' ? Kind.Drive : Kind.Unreadable;
        // `http://…`, `HKCU:/Software`, `env:PATH`: a scheme or a PowerShell drive in front
        // of the first separator. Not a file under the directory, whatever the text says.
        var colon = p.IndexOf(':');
        var slash = p.IndexOf('/');
        if (colon > 0 && (slash < 0 || colon < slash)) return Kind.Unreadable;
        return Kind.Relative;
    }

    public static bool IsAbsoluteKind(Kind k) => k is Kind.Posix or Kind.Drive or Kind.Unc;

    /// Whether components compare without case here: on Windows always, elsewhere only
    /// for a drive or UNC path (a Windows path being judged on another machine, as the
    /// tests do).
    public static bool IgnoresCase(string path) =>
        OperatingSystem.IsWindows() || KindOf(path) is Kind.Drive or Kind.Unc;

    public static StringComparison Comparison(string path) =>
        IgnoresCase(path) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// The root (`/`, `C:`, `//server/share`) and the components after it, `.` and empty
    /// ones dropped and nothing else touched — `..` stays, for the caller to apply
    /// lexically or on disk. Null for a path that is not absolute.
    public static (string Root, List<string> Parts)? Split(string path)
    {
        var p = Slashes(path);
        string root;
        string rest;
        switch (KindOf(p))
        {
            case Kind.Posix:
                root = "/";
                rest = p;
                break;
            case Kind.Drive:
                root = p[..2];
                rest = p[2..];
                break;
            case Kind.Unc:
                var bits = p[2..].Split('/');
                root = "//" + bits[0] + "/" + bits[1];
                rest = string.Join("/", bits.Skip(2));
                break;
            default:
                return null;
        }
        var parts = rest.Split('/').Where(s => s.Length > 0 && s != ".").ToList();
        return (root, parts);
    }

    /// `root` and `parts` written back as one path.
    public static string Join(string root, IEnumerable<string> parts)
    {
        var tail = string.Join("/", parts);
        if (root == "/") return "/" + tail;
        return tail.Length == 0 ? (root.EndsWith(':') ? root + "/" : root) : root + "/" + tail;
    }

    /// `..` applied to the text, never above the root. NSString's `standardizingPath`,
    /// for the half of the check that reads the path as written.
    public static string? Lexical(string path)
    {
        if (Split(path) is not { } s) return null;
        var stack = new List<string>();
        foreach (var part in s.Parts)
        {
            if (part == "..") { if (stack.Count > 0) stack.RemoveAt(stack.Count - 1); }
            else stack.Add(part);
        }
        return Join(s.Root, stack);
    }

    /// A directory an agent reported, in the one spelling this file compares; null when
    /// it is not absolute, or is written a way nobody can read the same way twice.
    public static string? Directory(string cwd) => cwd.Length == 0 ? null : Lexical(cwd);

    /// The user's home, in this file's spelling.
    public static string Home =>
        Slashes(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    /// `path` read from `cwd`: `~` is home, a relative path is joined on. Separators
    /// normalised, `.` dropped and `..` still in place (see `Lexical`). Null when it
    /// cannot be read — `C:foo`, `\\?\`, or a rooted path of a different kind than
    /// `cwd` that still needs `cwd` to mean anything.
    public static string? Joined(string path, string cwd)
    {
        var p = Slashes(path);
        if (p.StartsWith('~')) p = Home + p[1..];
        var kind = KindOf(p);
        if (kind == Kind.Unreadable) return null;
        if (kind == Kind.Relative)
        {
            if (!IsAbsoluteKind(KindOf(cwd))) return null;
            p = Slashes(cwd).TrimEnd('/') + "/" + p;
        }
        return Split(p) is { } s ? Join(s.Root, s.Parts) : null;
    }

    /// `RuleEngine.absolute`: `path` from `cwd`, `..` applied to the text. Null when it
    /// cannot be read.
    public static string? Absolute(string path, string cwd) =>
        Joined(path, cwd) is { } j ? Lexical(j) : null;

    /// Whether `path` is `base` or below it, compared component by component. A path
    /// and a base of different kinds (`/x` and `C:\x`) are never inside one another.
    public static bool IsInside(string path, string @base)
    {
        if (Split(path) is not { } a || Split(@base) is not { } b) return false;
        var (pr, pp) = a;
        var (br, bp) = b;
        var cmp = IgnoresCase(path) || IgnoresCase(@base) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(pr, br, cmp)) return false;
        if (pp.Count < bp.Count) return false;
        for (var i = 0; i < bp.Count; i++)
            if (!string.Equals(pp[i], bp[i], cmp)) return false;
        return true;
    }

    /// The textual containment `RuleEngine.matches` asks of a session's directory and a
    /// rule's: both read as written (`..` applied), compared by component.
    public static bool DirectoryIsWithin(string cwd, string ruleCwd)
    {
        if (Directory(cwd) is not { } c || Directory(ruleCwd) is not { } r) return false;
        return IsInside(c, r);
    }

    // MARK: - On disk

    /// `path` with every symbolic link and junction followed, the way the system follows
    /// them: `..` is applied to the directory a link led to, not to the text in front of
    /// it (`link/..` is the link target's parent — `realpath(3)` and `chdir` agree on
    /// that, and a tidied string does not). The part that does not exist yet is kept as
    /// written, so a file an edit is about to create resolves by its folder. Null when
    /// it cannot be resolved: unreadable, a loop, or a link whose target cannot be read.
    public static string? Resolve(string path)
    {
        if (Split(path) is not { } start) return null;
        var root = start.Root;
        var pending = new Queue<string>(start.Parts);
        var stack = new List<string>();
        var hops = 0;
        while (pending.Count > 0)
        {
            var part = pending.Dequeue();
            if (part == "..")
            {
                if (stack.Count > 0) stack.RemoveAt(stack.Count - 1);
                continue;
            }
            var next = Join(root, stack.Append(part));
            string? target;
            try
            {
                target = LinkTarget(next);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
                                          or NotSupportedException)
            {
                return null;
            }
            if (target is null)
            {
                stack.Add(part);
                continue;
            }
            if (++hops > 40) return null;
            var t = Slashes(StripDevicePrefix(target));
            var rest = pending.ToList();
            string full;
            switch (KindOf(t))
            {
                case Kind.Relative:
                    full = Join(root, stack) + "/" + t;
                    break;
                case Kind.Posix or Kind.Drive or Kind.Unc:
                    full = t;
                    break;
                default:
                    return null;
            }
            if (Split(full) is not { } moved) return null;
            root = moved.Root;
            stack.Clear();
            pending = new Queue<string>(moved.Parts.Concat(rest));
        }
        return Join(root, stack);
    }

    /// Where the link at `path` points, or null when `path` is not a link (or does not
    /// exist). A junction counts: .NET reports its target the same way.
    private static string? LinkTarget(string path)
    {
        var native = OperatingSystem.IsWindows() ? path.Replace('/', '\\') : path;
        try
        {
            return System.IO.Directory.Exists(native) ? new DirectoryInfo(native).LinkTarget : new FileInfo(native).LinkTarget;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static string StripDevicePrefix(string target)
    {
        var t = target;
        if (t.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + t[8..];
        if (t.StartsWith(@"\\?\", StringComparison.Ordinal) || t.StartsWith(@"\??\", StringComparison.Ordinal)) return t[4..];
        return t;
    }

    /// `realpath(3)` of a directory that exists, else null.
    public static string? RealDirectory(string path)
    {
        if (path.Length == 0 || Resolve(path) is not { } real) return null;
        var native = OperatingSystem.IsWindows() ? real.Replace('/', '\\') : real;
        return System.IO.Directory.Exists(native) ? real : null;
    }

    // MARK: - Windows names that are not what they look like

    private static readonly Regex ShortName = new(@"~[0-9]", RegexOptions.CultureInvariant);
    private static readonly Regex DeviceName = new(@"^(con|prn|aux|nul|com[0-9¹²³]|lpt[0-9¹²³]|conin\$|conout\$)(\..*)?$",
                                                   RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// Why a component of a Windows path names something other than what its text says,
    /// or null. Each of these is a second spelling of a name the refusal table checks —
    /// `.SSH~1` for `.ssh`, `.env.` and `.env ` for `.env` (Win32 drops trailing dots and
    /// blanks), `.env::$DATA` for `.env` (an NTFS stream), `NUL` for a device rather than
    /// a file — so a path carrying one is not understood, and is refused.
    public static string? WindowsTrick(string path)
    {
        if (Split(path) is not { } s) return null;
        foreach (var part in s.Parts)
        {
            if (part is "." or "..") continue;
            if (part.Contains(':')) return "a path naming an NTFS stream";
            if (part.EndsWith('.') || part.EndsWith(' ')) return "a path whose name Windows reads without its trailing dot or blank";
            if (ShortName.IsMatch(part)) return "a short (8.3) name that may stand for another";
            if (DeviceName.IsMatch(part)) return "a device name, not a file";
        }
        return null;
    }
}
