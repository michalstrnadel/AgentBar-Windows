namespace AgentBar.Core.Extras;

/// Your latest screenshot, a drag away from an agent.
///
/// While the island is open — and only then — a screenshot taken in the last few minutes
/// shows as a thumbnail in its footer; drag it onto a session (or click it and pick one)
/// and `DropToAgent` hands it over. It never opens the island and never appears in a
/// closed one.
///
/// **Off by default.** On macOS reading the screenshot folder is what the system asks
/// permission for; Windows asks nothing, but looking in somebody's Pictures folder is
/// still something they switch on, not something they find out about.
///
/// Where: the Screenshots known folder (`FOLDERID_Screenshots`, normally
/// `%USERPROFILE%\Pictures\Screenshots`), which is where Win+PrtScn and the Snipping
/// Tool's auto-save write. The app resolves it (`SHGetKnownFolderPath`) and passes it in.
/// What: macOS trusts the attribute the screenshot tool sets on each file; Windows sets
/// none, so the folder is the mark — an image file in it, written in the last three
/// minutes.
public static class ScreenshotShelf
{
    public const double Window = 3 * 60;

    public static readonly IReadOnlyList<string> ImageExtensions = new[] { ".png", ".jpg", ".jpeg" };

    public sealed record File(string Path, DateTime ModifiedUtc);

    /// The newest screenshot in `files` taken within `Window` of `now`, or null. A file
    /// dated a little in the future (clock skew on a synced folder) still counts; one far
    /// in the future does not.
    public static string? Latest(IEnumerable<File> files, DateTime nowUtc) =>
        files.Where(f => ImageExtensions.Contains(System.IO.Path.GetExtension(f.Path).ToLowerInvariant()))
             .Select(f => (f, Age: (nowUtc - f.ModifiedUtc).TotalSeconds))
             .Where(x => x.Age <= Window && x.Age >= -5)
             .OrderByDescending(x => x.f.ModifiedUtc)
             .Select(x => x.f.Path)
             .FirstOrDefault();

    /// The listing `Latest` reads. A missing folder is an empty one.
    public static List<File> Listing(string dir)
    {
        try
        {
            return new DirectoryInfo(dir).EnumerateFiles()
                .Where(f => (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0)
                .Select(f => new File(f.FullName, f.LastWriteTimeUtc)).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new List<File>();
        }
    }

    /// `Latest`, memoised on the folder's own modification time: the island rebuilds its
    /// footer often while it is open, and a directory listing each time is not free. Null
    /// when switched off — the folder is not even looked at.
    public sealed class Cache
    {
        private (string Dir, DateTime Stamp, DateTime At, string? Path)? _cache;

        public string? Current(bool enabled, string dir, DateTime nowUtc)
        {
            if (!enabled || dir.Length == 0) return null;
            DateTime stamp;
            try { stamp = System.IO.Directory.GetLastWriteTimeUtc(dir); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
            if (_cache is { } c && c.Dir == dir && c.Stamp == stamp && (nowUtc - c.At).TotalSeconds < 20)
            {
                if (c.Path is null) return null;
                try
                {
                    return (nowUtc - System.IO.File.GetLastWriteTimeUtc(c.Path)).TotalSeconds <= Window ? c.Path : null;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
            }
            var path = Latest(Listing(dir), nowUtc);
            _cache = (dir, stamp, nowUtc, path);
            return path;
        }
    }
}
