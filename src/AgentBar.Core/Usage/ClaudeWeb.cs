using System.Text.Json;
using AgentBar.Core.Json;

namespace AgentBar.Core.Usage;

/// Claude's quota read the way claude.ai itself reads it — from a session you
/// sign into once, inside AgentBar.
///
/// Why this exists beside `ClaudeQuota`: that one borrows Claude Code's own
/// login, which is the right thing when the CLI keeps one where AgentBar can read
/// it. On a machine whose sessions run under their own `CLAUDE_CONFIG_DIR` the
/// usual record is empty, and no amount of asking politely reaches the real one.
/// The alternative everyone else reaches for is to open the *browser's* cookie
/// jar — another app's credential store. That means this app reading another
/// app's secrets, so it buys nothing a sign-in does not.
///
/// So: a sign-in. One window, claude.ai's own login page, in a web view of the app's
/// own (WebView2 with an AgentBar-only profile on Windows; that window is the app's,
/// not Core's). When a session cookie appears, the app hands its value to
/// `SaveSession`, which keeps it in AgentBar's own secret store (DPAPI), and
/// **Sign out** empties it again. Nothing is read out of another application, and
/// nothing is written to a plain file.
///
/// The numbers come from the same two calls the site makes:
/// `GET /api/organizations` for the account, then
/// `GET /api/organizations/<uuid>/usage`, whose body has the same shape the
/// OAuth endpoint uses — so `ClaudeQuota.Parse` reads it and there is one
/// parser, not two.
///
/// Read-only and opt-in, as on macOS: nothing here runs unless `ClaudeQuota.Enabled`
/// is on **and** a sign-in the person made has set `Connected`.
public static class ClaudeWeb
{
    public const string Host = "claude.ai";
    public const string CookieName = "sessionKey";
    public const string ConnectedKey = "claudeWebConnected";
    /// The secret-store name the session is kept under.
    public const string SessionSecretName = "AgentBar-claude-web-session";

    /// Set once a sign-in has produced a session cookie. Not a secret and not
    /// the cookie: just whether it is worth asking.
    public static bool Connected
    {
        get => UsagePrefs.Bool(ConnectedKey);
        set => UsagePrefs.SetBool(ConnectedKey, value);
    }

    /// Where the session key lives. Defaults to `ClaudeQuota.Secrets`, the app's DPAPI
    /// store; settable for tests.
    public static IClaudeSecretStore? SecretsOverride { get; set; }
    private static IClaudeSecretStore Secrets => SecretsOverride ?? ClaudeQuota.Secrets;

    /// The HTTP transport for the two calls; null means a fresh cookie-less handler
    /// per call. Tests set it and never reach the network.
    public static Func<HttpMessageHandler>? Handler { get; set; }

    // MARK: - The session

    /// One cookie as a web view reports it.
    public readonly record struct Cookie(string Name, string Domain, string Value, DateTimeOffset? Expires)
    {
        /// The value stays out of `ToString`: a cookie in a log is a session given away.
        public override string ToString() => $"Cookie {{ Name = {Name}, Domain = {Domain} }}";
    }

    /// The claude.ai session among a web view's cookies, if the sign-in left one —
    /// the check the sign-in window's two-second poll makes. An expired cookie is not
    /// a session; web views hand them over anyway.
    public static Cookie? PickSession(IEnumerable<Cookie> cookies, DateTimeOffset? now = null)
    {
        foreach (var c in cookies)
        {
            if (c.Name != CookieName || !c.Domain.EndsWith(Host, StringComparison.Ordinal) || c.Value.Length == 0) continue;
            if (c.Expires is { } expiry && expiry <= (now ?? DateTimeOffset.UtcNow)) return null;
            return c;
        }
        return null;
    }

    /// Kept by the sign-in window once `PickSession` found one: the value goes into the
    /// secret store with its expiry, and `Connected` turns on.
    public static bool SaveSession(Cookie cookie)
    {
        if (cookie.Value.Length == 0) return false;
        var json = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["value"] = cookie.Value,
            ["expires"] = cookie.Expires?.ToUnixTimeSeconds(),
        });
        if (!Secrets.Write(SessionSecretName, json)) return false;
        Connected = true;
        return true;
    }

    /// The claude.ai session key, if a sign-in left one and it has not expired. Asked
    /// of AgentBar's own store, never of another application's files.
    public static string? Session(DateTimeOffset? now = null)
    {
        if (Secrets.Read(SessionSecretName) is not { Length: > 0 } raw) return null;
        using var doc = JsonRead.Parse(System.Text.Encoding.UTF8.GetBytes(raw));
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object) return null;
        var o = doc.RootElement;
        if (JsonRead.AsString(JsonRead.Get(o, "value")) is not { Length: > 0 } value) return null;
        if (JsonRead.AsNumberNotBool(JsonRead.Get(o, "expires")) is { } exp
            && exp < 253_402_300_799
            && DateTimeOffset.FromUnixTimeSeconds((long)exp) <= (now ?? DateTimeOffset.UtcNow)) return null;
        return value;
    }

    /// Empties AgentBar's own record of the sign-in. The one place a sign-in can be
    /// undone, and it undoes all of it: `Connected` first, so a failure halfway
    /// through leaves the app claiming nothing rather than claiming a session it no
    /// longer has, then the key. The app also clears its web view profile's claude.ai
    /// data (cookies, local storage, caches): signing out to sign back in **as
    /// somebody else** is the reason people press this, and a site that still has its
    /// local storage can put you straight back into the account you were leaving.
    public static void SignOut()
    {
        Connected = false;
        Secrets.Write(SessionSecretName, null);
    }

    // MARK: - The two calls the site makes

    /// Each case names a cause the settings line can put in a sentence.
    public abstract record Failure
    {
        private Failure() { }

        public sealed record NoSession : Failure;
        public sealed record Declined(int Code) : Failure;
        public sealed record Unreachable : Failure;
        public sealed record Unexpected(int Code) : Failure;
    }

    /// A snapshot, or why there is none.
    public readonly record struct Result(ClaudeQuota.Snapshot? Snapshot, Failure? Failure);

    /// Account → usage, in that order, because the usage path needs the account's
    /// uuid and nothing local knows it.
    public static async Task<Result> Fetch(DateTimeOffset? now = null)
    {
        if (Session(now) is not { } key) return new(null, new Failure.NoSession());
        var (orgs, why) = await Get("https://" + Host + "/api/organizations", key).ConfigureAwait(false);
        if (why is not null) return new(null, why);
        if (Organization(orgs!) is not { } org) return new(null, new Failure.Unexpected(200));
        var (body, why2) = await Get("https://" + Host + "/api/organizations/" + Uri.EscapeDataString(org.Uuid) + "/usage", key)
            .ConfigureAwait(false);
        if (why2 is not null) return new(null, why2);
        if (ClaudeQuota.Parse(body!, org.Name) is not { } snap) return new(null, new Failure.Unexpected(200));
        return new(snap, null);
    }

    /// Which account the numbers are for. An account can belong to several
    /// organisations; the site shows the first, and a percentage with the wrong
    /// name on it is worse than no name, so the name travels with the number.
    public static (string Uuid, string? Name)? Organization(byte[] data)
    {
        using var doc = JsonRead.Parse(data);
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Array) return null;
        foreach (var entry in doc.RootElement.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object) continue;
            if (JsonRead.AsString(JsonRead.Get(entry, "uuid")) is not { Length: > 0 } uuid) continue;
            return (uuid, JsonRead.AsString(JsonRead.Get(entry, "name")));
        }
        return null;
    }

    public static (string Uuid, string? Name)? Organization(string text) =>
        Organization(System.Text.Encoding.UTF8.GetBytes(text));

    /// One GET with the session cookie set by hand on a cookie-less client: the shared
    /// storage must not acquire a claude.ai session as a side effect of asking.
    private static async Task<(byte[]? Body, Failure? Why)> Get(string url, string key)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return (null, new Failure.Unexpected(0));
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.TryAddWithoutValidation("Cookie", CookieName + "=" + key);
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        using var client = ClaudeQuota.Client(Handler);
        client.Timeout = TimeSpan.FromSeconds(15);
        HttpResponseMessage response;
        try { response = await client.SendAsync(request).ConfigureAwait(false); }
        catch (HttpRequestException) { return (null, new Failure.Unreachable()); }
        catch (TaskCanceledException) { return (null, new Failure.Unreachable()); }
        using (response)
        {
            var code = (int)response.StatusCode;
            switch (code)
            {
                case 200:
                    try { return (await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false), null); }
                    catch (Exception) { return (null, new Failure.Unexpected(200)); }
                case 401 or 403: return (null, new Failure.Declined(code));
                default: return (null, new Failure.Unexpected(code));
            }
        }
    }
}

/// The same job `ClaudeQuota` does for the OAuth path: ask on a clock, keep one
/// snapshot, say what happened. Kept apart from it because the two get their
/// numbers from different doors, and folding them together would mean one class
/// with two credential models and two failure vocabularies.
public sealed class ClaudeWebQuota
{
    public static ClaudeWebQuota Shared { get; } = new();

    private readonly object gate = new();
    private ClaudeQuota.Snapshot? snapshot;
    private DateTimeOffset nextAllowed = DateTimeOffset.MinValue;
    private bool inFlight;
    private ClaudeQuota.Status status = new ClaudeQuota.Status.Off();

    /// claude.ai's own page polls on about this cadence; there is no documented
    /// floor, so this stays well inside what a person sitting on the site does.
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(300);
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(30);

    private readonly Func<bool> enabled;
    private readonly Func<bool> connected;
    private readonly Func<Task<ClaudeWeb.Result>> fetch;

    public ClaudeWebQuota(Func<bool>? enabled = null, Func<bool>? connected = null,
                          Func<Task<ClaudeWeb.Result>>? fetch = null)
    {
        this.enabled = enabled ?? (() => ClaudeQuota.Enabled);
        this.connected = connected ?? (() => ClaudeWeb.Connected);
        this.fetch = fetch ?? (() => ClaudeWeb.Fetch());
    }

    public ClaudeQuota.Status Status
    {
        get { lock (gate) return status; }
    }

    /// Raised after the status changes, outside the lock.
    public event Action? StatusChanged;

    private bool Set(ClaudeQuota.Status next)
    {
        if (status == next) return false;
        status = next;
        return true;
    }

    public ClaudeQuota.Snapshot? Latest(DateTimeOffset? now = null)
    {
        lock (gate)
        {
            if (snapshot is not { } s || (now ?? DateTimeOffset.UtcNow) - s.At >= MaxAge) return null;
            return s;
        }
    }

    public Task RefreshIfDue(DateTimeOffset? now = null, Action? changed = null)
    {
        var t = now ?? DateTimeOffset.UtcNow;
        bool raise;
        if (!enabled() || !connected())
        {
            lock (gate) { snapshot = null; raise = Set(new ClaudeQuota.Status.Off()); }
            if (raise) StatusChanged?.Invoke();
            return Task.CompletedTask;
        }
        lock (gate)
        {
            if (inFlight || t < nextAllowed) return Task.CompletedTask;
            inFlight = true;
            nextAllowed = t + Interval;
            raise = snapshot is null && Set(new ClaudeQuota.Status.Asking());
        }
        if (raise) StatusChanged?.Invoke();

        return Task.Run(async () =>
        {
            ClaudeWeb.Result result;
            try { result = await fetch().ConfigureAwait(false); }
            catch (Exception) { result = new(null, new ClaudeWeb.Failure.Unreachable()); }
            var fresh = false;
            bool raised;
            lock (gate)
            {
                inFlight = false;
                if (result.Snapshot is { } snap)
                {
                    fresh = snapshot is null || !snapshot.Windows.SequenceEqual(snap.Windows);
                    snapshot = snap;
                    raised = Set(new ClaudeQuota.Status.Ok(snap.At, snap.Account));
                }
                else
                {
                    raised = Set(StatusFor(result.Failure ?? new ClaudeWeb.Failure.Unexpected(0)));
                }
            }
            if (raised) StatusChanged?.Invoke();
            if (fresh) changed?.Invoke();
        });
    }

    /// Ask now — the button, and the first call after a sign-in.
    public Task CheckNow(Action? changed = null)
    {
        lock (gate) nextAllowed = DateTimeOffset.MinValue;
        return RefreshIfDue(changed: changed);
    }

    /// The web path's failures in the vocabulary the settings line already
    /// speaks, so one sentence covers both doors.
    public static ClaudeQuota.Status StatusFor(ClaudeWeb.Failure failure) => failure switch
    {
        ClaudeWeb.Failure.NoSession => new ClaudeQuota.Status.LoggedOut(),
        ClaudeWeb.Failure.Declined d => new ClaudeQuota.Status.Declined(d.Code, null),
        ClaudeWeb.Failure.Unreachable => new ClaudeQuota.Status.Unreachable(),
        ClaudeWeb.Failure.Unexpected u => new ClaudeQuota.Status.Unexpected(u.Code),
        _ => new ClaudeQuota.Status.Unexpected(0),
    };
}
