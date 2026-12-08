using AgentBar.Core.Games;

namespace AgentBar.Core.Extras;

/// Settings ▸ Phone's preferences, over the store the host passes in (`settings.json`
/// in the app, a `MemoryPrefs` in tests). The access token is not here: it is a secret,
/// and lives behind `IPhoneTokenStore` (DPAPI in the app, the Keychain on macOS).
public static class PhoneRelayPrefs
{
    /// Off until switched on in Settings ▸ Phone — no link, rule or agent output may.
    public const string EnabledKey = "phoneEnabled";
    /// The ntfy server; `PhoneRelay.DefaultServer` when unset.
    public const string ServerKey = "phoneServer";
    /// The topic; minted on first read.
    public const string TopicKey = "phoneTopic";
    /// "away" (default) or "always".
    public const string WhenKey = "phoneWhen";
    /// "full" (default) or "private".
    public const string DetailKey = "phoneDetail";

    public static bool Enabled(IPrefsStore d) => d.GetBool(EnabledKey) ?? false;
    public static void SetEnabled(IPrefsStore d, bool on) => d.SetBool(EnabledKey, on);

    public static string Server(IPrefsStore d) => d.GetString(ServerKey) ?? PhoneRelay.DefaultServer;
    public static void SetServer(IPrefsStore d, string server) => d.SetString(ServerKey, server);

    /// Minted on first read and kept: a topic that changed under a phone
    /// already subscribed to it would stop delivering without saying so.
    public static string Topic(IPrefsStore d)
    {
        if (d.GetString(TopicKey) is { } t && PhoneRelay.ValidTopic(t)) return t;
        var fresh = PhoneRelay.NewTopic();
        d.SetString(TopicKey, fresh);
        return fresh;
    }

    public static void RegenerateTopic(IPrefsStore d) => d.SetString(TopicKey, PhoneRelay.NewTopic());

    public static PhoneRelay.When When(IPrefsStore d) => PhoneRelay.WhenFromRaw(d.GetString(WhenKey)) ?? PhoneRelay.When.Away;
    public static void SetWhen(IPrefsStore d, PhoneRelay.When w) => d.SetString(WhenKey, w.Raw());

    public static PhoneRelay.Detail Detail(IPrefsStore d) => PhoneRelay.DetailFromRaw(d.GetString(DetailKey)) ?? PhoneRelay.Detail.Full;
    public static void SetDetail(IPrefsStore d, PhoneRelay.Detail v) => d.SetString(DetailKey, v.Raw());
}

/// The network, as the relay needs it. The app's is `HttpClient`; tests pass a fake.
public interface IPhoneTransport
{
    /// POST `json` to the server's root (ntfy's JSON publish). True on a 2xx.
    Task<bool> Publish(Uri server, string json, string? token);
    /// GET a poll URL. The body on a 2xx, null on anything else.
    Task<string?> Poll(string url, string? token);
}

/// Where the ntfy access token lives (DPAPI on Windows, the Keychain on macOS). Read
/// once and cached by the caller: the poll asks every three seconds.
public interface IPhoneTokenStore
{
    string? Read();
    /// Null or empty removes it. False if it could not be stored.
    bool Write(string? token);
}

/// No token: ntfy.sh with a long random topic needs none.
public sealed class NoPhoneToken : IPhoneTokenStore
{
    public string? Read() => null;
    public bool Write(string? token) => string.IsNullOrEmpty(token);
}
