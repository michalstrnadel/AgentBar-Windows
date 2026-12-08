using System.Globalization;
using AgentBar.Core.Games;

namespace AgentBar.Core.Extras;

/// The updater's preferences and bookkeeping (macOS `UserDefaults` keys of the same
/// names), over whatever store the host passes — the app's `settings.json`, or a
/// `MemoryPrefs` in a test. `IPrefsStore` has no remove and no dates: an empty string
/// reads as absent, and a time is stored as a round-trip ISO 8601 string.
public static class UpdatePrefs
{
    /// Settings ▸ General ▸ Install updates automatically. On unless switched off.
    public const string AutoUpdateKey = "autoUpdate";
    /// When an automatic download or verification last failed; gates the daily retry.
    public const string LastFailureKey = "autoUpdateLastFailure";
    /// The staging directory of a downloaded, verified update waiting for a quiet moment.
    public const string StagedPathKey = "updateStagedPath";
    public const string StagedVersionKey = "updateStagedVersion";
    /// The SHA-256 the release listed for the staged download, checked again before the swap.
    public const string StagedSha256Key = "updateStagedSha256";
    /// The version the last install was swapping in; read once at the next launch.
    public const string AttemptKey = "updateInstallAttempt";
    /// When the last automatic or manual check went out (wall clock).
    public const string LastCheckKey = "updateLastCheck";

    public static bool AutoUpdate(IPrefsStore d) => d.GetBool(AutoUpdateKey) ?? true;
    public static void SetAutoUpdate(IPrefsStore d, bool on) => d.SetBool(AutoUpdateKey, on);

    public static string? Text(IPrefsStore d, string key) => d.GetString(key) is { Length: > 0 } s ? s : null;
    public static void SetText(IPrefsStore d, string key, string? value) => d.SetString(key, value ?? "");
    public static void Remove(IPrefsStore d, string key) => d.SetString(key, "");

    public static DateTimeOffset? Time(IPrefsStore d, string key) =>
        Text(d, key) is { } s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t)
            ? t : null;
    public static void SetTime(IPrefsStore d, string key, DateTimeOffset t) =>
        d.SetString(key, t.ToString("o", CultureInfo.InvariantCulture));
}
