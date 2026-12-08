using AgentBar.Core.Games;

namespace AgentBar.Core.Surfaces;

/// Which surface AgentBar shows itself on. Picked in the welcome window on first
/// launch, changeable there afterwards, persisted across launches.
///
/// On Windows "menu bar" is the notification-area (tray) icon, and the island is a
/// pill flush with the top edge of the chosen monitor — there is no notch to hang
/// it from.
public enum Presentation { MenuBar, Island, Both }

public static class Presentations
{
    /// The tray until the user says otherwise: it is the surface every Windows user
    /// already understands, and the island is the one that needs explaining.
    public const Presentation Fallback = Presentation.MenuBar;
    public const string Key = "presentationMode";

    public static readonly IReadOnlyList<Presentation> All = new[] { Presentation.MenuBar, Presentation.Island, Presentation.Both };

    /// The stored spelling, the same as the macOS raw values.
    public static string RawValue(this Presentation p) => p switch
    {
        Presentation.MenuBar => "menuBar",
        Presentation.Island => "island",
        _ => "both",
    };

    public static Presentation? FromRaw(string? raw) => raw switch
    {
        "menuBar" => Presentation.MenuBar,
        "island" => Presentation.Island,
        "both" => Presentation.Both,
        _ => null,
    };

    public static bool ShowsStatusItem(this Presentation p) => p != Presentation.Island;
    public static bool ShowsIsland(this Presentation p) => p != Presentation.MenuBar;

    public static string Title(this Presentation p) => p switch
    {
        Presentation.MenuBar => "Tray icon",
        Presentation.Island => "Island",
        _ => "Both",
    };

    public static string Caption(this Presentation p) => p switch
    {
        Presentation.MenuBar => "An icon in the notification area. Click it for the full menu.",
        Presentation.Island => "A small pill at the top of the screen. Point at the top edge above it to open "
                               + "the sessions and any approval, question or plan waiting on you.",
        _ => "Island for glancing, tray icon for the full menu.",
    };

    /// The stored choice, or the fallback for anything unreadable.
    public static Presentation Current(IPrefsStore d) => FromRaw(d.GetString(Key)) ?? Fallback;

    /// Stores `value`; true when it changed (so the caller can add or drop surfaces live
    /// instead of on the next launch — macOS's `Presentation.onChange`).
    public static bool SetCurrent(IPrefsStore d, Presentation value)
    {
        if (value == Current(d)) return false;
        d.SetString(Key, value.RawValue());
        return true;
    }
}

/// Whether the marks follow the taskbar (monochrome) or wear each agent's own
/// colours. One stored fact, settable from any surface's menu — the tray menu, the
/// island's ⋯ menu, the Appearance window — persisted across launches.
public static class IconColor
{
    public const string Key = "systemColor";

    public static bool System(IPrefsStore d) => d.GetBool(Key) ?? false;

    /// True when it changed: every live surface repaints now, not on the next poll.
    public static bool SetSystem(IPrefsStore d, bool value)
    {
        if (value == System(d)) return false;
        d.SetBool(Key, value);
        return true;
    }
}
