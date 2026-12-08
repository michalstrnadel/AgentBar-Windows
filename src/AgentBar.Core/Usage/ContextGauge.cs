using AgentBar.Core.Sessions;

namespace AgentBar.Core.Usage;

/// How full a session's context is, as a row says it: nothing at all until it is
/// worth knowing, then `ctx 82%`, amber when compaction is near and red when it is
/// imminent. Only Claude Code reports the figure through the AgentBar mod (`mods.d`),
/// and Codex through its rollout (`CodexRollout`), so a row without it says nothing
/// rather than guessing.
///
/// Pure, colours included (as 0xAARRGGBB; WPF converts), so both surfaces — the
/// island's chip and the tray menu row's suffix — read the same thresholds and cannot
/// disagree about them.
public static class ContextGauge
{
    public enum Level { Hidden, Notice, High, Critical }

    /// Below this the number is noise: every session has some context in use.
    public const int ShowFrom = 70;
    public const int HighFrom = 85;
    public const int CriticalFrom = 95;

    /// A forecast (`ContextTrend`) lifts a quiet figure to amber: a compaction a
    /// couple of turns out is worth a glance even at 76%. It never makes red.
    public static Level LevelOf(int? percent, ContextTrend.Forecast? forecast = null)
    {
        if (percent is not { } p || p < ShowFrom) return Level.Hidden;
        if (p >= CriticalFrom) return Level.Critical;
        if (p >= HighFrom || forecast is not null) return Level.High;
        return Level.Notice;
    }

    /// "ctx 82%", or null when the row should say nothing.
    public static string? Text(int? percent)
    {
        if (percent is not { } p || LevelOf(p) == Level.Hidden) return null;
        return $"ctx {p}%";
    }

    /// The figure with its forecast, for a tooltip: "ctx 84% · compacts in about
    /// 2 turns". Just the figure when there is no forecast.
    public static string? Detail(int? percent, ContextTrend.Forecast? forecast)
    {
        if (Text(percent) is not { } t) return null;
        return forecast is { } f ? $"{t} · {f.Text}" : t;
    }

    /// The words a screen reader (UI Automation's Name) gets for the same fact.
    public static string? Spoken(int? percent, ContextTrend.Forecast? forecast = null)
    {
        if (percent is not { } p || LevelOf(p) == Level.Hidden) return null;
        return $"context {p}% full" + (forecast is { } f ? $", {f.Text}" : "");
    }

    /// White at 85%: the island's quiet chip colour.
    public const uint IslandQuiet = 0xD9FFFFFF;
    /// sRGB (1, 0.45, 0.42).
    public const uint IslandCritical = 0xFFFF736B;

    /// The island's dark surface. `Notice` is the same quiet white the model chip
    /// uses; the other two borrow the state dots' amber and red, so "context is
    /// running out" reads in the same colours as "look at this".
    public static uint IslandTint(Level level) => level switch
    {
        Level.High => CollisionMarker.Amber,
        Level.Critical => IslandCritical,
        _ => IslandQuiet,
    };

    /// macOS's systemOrange / systemRed (light appearance).
    public const uint MenuOrange = 0xFFFF9500;
    public const uint MenuRed = 0xFFFF3B30;

    /// The tray menu's system surface, where the text colour follows the theme: null
    /// means "use the menu's own text colour" (macOS passes a fallback NSColor here).
    public static uint? MenuColor(Level level) => level switch
    {
        Level.High => MenuOrange,
        Level.Critical => MenuRed,
        _ => null,
    };
}
