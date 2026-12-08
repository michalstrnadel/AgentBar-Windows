using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using AgentBar.Core.Home;
using AgentBar.Core.Json;
using AgentBar.Core.Sessions;
using AgentBar.Core.Text;

namespace AgentBar.Core.Usage;

/// Where AgentBar keeps the two secrets the usage area may hold: a Claude token the
/// person pasted in on purpose (`claude setup-token`), and the claude.ai session key a
/// sign-in left behind. On macOS both are Keychain items of AgentBar's own; on Windows
/// the app implements this with DPAPI (`ProtectedData`, CurrentUser), which needs the
/// app project, so Core only names the interface. Nothing here ever writes a secret to
/// a plain file, a log or a label.
public interface IClaudeSecretStore
{
    /// The secret stored under `name`, or null.
    string? Read(string name);

    /// Store, replace or — with null or empty — remove the secret under `name`.
    /// True when the store did what was asked.
    bool Write(string name, string? value);
}

/// An in-memory secret store: tests, and the default until the app hands over its
/// DPAPI store. A secret kept here dies with the process, which is the safe failure.
public sealed class MemoryClaudeSecretStore : IClaudeSecretStore
{
    private readonly Dictionary<string, string> values = new(StringComparer.Ordinal);
    private readonly object gate = new();

    public string? Read(string name)
    {
        lock (gate) return values.TryGetValue(name, out var v) ? v : null;
    }

    public bool Write(string name, string? value)
    {
        lock (gate)
        {
            if (string.IsNullOrEmpty(value)) values.Remove(name);
            else values[name] = value;
            return true;
        }
    }
}

/// Claude Code's quota windows — the one number on this machine that cannot be
/// read off the disk.
///
/// Everything else AgentBar shows about spending comes from a file: Codex writes
/// its exact percentages into every rollout, Copilot keeps its spend in a SQLite
/// database, Claude's transcripts carry tokens. Claude's *windows* are not
/// written anywhere local — checked across every `.claude*` config on a machine,
/// twice — so the choice was to keep showing half an answer or to ask
/// Anthropic the same question Claude Code itself asks. This asks, and only when
/// switched on.
///
/// The rules this file exists to keep:
///
/// - **Off until asked.** `Enabled` is false by default and nothing here runs
///   until it is true. It is the second network call the app can make, and the
///   README says so in the same breath as the first.
/// - **The token is borrowed, never kept.** Claude Code's own login is read at the
///   moment of the call, never cached in memory between calls, never written
///   anywhere, and never put into a string that could reach a label, a log or a
///   crash report. The one exception is a token *you* hand over on purpose —
///   `claude setup-token`, pasted into Settings — which is kept, because there is
///   no other way to hold onto something the CLI did not store for us. It goes in
///   AgentBar's own secret store (`IClaudeSecretStore`: DPAPI on Windows), and
///   **Remove** takes it out again. Nothing is ever written to a plain file.
///   This exists because a machine whose sessions run under their own
///   `CLAUDE_CONFIG_DIR` keeps its login somewhere AgentBar cannot read, and
///   "switch it on and get nothing forever" is not an answer.
/// - **Nothing on a clock raises a permission dialog.** On macOS Claude Code's
///   record is another application's Keychain item, and only a press may ask for
///   it. On Windows Claude Code keeps its login in `.credentials.json` in its config
///   directory, and reading a file of the same user raises no dialog — so the clock
///   reads it like anything else, and the macOS-only "keychain allowed" door has no
///   counterpart here.
/// - **AgentBar never refreshes it.** That is Claude Code's job; two processes
///   racing on one refresh token is how people get logged out. An expired token
///   means no reading until the CLI renews it on its own next run.
/// - **Every failure is silent where the number would have been.** No credential,
///   a 401, a 429, no network — all end the same way on the island and in the menu
///   block: no reading, and the local token line stays where it was. A quota line
///   that turns into an error message is an error message sitting where a number
///   used to be.
/// - **And never silent next to the switch.** Silence there is a different
///   thing: a switch that does nothing and says nothing is indistinguishable from
///   a broken one, and the first person to meet that was the one who turned it
///   on. So every attempt leaves a `Status` behind, Settings says it in a
///   sentence, and *Check now* asks again on demand.
public sealed class ClaudeQuota
{
    public static ClaudeQuota Shared { get; } = new();

    // MARK: - The switch

    public const string EnabledKey = "claudeQuotaNetwork";

    public static bool Enabled
    {
        get => UsagePrefs.Bool(EnabledKey);
        set => UsagePrefs.SetBool(EnabledKey, value);
    }

    /// AgentBar's own secret store; the app replaces the in-memory default with its
    /// DPAPI one at launch.
    public static IClaudeSecretStore Secrets { get; set; } = new MemoryClaudeSecretStore();

    // MARK: - What comes back

    public sealed record Snapshot(
        /// `UsageWindow`, not a type of this file's own: the meter draws Codex and
        /// Claude with the same code, and two types of the same shape would
        /// drift the first time one of them learned something.
        IReadOnlyList<UsageWindow> Windows,
        /// Which login the number belongs to. A machine can carry several
        /// `.claude*` configs, and a percentage with no owner is a lie on all
        /// but one of them.
        string? Account,
        DateTimeOffset At)
    {
        public bool Equals(Snapshot? other) =>
            other is not null && Account == other.Account && At == other.At && Windows.SequenceEqual(other.Windows);

        public override int GetHashCode() => HashCode.Combine(Account, At, Windows.Count);
    }

    // MARK: - Why there is no number

    /// What the last attempt came to. Every case names a cause somebody can act
    /// on — or, in two of them, one nobody has to: an expired token is Claude
    /// Code's to renew and a rate limit passes by itself.
    ///
    /// No case carries anything from the credential. The token is borrowed for
    /// the length of one request and the reason it failed is all that outlives it.
    public abstract record Status
    {
        private Status() { }

        public sealed record Off : Status;
        /// On, with nothing back yet.
        public sealed record Asking : Status;
        public sealed record Ok(DateTimeOffset At, string? Account) : Status;
        /// No `.claude*` holds a login.
        public sealed record NoCredential : Status;
        /// The record exists and Claude's section of it is empty: signed out.
        /// A session running under its own `CLAUDE_CONFIG_DIR` keeps its login
        /// elsewhere, so this is also what a machine looks like when the config
        /// AgentBar can read is not the one being used.
        public sealed record LoggedOut : Status;
        /// There may be a login AgentBar has not read. On macOS: a Keychain item only
        /// a press may ask for. On Windows nothing produces it today (the file reads
        /// without a prompt); kept so the two frontends share one vocabulary.
        public sealed record NotAsked : Status;
        /// The system was asked and did not hand it over. On Windows: the credential
        /// file exists and could not be read (its HRESULT); on macOS an `OSStatus`.
        public sealed record Refused(int Code) : Status;
        /// The stored login is past its expiry, and when it went. AgentBar never
        /// refreshes it — two processes racing on one refresh token is how
        /// people get logged out — so this clears when the CLI next runs. The
        /// date is in the sentence because "expired" alone cannot tell a token
        /// that lapsed this morning from a timestamp being read in the wrong
        /// unit, and the second one is a bug in this file.
        public sealed record ExpiredToken(DateTimeOffset At) : Status;
        /// A 401 or 403: the login exists and Anthropic would not take it.
        /// Carries the code and, where the answer had one, the server's own
        /// message — this endpoint is not a published API, and its own sentence
        /// is worth more than any guess this file could make about it.
        public sealed record Declined(int Code, string? Message) : Status;
        public sealed record RateLimited(DateTimeOffset Until) : Status;
        public sealed record Unreachable : Status;
        public sealed record Unexpected(int Code) : Status;
    }

    private Status status = new Status.Off();

    public Status CurrentStatus
    {
        get { lock (gate) return status; }
    }

    /// Raised whenever the status changes, after the lock is released, so an observer
    /// can read `CurrentStatus` without deadlocking. One observer in practice: the
    /// window with the switch in it, which marshals to its own thread.
    public event Action? StatusChanged;

    /// Always called with the lock held; returns whether it changed, and the caller
    /// raises `StatusChanged` once the lock is gone.
    private bool Set(Status next)
    {
        if (status == next) return false;
        status = next;
        return true;
    }

    // MARK: - State

    private readonly object gate = new();
    private Snapshot? snapshot;
    private DateTimeOffset nextAllowed = DateTimeOffset.MinValue;
    private bool inFlight;

    /// The documented safe floor for this endpoint is 180 s; five minutes is
    /// well clear of it and still fresh enough for a window that moves over hours.
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(300);
    /// Past this the number is old enough to be wrong, and silence beats a stale
    /// percentage — the same stance `UsageCenter` takes for Codex.
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(30);
    /// 429 backs off hard and recovers slowly. The endpoint has a punishing
    /// bucket for callers it does not recognise, and hammering it is how a
    /// borrowed token gets the person's own CLI throttled.
    private static readonly TimeSpan[] BackoffSteps =
        { TimeSpan.FromSeconds(600), TimeSpan.FromSeconds(1200), TimeSpan.FromSeconds(1800) };
    private int backoffStep;

    private readonly Func<HttpMessageHandler>? handler;
    private readonly Func<Lookup> lookup;
    private readonly Func<string?> stored;
    private readonly Func<bool> enabled;
    private readonly Func<bool> webConnected;

    /// Every seam a test needs, all defaulting to the real thing: `handler` makes the
    /// HTTP transport (a fresh cookie-less one per call when null), `credential` reads
    /// Claude Code's login, `storedToken` the pasted one, `enabled`/`webConnected` the
    /// two switches.
    public ClaudeQuota(Func<HttpMessageHandler>? handler = null, Func<Lookup>? credential = null,
                       Func<string?>? storedToken = null, Func<bool>? enabled = null,
                       Func<bool>? webConnected = null)
    {
        this.handler = handler;
        lookup = credential ?? (() => ReadCredential());
        stored = storedToken ?? StoredToken;
        this.enabled = enabled ?? (() => Enabled);
        this.webConnected = webConnected ?? (() => ClaudeWeb.Connected);
    }

    /// The freshest reading, or null when there isn't one worth showing.
    public Snapshot? Latest(DateTimeOffset? now = null)
    {
        lock (gate)
        {
            if (snapshot is not { } s || (now ?? DateTimeOffset.UtcNow) - s.At >= MaxAge) return null;
            return s;
        }
    }

    /// Fetch if the switch is on and enough time has passed. `changed` fires on
    /// an arbitrary thread, and only when there is something new to draw. The task
    /// completes when the attempt has (tests wait on it; the app need not).
    /// `deliberate` is the macOS press that may open the Keychain door; on Windows
    /// there is no such door and it changes nothing.
    public Task RefreshIfDue(DateTimeOffset? now = null, bool deliberate = false, Action? changed = null)
    {
        var t = now ?? DateTimeOffset.UtcNow;
        bool raise;
        // A signed-in claude.ai session answers the same question for the same
        // account. Both paths asking at once would double the traffic to buy nothing.
        if (!enabled() || webConnected())
        {
            lock (gate) { snapshot = null; raise = Set(new Status.Off()); }
            if (raise) StatusChanged?.Invoke();
            return Task.CompletedTask;
        }
        lock (gate)
        {
            if (inFlight || t < nextAllowed) return Task.CompletedTask;
            inFlight = true;
            nextAllowed = t + Interval;
            // Only when there is nothing to show: a five-minute refresh must not
            // blink a good reading back to "asking" and in again.
            raise = snapshot is null && Set(new Status.Asking());
        }
        if (raise) StatusChanged?.Invoke();

        return Task.Run(async () =>
        {
            Outcome result;
            try { result = await Fetch().ConfigureAwait(false); }
            catch (Exception) { result = new Outcome.Failed(new Status.Unreachable()); }
            var fresh = false;
            bool raised;
            lock (gate)
            {
                inFlight = false;
                switch (result)
                {
                    case Outcome.Success ok:
                        backoffStep = 0;
                        fresh = snapshot is null || !snapshot.Windows.SequenceEqual(ok.Snapshot.Windows);
                        snapshot = ok.Snapshot;
                        raised = Set(new Status.Ok(ok.Snapshot.At, ok.Snapshot.Account));
                        break;
                    case Outcome.Limited:
                        var wait = BackoffSteps[Math.Min(backoffStep, BackoffSteps.Length - 1)];
                        backoffStep += 1;
                        var until = DateTimeOffset.UtcNow + wait;
                        nextAllowed = until;
                        raised = Set(new Status.RateLimited(until));
                        break;
                    case Outcome.Failed why:
                        // Ordinary failure (offline, 401, a shape we don't recognise):
                        // wait out the normal interval and try again. Whatever is on
                        // screen ages out by itself through `MaxAge`; the reason stays.
                        raised = Set(why.Why);
                        break;
                    default:
                        raised = false;
                        break;
                }
            }
            if (raised) StatusChanged?.Invoke();
            if (fresh) changed?.Invoke();
        });
    }

    private abstract record Outcome
    {
        public sealed record Success(Snapshot Snapshot) : Outcome;
        public sealed record Limited : Outcome;
        public sealed record Failed(Status Why) : Outcome;
    }

    /// Ask now, whatever the schedule said. This is the button in Settings: a person
    /// who has just switched this on should not wait up to five minutes to learn
    /// whether it works.
    public Task CheckNow(bool deliberate = true, Action? changed = null)
    {
        lock (gate)
        {
            nextAllowed = DateTimeOffset.MinValue;
            backoffStep = 0;
        }
        return RefreshIfDue(deliberate: deliberate, changed: changed);
    }

    // MARK: - The call

    public static readonly Uri Endpoint = new("https://api.anthropic.com/api/oauth/usage");

    private async Task<Outcome> Fetch()
    {
        string token;
        string? account;
        var found = Token(stored(), lookup());
        if (found.Failure is { } why) return new Outcome.Failed(why);
        (token, account) = (found.Token!, found.Account);

        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        request.Headers.TryAddWithoutValidation("anthropic-beta", "oauth-2025-04-20");
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent());
        // The Swift sets Content-Type on a GET; HttpClient keeps that on content, and a
        // GET has none, so an empty body carries it rather than dropping the header.
        request.Content = new ByteArrayContent(Array.Empty<byte>());
        request.Content.Headers.TryAddWithoutValidation("Content-Type", "application/json");

        // Ephemeral: no cookie jar, no cache, nothing about this call outlives it.
        using var client = Client(handler);
        client.Timeout = TimeSpan.FromSeconds(15);
        HttpResponseMessage response;
        try { response = await client.SendAsync(request).ConfigureAwait(false); }
        catch (HttpRequestException) { return new Outcome.Failed(new Status.Unreachable()); }
        catch (TaskCanceledException) { return new Outcome.Failed(new Status.Unreachable()); }
        using (response)
        {
            byte[] body;
            try { body = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false); }
            catch (Exception) { body = Array.Empty<byte>(); }
            var code = (int)response.StatusCode;
            switch (code)
            {
                case 429: return new Outcome.Limited();
                case 401 or 403: return new Outcome.Failed(new Status.Declined(code, Message(body)));
                case 200:
                    // A 200 whose body we cannot read is not a network problem
                    // and not a login problem: it is the shape changing under
                    // us, which this endpoint is allowed to do.
                    return Parse(body, account) is { } snap
                        ? new Outcome.Success(snap)
                        : new Outcome.Failed(new Status.Unexpected(200));
                default: return new Outcome.Failed(new Status.Unexpected(code));
            }
        }
    }

    /// One HttpClient per call, over `handler` when a test gave one, otherwise a
    /// cookie-less, cache-less handler that is disposed with it.
    internal static HttpClient Client(Func<HttpMessageHandler>? handler) =>
        handler is null
            ? new HttpClient(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false }, disposeHandler: true)
            : new HttpClient(handler(), disposeHandler: false);

    /// `claude-code/<version>` is what the endpoint routes on; callers without it
    /// land in a bucket that 429s almost immediately. We keep that prefix and add
    /// our own name after it rather than pretending to be the CLI outright — if a
    /// stricter match ever rejects the suffix, the feature goes quiet and backs
    /// off, which is the failure mode everything else here has too.
    public static string UserAgent(string? appVersion = null, string? home = null)
    {
        var app = appVersion ?? AppVersion() ?? "0";
        return "claude-code/" + (InstalledCLIVersion(home) ?? "2.1.0") + " AgentBar/" + app;
    }

    private static string? AppVersion()
    {
        var v = Assembly.GetEntryAssembly()?.GetName().Version;
        return v is null ? null : v.ToString(3);
    }

    /// The Claude Code build actually installed here, so the header isn't
    /// claiming a version that doesn't exist. Two cheap places carry it; a
    /// constant is the last resort.
    public static string? InstalledCLIVersion(string? home = null)
    {
        var @base = home ?? AgentBarHome.RealHome;
        var versions = Path.Combine(@base, ".local", "share", "claude", "versions");
        try
        {
            if (Directory.Exists(versions))
            {
                var real = Directory.GetFileSystemEntries(versions).Select(Path.GetFileName).OfType<string>()
                    .Where(n => n.Length > 0 && char.IsDigit(n[0]))
                    .OrderBy(n => n, NumericComparer.Instance).ToList();
                if (real.Count > 0) return real[^1];
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        foreach (var root in WeightReader.ClaudeConfigDirs(@base))
        {
            using var doc = JsonRead.ParseFile(Path.Combine(root, ".last-update-result.json"));
            if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object) continue;
            if (JsonRead.AsString(JsonRead.Get(doc.RootElement, "version_to")) is { } to) return to;
            if (JsonRead.AsString(JsonRead.Get(doc.RootElement, "version_from")) is { } from) return from;
        }
        return null;
    }

    /// `String.compare(_:options: .numeric)`: digit runs compare as numbers.
    private sealed class NumericComparer : IComparer<string>
    {
        public static readonly NumericComparer Instance = new();

        public int Compare(string? a, string? b)
        {
            a ??= ""; b ??= "";
            int i = 0, j = 0;
            while (i < a.Length && j < b.Length)
            {
                if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
                {
                    int si = i, sj = j;
                    while (i < a.Length && char.IsDigit(a[i])) i++;
                    while (j < b.Length && char.IsDigit(b[j])) j++;
                    var x = a[si..i].TrimStart('0');
                    var y = b[sj..j].TrimStart('0');
                    if (x.Length != y.Length) return x.Length.CompareTo(y.Length);
                    var c = string.CompareOrdinal(x, y);
                    if (c != 0) return c;
                }
                else
                {
                    var c = a[i].CompareTo(b[j]);
                    if (c != 0) return c;
                    i++; j++;
                }
            }
            return (a.Length - i).CompareTo(b.Length - j);
        }
    }

    // MARK: - Parsing (pure)

    /// What the server said went wrong, short enough to sit in a caption. Only
    /// the message — never a field we did not ask for, and never the request.
    public static string? Message(byte[]? data)
    {
        if (data is null || data.Length >= 8_192) return null;
        using var doc = JsonRead.Parse(data);
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object) return null;
        var o = doc.RootElement;
        var text = (JsonRead.Get(o, "error") is { ValueKind: JsonValueKind.Object } e ? JsonRead.AsString(JsonRead.Get(e, "message")) : null)
            ?? JsonRead.AsString(JsonRead.Get(o, "message"))
            ?? JsonRead.AsString(JsonRead.Get(o, "error"));
        if (string.IsNullOrEmpty(text)) return null;
        return Chars.Count(text) > 120 ? Chars.Prefix(text, 120) + "…" : text;
    }

    /// The endpoint answers with one object per window. `utilization` is a
    /// **percentage**, not a fraction — readers that assume otherwise render 1 %
    /// as 100 % or 55 % as half a percent, and both mistakes have been filed
    /// against other clients of this endpoint. Take it as given, clamp it, and
    /// never scale it.
    public static Snapshot? Parse(byte[] data, string? account = null, DateTimeOffset? at = null)
    {
        using var doc = JsonRead.Parse(data);
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object) return null;
        var o = doc.RootElement;
        var windows = new List<UsageWindow>();
        if (Window(JsonRead.Get(o, "five_hour"), "5h") is { } w1) windows.Add(w1);
        if (Window(JsonRead.Get(o, "seven_day"), "weekly") is { } w2) windows.Add(w2);
        if (windows.Count == 0) return null;
        return new Snapshot(windows, account, at ?? DateTimeOffset.UtcNow);
    }

    public static Snapshot? Parse(string text, string? account = null, DateTimeOffset? at = null) =>
        Parse(Encoding.UTF8.GetBytes(text), account, at);

    private static UsageWindow? Window(JsonElement? any, string name)
    {
        // A window that isn't running comes back as null, and that is an answer:
        // no window, no meter. It must not become a confident zero.
        if (any is not { ValueKind: JsonValueKind.Object } o) return null;
        if (JsonRead.AsNSNumber(JsonRead.Get(o, "utilization")) is not { } raw || !double.IsFinite(raw)) return null;
        var resets = JsonRead.AsString(JsonRead.Get(o, "resets_at")) is { } s ? ParseISO(s) : null;
        return new UsageWindow(name, Math.Min(Math.Max(raw, 0), 100), resets);
    }

    public static DateTimeOffset? ParseISO(string s) => WeightReader.ParseISO(s);

    // MARK: - The credential

    /// The secret-store name of the token the person pasted in.
    public const string StoredTokenName = "AgentBar-claude-quota";

    /// The token someone handed over deliberately, if there is one.
    public static string? StoredToken() =>
        Secrets.Read(StoredTokenName) is { Length: > 0 } t ? t : null;

    /// Store one, replace one, or — with null or an empty string — remove it.
    public static bool SetStoredToken(string? token)
    {
        var trimmed = token?.Trim() ?? "";
        Secrets.Write(StoredTokenName, null);
        if (trimmed.Length == 0) return true;
        return Secrets.Write(StoredTokenName, trimmed);
    }

    /// The part of Claude Code's credential file this app ever looks at — and nothing
    /// else. The same file holds an `accessToken` for **every MCP server the user has
    /// authorised**; those are never copied out of the parsed document, so they cannot
    /// travel any further than the parser.
    public sealed record Credential(string? AccessToken, double? ExpiryMillis, bool HasClaudeSection)
    {
        /// Picks the named fields out of a parsed credential document.
        public static Credential From(JsonElement json) =>
            new(ClaudeQuota.AccessToken(json), ExpiryMillisOf(json), json.ValueKind == JsonValueKind.Object && JsonRead.Get(json, "claudeAiOauth") is not null);

        /// The token, kept out of `ToString` so a stray log line cannot print it.
        public override string ToString() =>
            $"Credential {{ HasToken = {AccessToken is not null}, ExpiryMillis = {ExpiryMillis}, HasClaudeSection = {HasClaudeSection} }}";
    }

    /// What to send, and whose it is — or why there is nothing. Never `ToString`'d
    /// with the token in it.
    public readonly record struct TokenResult(string? Token, string? Account, Status? Failure)
    {
        public override string ToString() => Failure is null ? $"token for {Account}" : $"no token: {Failure}";
    }

    /// What to send, and whose it is. A token handed over on purpose wins: it was
    /// a deliberate act, and it is the only thing that works on a machine whose
    /// CLI keeps its login out of reach.
    public static TokenResult Token(string? stored, Lookup lookup, DateTimeOffset? now = null)
    {
        if (stored is { } mine) return new(mine, "your own token", null);
        switch (lookup)
        {
            case Lookup.Missing: return new(null, null, new Status.NoCredential());
            case Lookup.NotAsked: return new(null, null, new Status.NotAsked());
            case Lookup.Refused r: return new(null, null, new Status.Refused(r.Code));
            case Lookup.Found f:
                if (f.Credential.AccessToken is not { } token)
                    return new(null, null, f.Credential.HasClaudeSection ? new Status.LoggedOut() : new Status.NoCredential());
                if (Expiry(f.Credential.ExpiryMillis) is { } when && when <= (now ?? DateTimeOffset.UtcNow))
                    return new(null, null, new Status.ExpiredToken(when));
                return new(token, f.Account, null);
            default: return new(null, null, new Status.NoCredential());
        }
    }

    /// Not an optional: "there is no login here" and "the system would not give me
    /// the one that is here" are different facts, and the second one is the only
    /// one a person can do something about.
    public abstract record Lookup
    {
        private Lookup() { }

        public sealed record Found(Credential Credential, string? Account) : Lookup;
        public sealed record Missing : Lookup;
        public sealed record Refused(int Code) : Lookup;
        /// Not asked. Distinct from `Missing` in the only way that matters to
        /// the person reading the sentence: there may be a login sitting there.
        public sealed record NotAsked : Lookup;
    }

    /// Claude Code's login on Windows: `.credentials.json` in its config directory.
    /// Claude Code relocates it with two environment variables, and an install that
    /// sets either keeps nothing in the usual place, so those are looked at first;
    /// then `%USERPROFILE%\.claude` and every `.claude-*` beside it.
    ///
    /// Read, never written, and never kept: the file is parsed, the two named fields
    /// are taken (`Credential.From`), and the document is gone.
    public static Lookup ReadCredential(string? home = null, IReadOnlyDictionary<string, string?>? environment = null)
    {
        var roots = new List<string>();
        foreach (var key in new[] { "CLAUDE_SECURESTORAGE_CONFIG_DIR", "CLAUDE_CONFIG_DIR" })
        {
            var raw = environment is null ? Environment.GetEnvironmentVariable(key)
                : environment.TryGetValue(key, out var v) ? v : null;
            if (string.IsNullOrEmpty(raw)) continue;
            roots.Add(ExpandTilde(raw, home));
        }
        roots.AddRange(WeightReader.ClaudeConfigDirs(home));
        Lookup? refused = null;
        foreach (var root in roots)
        {
            var file = Path.Combine(root, ".credentials.json");
            byte[] data;
            try
            {
                if (!File.Exists(file)) continue;
                data = File.ReadAllBytes(file);
            }
            catch (UnauthorizedAccessException e)
            {
                // There is a login there and Windows would not hand it over: worth
                // saying, if nothing else answers.
                refused ??= new Lookup.Refused(e.HResult);
                continue;
            }
            catch (IOException) { continue; }
            using var doc = JsonRead.Parse(data);
            if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object) continue;
            return new Lookup.Found(Credential.From(doc.RootElement), PathText.LastComponent(root));
        }
        return refused ?? new Lookup.Missing();
    }

    private static string ExpandTilde(string path, string? home)
    {
        if (path == "~") return home ?? AgentBarHome.RealHome;
        if (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
            return Path.Combine(home ?? AgentBarHome.RealHome, path[2..]);
        return path;
    }

    /// Claude's own token, out of Claude's own field, and nothing else.
    ///
    /// This used to search for `accessToken` by name at any depth, on the theory
    /// that the credential's shape has changed before and a search survives the
    /// next change. It does not survive what is actually in that record: the same
    /// record holds an `accessToken` for **every MCP server the user has
    /// authorised** — Figma, Supabase, whatever else — and a dictionary has
    /// no order, so what came back was whichever one the hash happened to yield.
    /// AgentBar then sent it to `api.anthropic.com` as a bearer token.
    ///
    /// A credential belonging to a third party must never leave this machine in a
    /// request addressed to somebody else. The only way to promise that is to
    /// name the field, so it is named: `claudeAiOauth.accessToken`, with the two
    /// top-level spellings the file form has used. An unknown future shape means
    /// no reading — which is the failure this whole file is built to fail with.
    public static string? AccessToken(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object) return null;
        var claude = JsonRead.Get(json, "claudeAiOauth") is { ValueKind: JsonValueKind.Object } c ? c : (JsonElement?)null;
        var candidates = new[]
        {
            claude is { } cc ? JsonRead.Get(cc, "accessToken") : null,
            JsonRead.Get(json, "accessToken"),
            JsonRead.Get(json, "access_token"),
        };
        foreach (var candidate in candidates)
            if (JsonRead.AsString(candidate) is { Length: > 0 } s) return s;
        return null;
    }

    /// True when the record has Claude's own section but nothing in it — signed
    /// out, rather than a shape we don't know. Worth telling apart: they send a
    /// person to two different places.
    public static bool LoggedOut(JsonElement json) =>
        json.ValueKind == JsonValueKind.Object && JsonRead.Get(json, "claudeAiOauth") is not null && AccessToken(json) is null;

    /// One line per stored login: who it belongs to, when it was last written,
    /// and when it says it lapses. Never the token — there is nothing here that
    /// could print one. For `--quota-status`, because "invalid bearer token" is
    /// a different problem depending on whether this machine holds one login or
    /// four. On Windows a login is a config directory's credential file.
    public static List<string> Candidates(string? home = null)
    {
        var en = CultureInfo.GetCultureInfo("en-US");
        string Fmt(DateTimeOffset d) => TimeZoneInfo.ConvertTime(d, TimeZoneInfo.Local).ToString("d MMM HH:mm", en);
        var outp = new List<string>();
        foreach (var root in WeightReader.ClaudeConfigDirs(home))
        {
            var file = Path.Combine(root, ".credentials.json");
            if (!File.Exists(file)) continue;
            var who = PathText.LastComponent(root);
            string written;
            try { written = Fmt(new DateTimeOffset(File.GetLastWriteTimeUtc(file))); }
            catch (Exception) { written = "?"; }
            var lapses = "no expiry";
            var kind = "no Claude token in it";
            using (var doc = JsonRead.ParseFile(file))
            {
                if (doc is not null && doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    var cred = Credential.From(doc.RootElement);
                    lapses = Expiry(cred.ExpiryMillis) is { } e ? Fmt(e) : "no expiry";
                    kind = cred.AccessToken is { } t ? Kind(t) : "no Claude token in it";
                }
            }
            outp.Add($"login {who}: {kind}, written {written}, expires {lapses}");
        }
        if (outp.Count == 0) outp.Add("no stored login readable");
        return outp;
    }

    /// What *kind* of credential is stored, from the scheme prefix alone — the
    /// part that is printed on Anthropic's own documentation pages. An OAuth
    /// token and an API key are both "a long string" and neither works in the
    /// other's place: one goes in `Authorization: Bearer`, the other in
    /// `x-api-key`, and "invalid bearer token" is what you get for confusing
    /// them. Nothing past the scheme is ever read out.
    public static string Kind(string token)
    {
        var parts = token.Split('-');
        if (parts.Length < 3 || parts[0] != "sk") return "token of an unknown shape";
        return string.Join("-", parts.Take(3)) + "-… token";
    }

    // MARK: - Saying it

    /// The full sentence, for the caption under the switch. It names what
    /// happened and, where there is one, what to do about it — a status line
    /// that says "error" has only moved the question.
    public static string Sentence(Status status, DateTimeOffset? now = null, TimeZoneInfo? zone = null)
    {
        switch (status)
        {
            case Status.Off:
                return "Off. Claude's row counts tokens read from this PC instead.";
            case Status.Asking:
                return "Asking Anthropic… nothing to show until it answers.";
            case Status.Ok ok:
                var who = ok.Account is { } a ? " · " + a : "";
                return "Read at " + UsageCenter.When(ok.At, now, zone) + who + ".";
            case Status.NoCredential:
                return "No Claude Code login on this PC. Sign in with the CLI, or use a token.";
            case Status.NotAsked:
                return "Claude Code's login has not been read yet; press “Check now”.";
            case Status.LoggedOut:
                return "The stored Claude Code login is empty — as it is on any PC whose "
                    + "sessions run under their own CLAUDE_CONFIG_DIR. Use a token instead.";
            case Status.Refused r:
                return "Windows would not let AgentBar read Claude Code's login file (0x"
                    + r.Code.ToString("X8", CultureInfo.InvariantCulture) + "). Check its permissions; “Check now” tries again.";
            case Status.ExpiredToken e:
                var when = TimeZoneInfo.ConvertTime(e.At, zone ?? TimeZoneInfo.Local)
                    .ToString("d MMM HH:mm", CultureInfo.GetCultureInfo("en-US"));
                return "The stored login expired at " + when + "; Claude Code renews it the next time it runs.";
            case Status.Declined d:
                var said = d.Message is { } m ? " It said: " + m : "";
                return "Anthropic declined the token (" + d.Code.ToString(CultureInfo.InvariantCulture)
                    + "). Sign in with Claude Code again, or replace the token you pasted." + said;
            case Status.RateLimited rl:
                return "Rate-limited. Trying again at " + UsageCenter.When(rl.Until, now, zone) + ".";
            case Status.Unreachable:
                return "Couldn't reach api.anthropic.com.";
            case Status.Unexpected u:
                return "api.anthropic.com answered " + u.Code.ToString(CultureInfo.InvariantCulture)
                    + "; nothing to show until that changes.";
            default:
                return "Unknown.";
        }
    }

    /// The same fact in the width a menu row has: one clause, no advice. Null
    /// where there is nothing to explain — the switch is off, or the number is
    /// on screen.
    public static string? ShortReason(Status status) => status switch
    {
        Status.Off or Status.Ok => null,
        Status.Asking => "asking Anthropic…",
        Status.NoCredential => "no Claude Code login found",
        Status.NotAsked => "press Check now in Settings",
        Status.LoggedOut => "the stored login is empty",
        Status.Refused => "the login file can't be read",
        Status.ExpiredToken => "login expired, the CLI renews it",
        Status.Declined => "login declined — sign in again",
        Status.RateLimited => "rate-limited, trying again later",
        Status.Unreachable => "can't reach api.anthropic.com",
        Status.Unexpected u => "api.anthropic.com answered " + u.Code.ToString(CultureInfo.InvariantCulture),
        _ => null,
    };

    /// Expiry is milliseconds since the epoch where it appears at all. An expired
    /// token is not an error worth surfacing: the CLI renews it the next time it
    /// runs, and asking with it would only spend a 401.
    public static bool Expired(JsonElement json, DateTimeOffset? now = null)
    {
        if (Expiry(json) is not { } when) return false;
        return when <= (now ?? DateTimeOffset.UtcNow);
    }

    /// When the stored login lapses, or null where it says nothing.
    public static DateTimeOffset? Expiry(JsonElement json) => Expiry(ExpiryMillisOf(json));

    /// The field is milliseconds in every shape seen so far, but a seconds value
    /// read as milliseconds lands in 1970 and makes every fresh login look
    /// expired — a silent, total failure of this feature. So the unit is decided
    /// by magnitude rather than assumed: anything that would fall before 2001
    /// read as milliseconds is seconds.
    public static DateTimeOffset? Expiry(double? millis)
    {
        if (millis is not { } n || !double.IsFinite(n) || n <= 0) return null;
        var asSeconds = n / 1000;
        var secs = asSeconds > 978_307_200 ? asSeconds : n;   // 2001-01-01
        if (secs >= 253_402_300_799) return null;              // past year 9999: not a date
        return DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(secs * 1000));
    }

    /// Named, not searched, for the same reason the token is: an `expiresAt`
    /// picked out of an MCP server's section describes that server's token, and
    /// answers a question nobody asked. A zero is "no expiry", not 1970.
    private static double? ExpiryMillisOf(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object) return null;
        var claude = JsonRead.Get(json, "claudeAiOauth") is { ValueKind: JsonValueKind.Object } c ? c : (JsonElement?)null;
        var candidates = new[]
        {
            claude is { } cc ? JsonRead.Get(cc, "expiresAt") : null,
            JsonRead.Get(json, "expiresAt"),
            JsonRead.Get(json, "expires_at"),
        };
        foreach (var candidate in candidates)
            if (JsonRead.AsNSNumber(candidate) is { } n && double.IsFinite(n) && n > 0) return n;
        return null;
    }
}
