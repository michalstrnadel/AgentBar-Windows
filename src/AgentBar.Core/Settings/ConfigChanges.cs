using AgentBar.Core.Home;
using AgentBar.Core.Wiring;

namespace AgentBar.Core.Settings;

/// What the changes sheet says (`ConfigChangesSheet` on macOS), without the sheet.
///
/// The installer runs on every launch and almost always writes nothing. When it does
/// write — a first install, a node that moved, a release that wires a new event — it
/// used to be invisible. This is where the answer lives instead, in two halves:
///
/// - **Not written yet.** What a re-install would change right now, worked out by the
///   installer's own code (`HookInstaller.Preview`) rather than by a description of it,
///   with a button that writes it. Empty on a machine where everything is wired, which
///   is nearly always.
/// - **Written.** The last writes from `ConfigBackup`'s record, each with its diff and
///   the backup it kept beside the file.
///
/// The same sheet answers the Agents switches in a second mode (`Mode.Toggle`): the
/// pending half only, for that one agent — and instead of **Write it now**, **Cancel**
/// and **Apply**. Switching an agent on or off is a write into its settings like any
/// other, so it is shown like any other before it happens.
public static class ConfigChanges
{
    /// One line of the picker: a write still to come, or one already made.
    public sealed record Entry(ConfigBackup.Record Record, bool Pending);

    /// What the sheet is for: everything AgentBar did and would do, or one agent being
    /// switched on (`Wire`) or off.
    public abstract record Mode
    {
        public sealed record All : Mode;
        public sealed record Toggle(string Agent, string Name, bool Wire) : Mode;
        public static readonly Mode Everything = new All();
    }

    /// Pending first — it is the half that still wants a decision — then the record,
    /// newest first, as `ConfigBackup.Recent` already orders it.
    public static List<Entry> Entries(IEnumerable<ConfigBackup.Record> pending, IEnumerable<ConfigBackup.Record> written) =>
        pending.Select(r => new Entry(r, true)).Concat(written.Select(r => new Entry(r, false))).ToList();

    /// `~\…` rather than `C:\Users\name\…`: the part of the path that says something.
    public static string Short(string path, string? home = null) => AgentsPage.Tilde(path, home ?? AgentBarHome.RealHome);

    public static string Title(Entry e, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        if (e.Pending) return "Not written yet · " + Short(e.Record.Path);
        zone ??= TimeZoneInfo.Local;
        var when = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds((long)(e.Record.Ts * 1000)), zone);
        var today = TimeZoneInfo.ConvertTime(now, zone);
        var format = when.Date == today.Date ? "HH:mm" : "d MMM HH:mm";
        return when.ToString(format, System.Globalization.CultureInfo.GetCultureInfo("en-US")) + " · " + Short(e.Record.Path);
    }

    /// The sentence under the picker: where the original went, which is the half of the
    /// answer a diff cannot give.
    public static string Caption(Entry e, Mode mode, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        var r = e.Record;
        if (e.Pending)
        {
            var who = mode is Mode.All ? "The next launch" : "Apply";
            if (r.IsRemoval) return $"{who} removes this file. A copy is kept beside it first.";
            return exists(r.Path)
                ? $"{who} writes this. The file as it is now will be kept beside it first."
                : $"{who} creates this file.";
        }
        if (r.Backup is not { } backup) return "AgentBar created this file, so there was nothing to keep.";
        return exists(backup)
            ? $"The file as it was is kept as {Short(backup)}."
            : $"Kept as {Short(backup)}, since rotated away — the last {ConfigBackup.Keep} copies stay.";
    }

    public static (string Title, string Blurb) Heading(Mode mode) => mode switch
    {
        Mode.Toggle { Wire: true } t => ($"Wire AgentBar into {t.Name}",
            $"This is what AgentBar will add to {t.Name}'s settings, keeping each file as it was beside it first. "
            + $"New {t.Name} sessions show up from then on."),
        Mode.Toggle t => ($"Leave {t.Name} alone",
            $"This is what AgentBar will take out of {t.Name}'s settings — only its own entries — keeping each file "
            + "as it was beside it first. It stays off on every launch until you switch it back. Sessions already "
            + "running keep their hooks until they end, and anything they ask is still answered."),
        _ => ("What AgentBar changed in your agents' settings",
            $"Before AgentBar writes into a settings file it keeps the file as it was, beside it, as "
            + $"settings.json{ConfigBackup.Marker}<date and time>. The last {ConfigBackup.Keep} copies of each stay; "
            + "a launch that changes nothing writes nothing and keeps nothing."),
    };

    /// What the sheet says when there is no diff to show.
    public static string EmptyText(Mode mode) => mode switch
    {
        Mode.Toggle { Wire: true } t => $"Nothing in {t.Name}'s settings changes — AgentBar's hooks are already there.",
        Mode.Toggle t => $"Nothing to take out — none of AgentBar's hooks are in {t.Name}'s settings. Turning it off keeps it that way.",
        _ => "AgentBar has not changed any of your agents' settings since it started keeping this record, "
             + "and a re-install would change nothing.",
    };

    /// The buttons along the bottom: `All` shows Done (and Write it now while anything
    /// is pending); `Toggle` shows Cancel and Apply ("Wire it" / "Turn off").
    public static string ApplyTitle(Mode.Toggle t, bool busy = false) =>
        busy ? (t.Wire ? "Wiring…" : "Turning off…") : (t.Wire ? "Wire it" : "Turn off");

    public static bool ShowsWriteNow(Mode mode, IEnumerable<Entry> entries) =>
        mode is Mode.All && entries.Any(e => e.Pending);

    /// How a `diff -u` line is coloured, the way every terminal colours it.
    public enum DiffTone { Header, Hunk, Added, Removed, Note, Context }

    public static DiffTone Tone(string line)
    {
        if (line.StartsWith("+++", StringComparison.Ordinal) || line.StartsWith("---", StringComparison.Ordinal)) return DiffTone.Header;
        if (line.StartsWith("@@", StringComparison.Ordinal)) return DiffTone.Hunk;
        if (line.StartsWith('+')) return DiffTone.Added;
        if (line.StartsWith('-')) return DiffTone.Removed;
        if (line.StartsWith('\\') || line.StartsWith('⋯')) return DiffTone.Note;
        return DiffTone.Context;
    }
}

/// What Settings ▸ Diagnostics shows (`DiagnosticsView`): only what needs attention.
/// Twenty-five green rows is a wall to read through for the one line that matters, and
/// a status app that fills a window with reassurance is doing the opposite of staying out
/// of the way. When everything passes it says so in one line; the copied report always
/// carries every check, because that is the thing someone else has to read.
public static class DiagnosticsText
{
    /// More than this and the window runs off the bottom of the screen. The rest are in
    /// the report, which is where a long list belongs anyway.
    public const int MaxRows = 4;

    public sealed record Summary(string Text, bool Broken, IReadOnlyList<Diagnostics.Check> Shown, string? More);

    public static Summary Summarise(IReadOnlyList<Diagnostics.Check> found)
    {
        var failed = found.Where(c => c.Status == Diagnostics.Status.Fail).ToList();
        var warned = found.Where(c => c.Status == Diagnostics.Status.Warn).ToList();
        var attention = failed.Concat(warned).ToList();
        string text;
        if (attention.Count == 0)
        {
            text = $"{found.Count} checks, nothing wrong.";
        }
        else
        {
            var parts = new List<string>();
            if (failed.Count > 0) parts.Add($"{failed.Count} broken");
            if (warned.Count > 0) parts.Add($"{warned.Count} worth a look");
            text = string.Join(" · ", parts);
        }
        var more = attention.Count > MaxRows
            ? $"…and {attention.Count - MaxRows} more — they are all in the copied report."
            : null;
        return new Summary(text, failed.Count > 0, attention.Take(MaxRows).ToList(), more);
    }

    public const string CopyTip = "Copy every check, passing ones included — this is what to paste into an issue.";
    public const string TestTip = "Raises a real approval through the real hook. Answer it like any other.";
    public const string TestWaiting = "A card should be waiting for you on the island or in the tray. Answer it.";
    public const string Footnote = "Why an agent isn't showing up: hooks wired, the node they point at still there, "
        + "folders writable. Settings ▸ Agents switches each one on or off.";
}
