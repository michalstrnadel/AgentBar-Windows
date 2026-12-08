using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AgentBar.Core.Home;

namespace AgentBar.Core.Wiring;

/// Which agents the user told AgentBar to leave alone.
///
/// The installer wires every agent it finds, on every launch — the right default,
/// and the wrong one for somebody who uses Cursor for one thing and wants AgentBar
/// nowhere near it. This is the list of exceptions, and it lives in a file rather
/// than in the app's settings because the CLI's `install-hooks` and `doctor` read
/// the same answer:
///
///     %USERPROFILE%\.agentbar\wire-disabled
///     # comments and blank lines are ignored
///     cursor
///     gemini   # a trailing comment too
///
/// One agent id per line (the ids of `docs/protocol.md`). A token that is not an id
/// is skipped; an id this build does not know is kept, untouched, so a newer CLI's
/// agent survives an older app saving the file. Missing file means nothing is
/// disabled. Written atomically (0644 where the file system has modes).
public static class WiringPrefs
{
    public const string FileName = "wire-disabled";

    public static string Url(string? home = null) => AgentBarHome.PathOf(FileName, home);

    private static readonly Regex IdShape = new(@"\A[a-z0-9][a-z0-9_-]*\z", RegexOptions.CultureInvariant);

    /// The ids in `text`. Everything after a `#` is a comment; surrounding blanks go;
    /// anything that is not shaped like an agent id is ignored rather than trusted.
    ///
    /// "Blank" and "line break" are Foundation's, which the shared fixture pins: a
    /// line ends at any Unicode newline (CR, LF, NEL, LS, PS, VT, FF), and a blank is
    /// a tab, any space separator (no-break spaces included) or a zero-width space.
    public static HashSet<string> Parse(string text)
    {
        var out_ = new HashSet<string>();
        // A byte-order mark in front of the first id: whether reading strips it
        // depends on the reader, so it is dropped here.
        if (text.Length > 0 && text[0] == '\uFEFF') text = text[1..];
        foreach (var raw in text.Split(new[] { '\n', '\r', '\u0085', '\u2028', '\u2029', '\u000B', '\u000C' }))
        {
            var hash = raw.IndexOf('#');
            var line = hash >= 0 ? raw[..hash] : raw;
            var id = TrimBlanks(line).ToLowerInvariant();
            if (id.Length == 0 || !IdShape.IsMatch(id)) continue;
            out_.Add(id);
        }
        return out_;
    }

    private static bool IsBlank(char c) =>
        c == '\t' || c == '\u200B' || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator;

    private static string TrimBlanks(string s)
    {
        var start = 0;
        var end = s.Length;
        while (start < end && IsBlank(s[start])) start++;
        while (end > start && IsBlank(s[end - 1])) end--;
        return s[start..end];
    }

    public static string Render(IEnumerable<string> ids) =>
        string.Join("\n", new[]
        {
            "# Agents AgentBar leaves unwired, one id per line.",
            "# Written by AgentBar (Settings > Agents) and the agentbar CLI.",
        }.Concat(ids.OrderBy(s => s, StringComparer.Ordinal))) + "\n";

    /// Unreadable reads as empty: the file is the user's opt-out, and failing to read
    /// it must not be worse than not having one.
    public static HashSet<string> Load(string? home = null) => ReadIds(Url(home));

    public static bool IsDisabled(string id, string? home = null) => Load(home).Contains(id);

    /// An empty set removes the file, so "nothing disabled" has one spelling on disk.
    public static void Save(IEnumerable<string> ids, string? home = null) =>
        WriteIds(Url(home), ids.ToHashSet(), Render);

    /// One integration on or off, everything else in both files — unknown ids
    /// included — kept. A default-off integration is switched by `wire-enabled`:
    /// on adds it there (and takes it out of `wire-disabled`, which would otherwise
    /// still win), off takes it out again — so "off" is, once more, the file not
    /// mentioning it.
    public static void Set(string id, bool disabled, string? home = null)
    {
        var ids = Load(home);
        if (DefaultOff.Contains(id))
        {
            var on = LoadEnabled(home);
            if (disabled) on.Remove(id);
            else { on.Add(id); ids.Remove(id); }
            SaveEnabled(on, home);
            if (!ids.SetEquals(Load(home))) Save(ids, home);
            return;
        }
        if (disabled) ids.Add(id); else ids.Remove(id);
        Save(ids, home);
    }

    // MARK: - Integrations that start off

    /// Integrations nobody gets without asking. Every agent is wired the moment it is
    /// found; these are not, because what they put in place is more than a status
    /// bridge — the Claude Code mod runs inside Claude Code's own process.
    ///
    /// Opting in is a second file rather than a line seeded into `wire-disabled`, and
    /// that is deliberate. A seed has to remember it was planted: `wire-disabled`
    /// saved empty is *deleted*, so somebody who switched every agent back on would
    /// silently get the mod as well. Here a missing line means off, in every reader,
    /// with nothing to remember.
    public static readonly IReadOnlySet<string> DefaultOff = new HashSet<string> { ClaudeModWiring.Id };
    public const string EnabledFileName = "wire-enabled";

    public static string EnabledUrl(string? home = null) => AgentBarHome.PathOf(EnabledFileName, home);

    /// `wire-enabled`, read by exactly the rules of `wire-disabled`. Unreadable is
    /// empty: failing to read an opt-in must leave the integration off.
    public static HashSet<string> LoadEnabled(string? home = null) => ReadIds(EnabledUrl(home));

    public static string RenderEnabled(IEnumerable<string> ids) =>
        string.Join("\n", new[]
        {
            "# Integrations AgentBar wires only because you asked, one id per line.",
            "# Written by AgentBar (Settings > Agents) and the agentbar CLI.",
        }.Concat(ids.OrderBy(s => s, StringComparer.Ordinal))) + "\n";

    /// Empty removes the file, as `Save` does.
    public static void SaveEnabled(IEnumerable<string> ids, string? home = null) =>
        WriteIds(EnabledUrl(home), ids.ToHashSet(), RenderEnabled);

    /// What every installer pass and every reader acts on: the ids switched off,
    /// plus each default-off integration nobody switched on. `wire-disabled` wins
    /// over `wire-enabled` — a line written there by hand turns anything off.
    public static HashSet<string> EffectiveDisabled(IEnumerable<string> disabled, IEnumerable<string> enabled)
    {
        var out_ = disabled.ToHashSet();
        out_.UnionWith(DefaultOff.Except(enabled));
        return out_;
    }

    public static HashSet<string> EffectiveDisabled(string? home = null) =>
        EffectiveDisabled(Load(home), LoadEnabled(home));

    // MARK: - Files

    private static HashSet<string> ReadIds(string path)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            return JsonText.Utf8(bytes) is { } text ? Parse(text) : new HashSet<string>();
        }
        catch { return new HashSet<string>(); }
    }

    private static void WriteIds(string target, HashSet<string> ids, Func<IEnumerable<string>, string> render)
    {
        if (ids.Count == 0)
        {
            if (File.Exists(target)) File.Delete(target);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        AtomicFile.Write(target, Encoding.UTF8.GetBytes(render(ids)),
                         UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
    }
}

/// `<file>.<pid>.tmp` + rename, the same atomic write the hooks use.
public static class AtomicFile
{
    /// `mode`, where the file system has modes; otherwise the replaced file's own
    /// (Unix) or ACL (Windows `ReplaceFile`) carries over.
    public static void Write(string path, byte[] data, UnixFileMode? mode = null)
    {
        var tmp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(tmp, data);
            if (!OperatingSystem.IsWindows())
            {
                if (mode is { } m) File.SetUnixFileMode(tmp, m);
                else if (File.Exists(path)) File.SetUnixFileMode(tmp, File.GetUnixFileMode(path));
            }
            if (OperatingSystem.IsWindows() && File.Exists(path))
                File.Replace(tmp, path, null, ignoreMetadataErrors: true);
            else
                File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* best effort */ }
        }
    }
}
