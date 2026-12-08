using AgentBar.Core.Games;
using AgentBar.Core.Surfaces;

namespace AgentBar.Core.Extras;

/// Every preference the extras read, in one place, so the Settings pages (written
/// elsewhere) and these units agree on the names. All live in `settings.json`
/// (`SurfacePrefs.Shared` in the app) and every switch here is **off by default**: a
/// toast, a sound, a global key or a look at the Screenshots folder is something the
/// person chooses, never something they discover after an update (rule 2).
///
/// The phone relay's and the updater's keys are their own (`PhoneRelayPrefs`,
/// `UpdatePrefs`) and are listed in `AllKeys` so nothing is missed in reconciliation.
public sealed record ExtrasPrefs(
    bool NotifyApprovals,
    bool NotifyFailures,
    bool NotifyQuiet,
    bool NotifyCollisions,
    bool NotifyQuietDebug,
    bool SoundsEnabled,
    double SoundVolume,
    bool QuietWhenLooking,
    bool LauncherShortcut,
    bool ScreenshotShelf)
{
    public static class Keys
    {
        /// A permission request or a question wants an answer (toast with Allow/Deny).
        public const string NotifyApprovals = "notifyApprovals";
        /// A turn ended in `error`.
        public const string NotifyFailures = "notifyFailures";
        /// Everything stopped while you were away ("All quiet").
        public const string NotifyQuiet = "notifyQuiet";
        /// Two sessions began editing one file while you were away.
        public const string NotifyCollisions = "notifyCollisions";
        /// Debug only, set by hand: quiet after 10 s, at the keyboard too.
        public const string NotifyQuietDebug = "notifyQuietDebug";
        public const string SoundsEnabled = "soundsEnabled";
        /// 0…100. An integer percent here (macOS stores a 0…1 double under
        /// `soundVolume`), because the settings store has no doubles.
        public const string SoundVolumePercent = "soundVolumePercent";
        /// A cue or toast for the session already in front of you is left out. On
        /// unless switched off — it only ever removes noise.
        public const string QuietWhenLooking = "quietWhenLooking";
        /// The launcher's global shortcut (`ShortcutPrefs.LauncherKey`).
        public const string LauncherShortcut = ShortcutPrefs.LauncherKey;
        public const string ScreenshotShelf = "screenshotShelf";
    }

    /// Every key the extras read, theirs and the phone relay's and updater's.
    public static IReadOnlyList<string> AllKeys => new[]
    {
        Keys.NotifyApprovals, Keys.NotifyFailures, Keys.NotifyQuiet, Keys.NotifyCollisions, Keys.NotifyQuietDebug,
        Keys.SoundsEnabled, Keys.SoundVolumePercent, Keys.QuietWhenLooking, Keys.LauncherShortcut, Keys.ScreenshotShelf,
    }.Concat(ExtraKeys).ToList();

    /// Keys owned by the phone relay and the updater, registered by those units.
    public static IEnumerable<string> ExtraKeys => PhoneAndUpdateKeys.All;

    public bool AnyNotification => NotifyApprovals || NotifyFailures || NotifyQuiet || NotifyCollisions;

    public static ExtrasPrefs Read(IPrefsStore d) => new(
        NotifyApprovals: d.GetBool(Keys.NotifyApprovals) ?? false,
        NotifyFailures: d.GetBool(Keys.NotifyFailures) ?? false,
        NotifyQuiet: d.GetBool(Keys.NotifyQuiet) ?? false,
        NotifyCollisions: d.GetBool(Keys.NotifyCollisions) ?? false,
        NotifyQuietDebug: d.GetBool(Keys.NotifyQuietDebug) ?? false,
        SoundsEnabled: d.GetBool(Keys.SoundsEnabled) ?? false,
        SoundVolume: Math.Clamp(d.GetInt(Keys.SoundVolumePercent) ?? 50, 0, 100) / 100.0,
        QuietWhenLooking: d.GetBool(Keys.QuietWhenLooking) ?? true,
        LauncherShortcut: d.GetBool(Keys.LauncherShortcut) ?? false,
        ScreenshotShelf: d.GetBool(Keys.ScreenshotShelf) ?? false);

    public static void SetSoundVolume(IPrefsStore d, double volume) =>
        d.SetInt(Keys.SoundVolumePercent, (int)Math.Round(Math.Clamp(volume, 0, 1) * 100));
}

/// The phone relay's and the updater's keys, as those units define them.
internal static class PhoneAndUpdateKeys
{
    public static IEnumerable<string> All => new[]
    {
        PhoneRelayPrefs.EnabledKey, PhoneRelayPrefs.ServerKey, PhoneRelayPrefs.TopicKey,
        PhoneRelayPrefs.WhenKey, PhoneRelayPrefs.DetailKey,
        UpdatePrefs.AutoUpdateKey, UpdatePrefs.LastFailureKey, UpdatePrefs.StagedPathKey, UpdatePrefs.StagedVersionKey,
        UpdatePrefs.StagedSha256Key, UpdatePrefs.AttemptKey, UpdatePrefs.LastCheckKey,
    };
}
