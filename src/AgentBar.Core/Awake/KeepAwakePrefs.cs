using System.Text.Json.Nodes;

namespace AgentBar.Core.Awake;

/// Keep PC Awake's preferences, owned here because the island's cup, the shared menu and
/// the Settings pages all read them. The store is passed in so a test can use a file of
/// its own instead of the person's settings.
public static class KeepAwakePrefs
{
    /// The battery pause's choices, as the popup lists them: 100 is "always"
    /// (`KeepAwakePolicy.AnyBattery`), the rest are "below N %".
    public static readonly int[] FloorChoices = { KeepAwakePolicy.AnyBattery, 50, 30, 20, 10 };
    /// "Lock the screen when you leave": after this many minutes.
    public static readonly int[] LockChoices = { 2, 5, 10, 15, 30 };

    private static class Key
    {
        public const string LastChoice = "keepAwakeLastChoice";
        public const string UntilMinutes = "keepAwakeUntilTime";
        public const string Display = "keepAwakeDisplay";
        public const string BatteryGuard = "keepAwakeBatteryGuard";
        public const string BatteryFloor = "keepAwakeBatteryFloor";
        public const string Nudge = "keepAwakeNudge";
        public const string Lid = "keepAwakeLid";
        public const string Mode = "keepAwakeMode";
        public const string Since = "keepAwakeSince";
        public const string Keyboard = "keepAwakeKeyboardDark";
        public const string LowPower = "keepAwakePauseLowPower";
        public const string Lock = "keepAwakeLockWhenAway";
        public const string LockMinutes = "keepAwakeLockMinutes";
        public const string SleepWhenDone = "keepAwakeSleepWhenDone";
        public const string Shortcut = "keepAwakeShortcut";
        public const string TriggerAgents = "keepAwakeTriggerAgents";
        public const string TriggerCharger = "keepAwakeTriggerCharger";
        public const string TriggerDisplay = "keepAwakeTriggerDisplay";
        public const string TriggerApps = "keepAwakeTriggerApps";
        public const string TriggerAsking = "keepAwakeTriggerAsking";
    }

    private static AwakePrefsStore S(AwakePrefsStore? d) => d ?? AwakePrefsStore.Standard;

    /// What one click on the cup starts. "While agents work" until something else is
    /// picked: it is the one only AgentBar can offer.
    public static KeepAwakeChoice LastChoice(AwakePrefsStore? d = null) =>
        KeepAwakeChoices.FromRaw(S(d).String(Key.LastChoice)) ?? KeepAwakeChoice.WhileAgentsWork;
    public static void SetLastChoice(KeepAwakeChoice c, AwakePrefsStore? d = null) => S(d).Set(Key.LastChoice, c.RawValue());

    /// "Until 18:00", as minutes past midnight.
    public static int UntilMinutes(AwakePrefsStore? d = null) =>
        S(d).Int(Key.UntilMinutes) is { } m ? Math.Clamp(m, 0, 1439) : 18 * 60;
    public static void SetUntilMinutes(int m, AwakePrefsStore? d = null) => S(d).Set(Key.UntilMinutes, Math.Clamp(m, 0, 1439));

    public static KeepAwakeSettings Settings(AwakePrefsStore? d = null)
    {
        var s = S(d);
        var floor = s.Int(Key.BatteryFloor) ?? 0;
        return new KeepAwakeSettings
        {
            KeepDisplayOn = s.Bool(Key.Display) ?? false,
            // On unless switched off: running a laptop flat is the one way this feature
            // could cost someone their work.
            BatteryGuard = s.Bool(Key.BatteryGuard) ?? true,
            BatteryFloor = FloorChoices.Contains(floor) ? floor : 20,
            Nudge = s.Bool(Key.Nudge) ?? false,
            PauseInLowPower = s.Bool(Key.LowPower) ?? true,
            // Off until switched on. It was on by default in macOS 1.51–1.54, and a person
            // who had asked for the screen to stay on watched it go dark ten minutes
            // later, with no way to tell the agents were still working: a screen that
            // locks itself is something to choose, not to discover.
            LockWhenAway = s.Bool(Key.Lock) ?? false,
            LockAfter = LockMinutes(d) * 60,
            SleepWhenDone = s.Bool(Key.SleepWhenDone) ?? false,
        };
    }

    public static int LockMinutes(AwakePrefsStore? d = null) =>
        S(d).Int(Key.LockMinutes) is { } m && LockChoices.Contains(m) ? m : 10;
    public static void SetLockMinutes(int m, AwakePrefsStore? d = null) => S(d).Set(Key.LockMinutes, LockChoices.Contains(m) ? m : 10);
    public static void SetLockWhenAway(bool on, AwakePrefsStore? d = null) => S(d).Set(Key.Lock, on);
    public static void SetPauseInLowPower(bool on, AwakePrefsStore? d = null) => S(d).Set(Key.LowPower, on);
    public static void SetSleepWhenDone(bool on, AwakePrefsStore? d = null) => S(d).Set(Key.SleepWhenDone, on);

    /// The global shortcut for the cup. Off until switched on: a chord claimed
    /// system-wide by an app you did not ask to claim it is a chord stolen.
    public static bool Shortcut(AwakePrefsStore? d = null) => S(d).Bool(Key.Shortcut) ?? false;
    public static void SetShortcut(bool on, AwakePrefsStore? d = null) => S(d).Set(Key.Shortcut, on);

    /// "Start by itself". All off until the person switches one on.
    public static KeepAwakeTriggerSettings Triggers(AwakePrefsStore? d = null)
    {
        var s = S(d);
        return new KeepAwakeTriggerSettings
        {
            Agents = s.Bool(Key.TriggerAgents) ?? false,
            Charger = s.Bool(Key.TriggerCharger) ?? false,
            Display = s.Bool(Key.TriggerDisplay) ?? false,
            Apps = s.Strings(Key.TriggerApps) ?? Array.Empty<string>(),
            Asking = s.Bool(Key.TriggerAsking) ?? false,
        };
    }

    public static void SetTriggers(KeepAwakeTriggerSettings t, AwakePrefsStore? d = null)
    {
        var s = S(d);
        s.Set(Key.TriggerAgents, t.Agents);
        s.Set(Key.TriggerCharger, t.Charger);
        s.Set(Key.TriggerDisplay, t.Display);
        s.Set(Key.TriggerAsking, t.Asking);
        // One entry per app: the same .exe picked twice, in any letter case, is one app.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        s.Set(Key.TriggerApps, t.Apps.Where(a => seen.Add(a)).ToList());
    }

    public static void SetKeepDisplayOn(bool on, AwakePrefsStore? d = null) => S(d).Set(Key.Display, on);
    public static void SetBatteryGuard(bool on, AwakePrefsStore? d = null) => S(d).Set(Key.BatteryGuard, on);
    public static void SetBatteryFloor(int p, AwakePrefsStore? d = null) => S(d).Set(Key.BatteryFloor, FloorChoices.Contains(p) ? p : 20);
    public static void SetNudge(bool on, AwakePrefsStore? d = null) => S(d).Set(Key.Nudge, on);

    /// Also awake with the lid closed. Off unless switched on; each start may ask for
    /// elevation (`LidSleep`).
    public static bool Lid(AwakePrefsStore? d = null) => S(d).Bool(Key.Lid) ?? false;
    public static void SetLid(bool on, AwakePrefsStore? d = null) => S(d).Set(Key.Lid, on);

    /// The keyboard's light goes off while you are away (`KeyboardLight`). On unless
    /// switched off. Windows has no general keyboard-backlight API, so the setting is
    /// kept but nothing reads it there (a platform gap).
    public static bool KeyboardDark(AwakePrefsStore? d = null) => S(d).Bool(Key.Keyboard) ?? true;
    public static void SetKeyboardDark(bool on, AwakePrefsStore? d = null) => S(d).Set(Key.Keyboard, on);

    /// The live mode, kept so a relaunch — an automatic update, say — does not quietly
    /// drop "for 2 hours" halfway through. null is off.
    public static KeepAwakeMode? Mode(AwakePrefsStore? d = null)
    {
        if (S(d).Object(Key.Mode) is not { } o) return null;
        var kind = o["kind"] is JsonValue k && k.TryGetValue(out string? s) ? s : null;
        switch (kind)
        {
            case "whileAgentsWork": return KeepAwakeMode.WhileAgentsWork;
            case "indefinite": return KeepAwakeMode.Indefinite;
            case "until":
                return o["end"] is JsonValue e && e.TryGetValue(out double end) && double.IsFinite(end)
                    ? KeepAwakeMode.Until(KeepAwakePolicy.FromUnixSeconds(end)) : null;
            default: return null;
        }
    }

    public static void SetMode(KeepAwakeMode? m, AwakePrefsStore? d = null)
    {
        var s = S(d);
        if (m is { } mode)
        {
            var o = new JsonObject
            {
                ["kind"] = mode.Kind switch
                {
                    KeepAwakeModeKind.WhileAgentsWork => "whileAgentsWork",
                    KeepAwakeModeKind.Until => "until",
                    _ => "indefinite",
                },
            };
            if (mode.IsUntil) o["end"] = mode.End.ToUnixSeconds();
            s.Set(Key.Mode, o);
        }
        else
        {
            s.Remove(Key.Mode);
            s.Remove(Key.Since);
        }
    }

    /// When the live mode was clicked on, kept with it so the countdown's bar and "On for
    /// 1:02:03" survive a relaunch too.
    public static DateTimeOffset? Since(AwakePrefsStore? d = null) =>
        S(d).Double(Key.Since) is { } s ? KeepAwakePolicy.FromUnixSeconds(s) : null;
    public static void SetSince(DateTimeOffset? date, AwakePrefsStore? d = null)
    {
        if (date is { } v) S(d).Set(Key.Since, v.ToUnixSeconds()); else S(d).Remove(Key.Since);
    }
}
