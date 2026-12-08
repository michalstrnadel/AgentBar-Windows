namespace AgentBar.Core.Awake;

/// How long the human has kept their hands off this PC. Several things ask: the notifier,
/// which only calls a day quiet once nobody is watching; the island, which steps aside
/// while nobody is there to see it; the updater, which installs while you are away; and
/// the presence nudge. One measurement, so they can never disagree about whether the
/// user is away.
///
/// The arithmetic lives here; the system clock (`GetLastInputInfo`) is read by
/// `AgentBar.Awake.InputIdleClock`, which passes it in.
public static class InputIdle
{
    /// When AgentBar last nudged the pointer itself (`PresenceNudge`), and how idle the
    /// human was at that moment. The system's idle clock cannot tell our injected event
    /// from a real one, so without this a nudge would make AgentBar believe the person
    /// never leaves: the island would never hide while away, no quiet banner would fire,
    /// and an update would never install.
    private static (DateTimeOffset At, double IdleBefore)? lastNudge;
    private static readonly object gate = new();

    public static void NoteNudge(double idleBefore, DateTimeOffset? at = null)
    {
        lock (gate) lastNudge = (at ?? DateTimeOffset.Now, idleBefore);
    }

    /// Seconds since the human last touched a keyboard, mouse or touchpad, given the
    /// system's idle seconds now.
    public static double Seconds(double systemSeconds, DateTimeOffset? now = null)
    {
        (DateTimeOffset, double)? nudge;
        lock (gate) nudge = lastNudge;
        return HumanIdle(systemSeconds, nudge, now ?? DateTimeOffset.Now);
    }

    /// The human's idle time, given the system's and our last nudge. If nothing has
    /// happened since the nudge (the system clock is at least as old as it), the last
    /// event was ours: the person has been away for as long as they had been before it,
    /// plus the time since. A real event after the nudge resets the system clock below
    /// that, and the system is right again.
    public static double HumanIdle(double system, (DateTimeOffset At, double IdleBefore)? nudge, DateTimeOffset now)
    {
        if (nudge is not { } n) return system;
        var sinceNudge = (now - n.At).TotalSeconds;
        if (sinceNudge < 0 || system < sinceNudge - 1) return system;
        return n.IdleBefore + sinceNudge;
    }
}

/// When the presence nudge fires, from plain values (`AgentBar.Awake.PresenceNudge`
/// does the firing).
public static class PresenceNudgePolicy
{
    public const double Interval = 60;
    /// Teams goes Away at five minutes; four leaves a minute to spare.
    public const double Threshold = 4 * 60;

    /// Whether a tick should nudge. The system clock, not the human one: it is the
    /// system clock the chat app reads, and the last nudge already reset it. `trusted`
    /// is the permission to inject input — always granted on Windows, where `SendInput`
    /// needs none (macOS asks for Accessibility).
    public static bool ShouldNudge(double systemIdle, bool trusted) => trusted && systemIdle >= Threshold;
}

/// When the keyboard's backlight goes dark while Keep Awake holds the computer up, from
/// plain values.
///
/// A Mac kept awake with its screen on keeps its keyboard lit too, all night, and the
/// presence nudge relights it every four minutes even where macOS would have dimmed it.
/// So: dark half a minute after the person's last input, lit again at their next one.
/// The idle clock is the human one (`InputIdle.Seconds`), so our own nudge never counts
/// as somebody coming back.
///
/// Ported for parity and kept tested, but on Windows nothing applies it: there is no
/// general keyboard-backlight API (each vendor ships its own driver and tool), so
/// `AgentBar.Awake.KeyboardLight` reports no keyboard to look after.
public static class KeyboardLightPolicy
{
    /// No input for this long and the light goes off.
    public const double AwayAfter = 30;
    /// Input this recent and it comes back.
    public const double BackWithin = 1;

    public static bool ShouldBeDark(bool active, double humanIdle, bool dark)
    {
        if (!active) return false;
        return dark ? humanIdle >= BackWithin : humanIdle >= AwayAfter;
    }
}

/// The battery, read from `GetSystemPowerStatus`'s raw bytes. Split out so the
/// arithmetic is testable without a battery. A PC without one reads null, so a battery
/// guard never trips on a desktop.
public static class PowerSourceReading
{
    /// SYSTEM_POWER_STATUS.BatteryFlag: no system battery.
    public const byte NoBattery = 128;
    /// "Unknown status" for every byte field.
    public const byte Unknown = 255;

    public static BatteryReading? From(byte acLineStatus, byte batteryFlag, byte lifePercent)
    {
        if (batteryFlag == Unknown || (batteryFlag & NoBattery) != 0) return null;
        if (lifePercent > 100) return null;
        // 0 is offline; 1 online; 255 unknown, read as plugged in so nothing pauses on a guess.
        return new BatteryReading(acLineStatus == 0, lifePercent);
    }

    /// SYSTEM_POWER_STATUS.SystemStatusFlag: 1 while Battery Saver (Energy Saver) is on —
    /// Windows' Low Power Mode.
    public static bool BatterySaverOn(byte systemStatusFlag) => systemStatusFlag == 1;
}
