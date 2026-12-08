using AgentBar.Core.Games;

namespace AgentBar.Core.Surfaces;

/// Whether the island's pill is on screen at all — the one question `IslandController`
/// asks before it lays anything out, kept apart from it so the answer can be read (and
/// tested) without a window, a monitor or a pointer.
///
/// The pill is the app's presence, so the default answer is yes, and every way to say no
/// is a switch the user turned on: nothing running, or nobody at the keyboard. Two things
/// outrank both switches. Something waiting on the user keeps the pill up — a request is
/// the one thing the pill exists to say (it still never *opens* by itself; that stays the
/// pointer's job). And the user's own hand: a pointer that arrived at the top edge
/// summons the pill back even when both switches say it should be gone, which is what
/// makes hiding safe at all.
public static class IslandVisibility
{
    public sealed record Inputs
    {
        public Presentation Presentation { get; init; } = Presentation.Both;
        public bool HasSessions { get; init; }
        /// A pending approval, question or plan — anything the pill would say
        /// "approve?" or "answer?" for.
        public bool HasRequests { get; init; }
        /// The panel is open, held open, or has a note being typed into it. An open
        /// panel never vanishes from under the pointer that opened it.
        public bool Open { get; init; }
        /// "✓ Allowed" is still being echoed. It finishes before any exit.
        public bool Flashing { get; init; }
        /// A fresh arrival in the hover zone summoned the pill, and the grace after the
        /// pointer left has not run out yet.
        public bool Peeking { get; init; }
        public bool HideWhenEmpty { get; init; }
        public bool HideWhenAway { get; init; }
        /// Seconds since the last keyboard or mouse input (`InputIdle`).
        public double IdleSeconds { get; init; }
        public double AwayAfter { get; init; } = IslandVisibility.AwayAfter;
    }

    /// Three minutes. Long enough that reading a long diff, or watching an agent type,
    /// does not count as having left, and short enough that stepping out for a coffee
    /// does. Deliberately longer than the notifier's two-minute settle: a pill that
    /// vanishes while the user is still reading it looks like a bug.
    public const double AwayAfter = 180;

    /// Whether the user counts as away, given the switch and the idle time.
    public static bool Away(bool hideWhenAway, double idleSeconds, double awayAfter = AwayAfter)
        => hideWhenAway && idleSeconds >= awayAfter;

    public static bool Shows(Inputs i)
    {
        if (!i.Presentation.ShowsIsland()) return false;
        // What the user is doing with it right now, or what is waiting on them.
        if (i.Open || i.Flashing || i.HasRequests || i.Peeking) return true;
        if (Away(i.HideWhenAway, i.IdleSeconds, i.AwayAfter)) return false;
        return !(i.HideWhenEmpty && !i.HasSessions);
    }

    /// Both switches, off by default and owned here rather than as string literals,
    /// because Settings and the controller both read them.
    ///
    /// Hide-when-empty is honoured in every mode that shows the island, island-only
    /// included: the peek brings the pill back — push the pointer to the top edge, the
    /// pill comes back and opens like it always does, and the footer's ⋯ is where it
    /// always was. Hide-when-away is opt-in for the reason the threshold is long: a
    /// status display is most often read by someone who is *not* touching anything.
    public static class Prefs
    {
        public const string HideWhenEmptyKey = "hideIslandWhenEmpty";
        public const string HideWhenAwayKey = "hideIslandWhenAway";
        public const string MigratedKey = "hideIslandWhenEmptyMigrated";

        public static bool HideWhenEmpty(IPrefsStore d) => d.GetBool(HideWhenEmptyKey) ?? false;
        public static void SetHideWhenEmpty(IPrefsStore d, bool v) => d.SetBool(HideWhenEmptyKey, v);
        public static bool HideWhenAway(IPrefsStore d) => d.GetBool(HideWhenAwayKey) ?? false;
        public static void SetHideWhenAway(IPrefsStore d, bool v) => d.SetBool(HideWhenAwayKey, v);

        /// Hide-when-empty was on screen in every mode but once only worked in `Both`
        /// (macOS before 1.40), so someone in island-only mode could have ticked it,
        /// watched nothing happen, and forgotten it. Honouring that tick would take their
        /// only surface away. So in island-only mode it is cleared once, and from then on
        /// means what it says. In `Both` it already worked and is left alone; in
        /// tray-only the island is not up, and the question waits until it is. Settings
        /// imported from a Mac carry the same history, so the Windows port keeps the rule.
        public static void Migrate(Presentation presentation, IPrefsStore d)
        {
            if (!presentation.ShowsIsland() || (d.GetBool(MigratedKey) ?? false)) return;
            d.SetBool(MigratedKey, true);
            if (presentation == Presentation.Island) d.SetBool(HideWhenEmptyKey, false);
        }
    }
}

/// Which display the island lives on.
///
/// The default is to follow the pointer, which is right for one display and for people
/// who move between them. On a fixed multi-display desk it is the wrong answer: the
/// island jumps to whichever screen the mouse wandered onto, and a status surface that
/// moves is a status surface you have to look for. So the choice can be pinned to one
/// display instead (`DisplayPicker`).
public static class IslandScreen
{
    public abstract record Choice
    {
        public sealed record FollowsPointer : Choice;
        /// A display's stable id — its monitor device path, which survives reboots and
        /// replugs (the GDI device name `\\.\DISPLAY2` is handed out per session).
        public sealed record Pinned(string Id) : Choice;

        public static readonly Choice Pointer = new FollowsPointer();
    }

    public const string Key = "islandScreen";

    public static Choice Read(IPrefsStore d)
    {
        var raw = d.GetString(Key);
        // "pointer" is what older macOS builds wrote; garbage degrades to the default
        // rather than pinning to a display that cannot exist.
        if (string.IsNullOrEmpty(raw) || raw == "pointer") return Choice.Pointer;
        return new Choice.Pinned(raw);
    }

    /// True when it changed. Clearing means clearing: a leftover value would re-pin on
    /// next launch.
    public static bool Write(IPrefsStore d, Choice value)
    {
        if (Read(d) == value) return false;
        d.SetString(Key, value is Choice.Pinned p ? p.Id : "");
        return true;
    }

    /// The screen the island belongs on, or the pointer's when there is none pinned.
    /// A pinned display that is not connected falls back to the pointer rather than to
    /// nothing: unplugging a monitor must not make AgentBar invisible, and the preference
    /// is kept so it takes effect again on replug.
    public static TScreen? Resolve<TScreen>(Choice choice, IEnumerable<TScreen> screens, Func<TScreen, string?> idOf,
                                            Func<TScreen?> underPointer) where TScreen : class
    {
        if (choice is Choice.Pinned p && screens.FirstOrDefault(s => idOf(s) == p.Id) is { } match) return match;
        return underPointer();
    }

    /// The picker says the pinned display is missing rather than silently showing
    /// "follow the pointer" as if nothing was set.
    public static bool PinnedDisplayMissing(Choice choice, IEnumerable<string?> connectedIds)
        => choice is Choice.Pinned p && !connectedIds.Contains(p.Id);
}

/// The "which display" row's fit. Rendering needs real hardware, but the geometry that
/// decides whether every tile lands on screen does not.
public static class DisplayPickerLayout
{
    public const double TileHeight = 62;
    public const double Spacing = 10;
    /// Wide enough for a short display name on one line. Fixed, never scaled down:
    /// tiles that shrink to fit a crowded desk get illegible exactly where the picker
    /// matters most, so the row wraps instead.
    public const double TileWidth = 104;

    /// How many tiles fit on one line at full size — the rest wrap to the next.
    public static int TilesPerRow(double available) => Math.Max(1, (int)((available + Spacing) / (TileWidth + Spacing)));

    /// Width a line of `tiles` occupies.
    public static double LineWidth(int tiles)
    {
        var n = Math.Max(1, tiles);
        return TileWidth * n + Spacing * (n - 1);
    }

    /// Lines of tiles, `perRow` at a time.
    public static IReadOnlyList<IReadOnlyList<T>> Lines<T>(IReadOnlyList<T> tiles, double available)
    {
        var per = TilesPerRow(available);
        var lines = new List<IReadOnlyList<T>>();
        for (var i = 0; i < tiles.Count; i += per) lines.Add(tiles.Skip(i).Take(per).ToList());
        return lines;
    }

    /// A short label for a tile; the full name goes in the tooltip.
    public static string ShortName(string name, int max = 14) =>
        name.Length <= max ? name : name[..(max - 1)].TrimEnd() + "…";
}
