using System.Globalization;
using System.Security.Cryptography;
using AgentBar.Core.Games;
using AgentBar.Core.Home;

namespace AgentBar.Core.Settings;

/// The preferences Settings shows for the units the extras port owns — notifications
/// (`Notifier.Prefs`), sounds (`SoundCenter`), the phone (`PhoneRelay.Prefs`), the
/// updater — defined here so the pages can bind to them before those units land, and
/// spelled with the macOS keys so the two apps read one vocabulary.
///
/// TODO(port/extras): reconcile. The engines read these same keys from the same store
/// (`SurfacePrefs.Shared`, i.e. `settings.json`); if a unit keeps its own accessor, it
/// must use the key and default below, or a switch here stops reaching it.
///
/// Every one is off until the person switches it on, except the two that only make an
/// existing thing quieter (quiet while looking) or keep the app current (auto-update).
public static class ExtrasPrefs
{
    // MARK: Notifications (`Notifier.Prefs`)

    public const string NotifyApprovalsKey = "notifyApprovals";
    public const string NotifyFailuresKey = "notifyFailures";
    public const string NotifyQuietKey = "notifyQuiet";
    /// Two sessions began editing one file while you were away (`Collisions`).
    public const string NotifyCollisionsKey = "notifyCollisions";
    public const string NotifyDoneKey = "notifyDone";
    public const string NotifyMigratedKey = "notifyMigrated18";

    public static bool NotifyApprovals(IPrefsStore d) => d.GetBool(NotifyApprovalsKey) ?? false;
    public static bool NotifyFailures(IPrefsStore d) => d.GetBool(NotifyFailuresKey) ?? false;
    public static bool NotifyQuiet(IPrefsStore d) => d.GetBool(NotifyQuietKey) ?? false;
    public static bool NotifyCollisions(IPrefsStore d) => d.GetBool(NotifyCollisionsKey) ?? false;
    public static bool NotifyAny(IPrefsStore d) =>
        NotifyApprovals(d) || NotifyFailures(d) || NotifyQuiet(d) || NotifyCollisions(d);

    /// `notifyDone` is gone. Someone who ticked it wanted to hear about endings, so they
    /// get both of the switches that replaced it — once, and never again even if they
    /// turn them back off.
    public static void MigrateNotifications(IPrefsStore d)
    {
        if (d.GetBool(NotifyMigratedKey) == true) return;
        d.SetBool(NotifyMigratedKey, true);
        if (d.GetBool(NotifyDoneKey) != true) return;
        d.SetBool(NotifyFailuresKey, true);
        d.SetBool(NotifyQuietKey, true);
    }

    /// Lives in one place because the caption is rebuilt whenever Windows has something
    /// to say about notifications — two copies of it drifted once on macOS.
    public const string NotifyCaption =
        "Only for what wants an answer — nothing is announced just for finishing. "
        + "The summary and a collision wait until you have been away from the keyboard "
        + "for two minutes.";

    // MARK: Sounds (`SoundCenter`)

    public const string SoundsEnabledKey = "soundsEnabled";
    /// 0…1, kept as invariant text: the store holds ints, strings and bools.
    public const string SoundVolumeKey = "soundVolume";
    /// No cue and no banner for a session whose terminal is in front of you (`LookingAt`).
    public const string QuietWhenLookingKey = "quietWhenLooking";

    public static bool SoundsEnabled(IPrefsStore d) => d.GetBool(SoundsEnabledKey) ?? false;

    public static double SoundVolume(IPrefsStore d) =>
        double.TryParse(d.GetString(SoundVolumeKey), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
        && double.IsFinite(v) ? Math.Clamp(v, 0, 1) : 0.5;

    public static void SetSoundVolume(IPrefsStore d, double v) =>
        d.SetString(SoundVolumeKey, Math.Clamp(double.IsFinite(v) ? v : 0.5, 0, 1).ToString("0.###", CultureInfo.InvariantCulture));

    public static bool QuietWhenLooking(IPrefsStore d) => d.GetBool(QuietWhenLookingKey) ?? true;

    /// `%USERPROFILE%\.agentbar\sounds` — a file named permission, question, done or ack
    /// replaces that cue (`SoundPack`).
    public static string SoundsFolder(string? home = null) => AgentBarHome.PathOf("sounds", home);

    // MARK: Updates (`UpdateChecker`)

    public const string AutoUpdateKey = "autoUpdate";
    public static bool AutoUpdate(IPrefsStore d) => d.GetBool(AutoUpdateKey) ?? true;

    // MARK: Phone (`PhoneRelay.Prefs`)

    public const string PhoneEnabledKey = "phoneEnabled";
    public const string PhoneServerKey = "phoneServer";
    public const string PhoneTopicKey = "phoneTopic";
    public const string PhoneWhenKey = "phoneWhen";
    public const string PhoneDetailKey = "phoneDetail";
    public const string DefaultServer = "https://ntfy.sh";

    /// Screen locked, or no keyboard or mouse for two minutes; or always.
    public enum PhoneWhen { Away, Always }
    /// The command goes along (and so Allow can be offered), or agent and project only.
    public enum PhoneDetail { Full, Private }

    public static bool PhoneEnabled(IPrefsStore d) => d.GetBool(PhoneEnabledKey) ?? false;
    public static void SetPhoneEnabled(IPrefsStore d, bool on) => d.SetBool(PhoneEnabledKey, on);

    public static string PhoneServer(IPrefsStore d) =>
        d.GetString(PhoneServerKey) is { Length: > 0 } s ? s : DefaultServer;

    /// Only a server `ServerUrl` accepts is stored; anything else returns false.
    public static bool SetPhoneServer(IPrefsStore d, string raw)
    {
        if (ServerUrl(raw) is null) return false;
        d.SetString(PhoneServerKey, raw);
        return true;
    }

    /// Minted on first read and kept: a topic that changed under a phone already
    /// subscribed to it would stop delivering without saying so.
    public static string PhoneTopic(IPrefsStore d)
    {
        if (d.GetString(PhoneTopicKey) is { } t && ValidTopic(t)) return t;
        var fresh = NewTopic();
        d.SetString(PhoneTopicKey, fresh);
        return fresh;
    }

    public static void RegenerateTopic(IPrefsStore d) => d.SetString(PhoneTopicKey, NewTopic());

    public static PhoneWhen GetPhoneWhen(IPrefsStore d) =>
        d.GetString(PhoneWhenKey) == "always" ? PhoneWhen.Always : PhoneWhen.Away;

    public static void SetPhoneWhen(IPrefsStore d, PhoneWhen w) =>
        d.SetString(PhoneWhenKey, w == PhoneWhen.Always ? "always" : "away");

    public static PhoneDetail GetPhoneDetail(IPrefsStore d) =>
        d.GetString(PhoneDetailKey) == "private" ? PhoneDetail.Private : PhoneDetail.Full;

    public static void SetPhoneDetail(IPrefsStore d, PhoneDetail v) =>
        d.SetString(PhoneDetailKey, v == PhoneDetail.Private ? "private" : "full");

    /// `agentbar-` and 26 characters of base-32: 130 bits, lower case so it reads the
    /// same typed into the ntfy app by hand.
    public static string NewTopic()
    {
        var bytes = RandomNumberGenerator.GetBytes(17);
        return "agentbar-" + Base32(bytes)[..26];
    }

    public static bool ValidTopic(string t) =>
        t.Length is >= 20 and <= 64 && t.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_');

    public static string Base32(byte[] bytes)
    {
        const string alphabet = "abcdefghijklmnopqrstuvwxyz234567";
        var sb = new System.Text.StringBuilder();
        int buffer = 0, bits = 0;
        foreach (var b in bytes)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                sb.Append(alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
            buffer &= (1 << bits) - 1;
        }
        if (bits > 0) sb.Append(alphabet[(buffer << (5 - bits)) & 31]);
        return sb.ToString();
    }

    /// The server as a URL AgentBar will talk to: https anywhere, plain http only to
    /// this machine or a private network — a self-hosted ntfy on the LAN or a tailnet is
    /// a legitimate setup, a cleartext hop across the internet is not.
    public static Uri? ServerUrl(string raw)
    {
        var trimmed = raw.Trim().Trim('/');
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var url)) return null;
        if (url.Host.Length == 0 || url.Query.Length > 0 || url.Fragment.Length > 0 || url.UserInfo.Length > 0) return null;
        return url.Scheme.ToLowerInvariant() switch
        {
            "https" => url,
            "http" => IsPrivateHost(url.Host) ? url : null,
            _ => null,
        };
    }

    public static bool IsPrivateHost(string host)
    {
        var h = host.ToLowerInvariant().Trim('[', ']');
        if (h == "localhost" || h.EndsWith(".local", StringComparison.Ordinal)
            || h.EndsWith(".ts.net", StringComparison.Ordinal) || h == "::1") return true;
        var parts = h.Split('.');
        if (parts.Length != 4) return false;
        var n = new int[4];
        for (var i = 0; i < 4; i++)
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out n[i]) || n[i] > 255) return false;
        return n[0] switch
        {
            10 or 127 => true,
            192 => n[1] == 168,
            172 => n[1] is >= 16 and <= 31,
            100 => n[1] is >= 64 and <= 127,   // CGNAT: Tailscale
            _ => false,
        };
    }

    /// What the ntfy app opens to subscribe (`ntfy://host/topic`), for the QR code or
    /// the copy button on the page. Empty for a server that will not do.
    public static string SubscribeLink(string server, string topic)
    {
        if (ServerUrl(server) is not { } url) return "";
        var port = url.IsDefaultPort ? "" : $":{url.Port}";
        var secure = url.Scheme == "https" ? "" : "?secure=false";
        var path = url.AbsolutePath.TrimEnd('/');
        return $"ntfy://{url.Host}{port}{path}/{topic}{secure}";
    }

    public const string BadServer = "That server address will not do — https, or http on your own network.";
}

/// What the Settings pages ask of the extras port's engines. Null until that port plugs
/// itself in (`SettingsSeams.Extras`): the pages then still show and store every
/// preference, and the buttons that need an engine say it is not there yet.
public interface IExtrasSettings
{
    /// Whether the engines are in this build; false greys out the test buttons.
    bool Available { get; }
    /// The phone's access token is kept (Credential Manager), never in settings.json.
    bool PhoneHasToken { get; }
    bool SetPhoneToken(string? value);
    /// Prefs changed under the relay: push or stop pushing now.
    void PhoneRequestsChanged();
    /// One notification with a single button; `done` gets the sentence to show.
    void PhoneSendTest(Action<string> done);
    /// A sample notification, so "is this reaching me?" has an answer.
    void NotifyPreview();
    /// A banner on screen must not outlive the setting that allowed it.
    void NotifyWithdrawAll();
    /// Why Windows is not showing AgentBar's notifications, when it is not; else null.
    string? NotifyProblem();
    /// Which cues are the person's and which files were passed over (`SoundPack.summary`).
    string SoundPackSummary();
}

public static class SettingsSeams
{
    public static IExtrasSettings Extras { get; set; } = new NoExtras();

    private sealed class NoExtras : IExtrasSettings
    {
        public bool Available => false;
        public bool PhoneHasToken => false;
        public bool SetPhoneToken(string? value) => false;
        public void PhoneRequestsChanged() { }
        public void PhoneSendTest(Action<string> done) => done("Phone approvals are not in this build yet.");
        public void NotifyPreview() { }
        public void NotifyWithdrawAll() { }
        public string? NotifyProblem() => null;
        public string SoundPackSummary() => "";
    }
}
