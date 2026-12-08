namespace AgentBar.Core.Text;

/// The path questions the Swift code asks through `NSString`, answered the way the
/// platform the port runs on spells paths. Where macOS asks `hasPrefix("/")`, this asks
/// `Path.IsPathFullyQualified` — `C:\…` and `\\server\share\…` on Windows, `/…` elsewhere.
/// A path that is merely rooted (`\foo`, relative to whatever drive is current) is not
/// a place anybody chose, the same way a relative one is not.
public static class PathText
{
    public static bool IsAbsolute(string path) =>
        !string.IsNullOrEmpty(path) && Path.IsPathFullyQualified(path);

    /// `standardizingPath`: `.` and `..` resolved and a trailing separator dropped, without
    /// touching the disk. A relative path keeps its spelling, trailing separator aside —
    /// `standardizingPath` does not make one absolute either.
    public static string Standardize(string path)
    {
        if (string.IsNullOrEmpty(path)) return path;
        if (!IsAbsolute(path)) return TrimTrailingSeparators(path);
        string full;
        try { full = Path.GetFullPath(path); }
        catch (ArgumentException) { return path; }
        catch (NotSupportedException) { return path; }
        catch (PathTooLongException) { return path; }
        return TrimTrailingSeparators(full);
    }

    /// `lastPathComponent`.
    public static string LastComponent(string path)
    {
        var p = TrimTrailingSeparators(path);
        var name = Path.GetFileName(p);
        return string.IsNullOrEmpty(name) ? p : name;
    }

    /// `deletingLastPathComponent`, or the path itself at a root.
    public static string Parent(string path)
    {
        var p = TrimTrailingSeparators(path);
        var up = Path.GetDirectoryName(p);
        return string.IsNullOrEmpty(up) ? p : up;
    }

    /// The trailing separators off, a root (`/`, `C:\`) left whole.
    public static string TrimTrailingSeparators(string path)
    {
        if (string.IsNullOrEmpty(path)) return path;
        var root = SafeRoot(path);
        var end = path.Length;
        while (end > root.Length && end > 1 && IsSeparator(path[end - 1])) end--;
        return path[..end];
    }

    private static string SafeRoot(string path)
    {
        try { return Path.GetPathRoot(path) ?? ""; }
        catch (ArgumentException) { return ""; }
    }

    private static bool IsSeparator(char c) => c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar;
}
