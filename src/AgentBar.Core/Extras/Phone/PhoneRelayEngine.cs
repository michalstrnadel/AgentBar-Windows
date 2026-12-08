using AgentBar.Core.Games;
using AgentBar.Core.Requests;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;

namespace AgentBar.Core.Extras;

/// The relay's state: what was pushed, which one-time tokens are still unspent, and
/// whether anything needs polling. Everything that decides lives here, so the tests
/// drive it with a fake transport; the app owns only the HTTP and the two timers,
/// which it runs exactly while `WantsAwayCheck` / `WantsPolling` say so.
///
/// Replies come back on a second topic the phone never subscribes to (so its own
/// taps do not arrive as notifications), polled every few seconds **only while a
/// pushed request is still waiting**. The moment none is, polling stops.
///
/// Single-threaded: the host calls it from the UI thread, and continuations of its
/// awaits resume there.
public sealed class PhoneRelayEngine
{
    private readonly IPrefsStore _prefs;
    private readonly IPhoneTransport _transport;
    private readonly IPhoneTokenStore _tokens;
    private readonly Func<ApprovalAction, bool> _answer;

    /// By nonce.
    private readonly Dictionary<string, PhoneRelay.Pending> _pending = new();
    /// Identities already pushed, so a request is sent once however many ticks see it.
    private readonly HashSet<string> _pushed = new();
    /// ntfy's `since`: the last reply id seen, or the time polling began.
    private string? _since;
    private bool _polling;
    private (string Nonce, DateTimeOffset SentAt, TaskCompletionSource<TimeSpan> Done)? _test;
    private string? _token;
    private bool _tokenRead;

    /// Fed by the host — the same stores every surface reads.
    public Func<IReadOnlyList<ApprovalRequest>> Requests { get; set; } = () => Array.Empty<ApprovalRequest>();
    public Func<IReadOnlyList<Session>> Sessions { get; set; } = () => Array.Empty<Session>();
    /// The human's idle seconds (`InputIdle`, which discounts AgentBar's own nudges).
    public Func<double> IdleSeconds { get; set; } = () => 0;
    public Func<bool> ScreenLocked { get; set; } = () => false;
    public Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.Now;
    /// How long the round-trip test waits; replaced in tests.
    public Func<TimeSpan, Task> Delay { get; set; } = Task.Delay;
    public Action<string> Log { get; set; } = _ => { };

    /// Requests wait unpushed because the person is still here: ask again in a while
    /// (every 15 s) — someone who walks off with a prompt on screen is exactly who
    /// this feature is for.
    public bool WantsAwayCheck { get; private set; }
    /// A pushed request (or the round-trip test) is waiting for a tap: poll every 3 s.
    public bool WantsPolling => _pending.Count > 0 || _test is not null;

    /// Either of the above may have changed.
    public event Action? TimersChanged;

    public PhoneRelayEngine(IPrefsStore prefs, IPhoneTransport transport, IPhoneTokenStore tokens,
                            Func<ApprovalAction, bool> answer)
    {
        _prefs = prefs;
        _transport = transport;
        _tokens = tokens;
        _answer = answer;
    }

    /// The nonces still unspent — for tests.
    public IReadOnlyDictionary<string, PhoneRelay.Pending> PendingByNonce => _pending;

    /// Read once and kept: the poll asks for it every three seconds.
    public string? Token
    {
        get
        {
            if (!_tokenRead) { _token = _tokens.Read(); _tokenRead = true; }
            return _token;
        }
    }

    public bool SetToken(string? value)
    {
        _tokenRead = false;
        return _tokens.Write(value);
    }

    /// Called whenever the pending set changes, when a preference changes, and by
    /// the away timer.
    public void RequestsChanged()
    {
        var live = Requests();
        var liveIds = live.Select(r => r.Identity).ToHashSet();
        // Forget what has been answered anywhere: its buttons must not answer the
        // next request that happens to reuse the file name.
        foreach (var nonce in _pending.Where(p => !liveIds.Contains(p.Value.Identity)).Select(p => p.Key).ToList())
            _pending.Remove(nonce);
        _pushed.IntersectWith(liveIds);

        if (!PhoneRelayPrefs.Enabled(_prefs) || PhoneRelay.ServerUrl(PhoneRelayPrefs.Server(_prefs)) is not { } server)
        {
            StopAll();
            return;
        }
        var detail = PhoneRelayPrefs.Detail(_prefs);
        var unpushed = live.Where(r => !_pushed.Contains(r.Identity) && PhoneRelay.Verbs(r, detail).Count > 0).ToList();
        if (unpushed.Count > 0)
        {
            if (PhoneRelay.ShouldPush(PhoneRelayPrefs.When(_prefs), IdleSeconds(), ScreenLocked()))
            {
                foreach (var r in unpushed) Push(r, server, detail);
                WantsAwayCheck = false;
            }
            else
            {
                WantsAwayCheck = true;
            }
        }
        else
        {
            WantsAwayCheck = false;
        }
        SyncPolling();
    }

    private void Push(ApprovalRequest r, Uri server, PhoneRelay.Detail detail)
    {
        var verbs = PhoneRelay.Verbs(r, detail);
        var nonce = PhoneRelay.NewNonce();
        var session = Sessions().FirstOrDefault(s => s.Id == r.SessionId);
        var agent = r.Agent.Name;
        var body = PhoneRelay.PublishBody(
            PhoneRelayPrefs.Topic(_prefs), server,
            PhoneRelay.Title(r, agent),
            PhoneRelay.Body(r, session?.Project ?? "", agent, detail),
            verbs, nonce, r.IsPlanRequest, Token);
        _pushed.Add(r.Identity);
        _pending[nonce] = new PhoneRelay.Pending(r.FileName, r.Identity, verbs.ToHashSet());
        _since ??= (Now().ToUnixTimeSeconds() - 5).ToString(System.Globalization.CultureInfo.InvariantCulture);
        _ = PublishLogged(body.ToJsonString(), server, r.FileName);
    }

    private async Task PublishLogged(string json, Uri server, string fileName)
    {
        bool ok;
        try { ok = await _transport.Publish(server, json, Token); }
        catch (Exception) { ok = false; }
        if (!ok) Log($"AgentBar: phone push for {fileName} did not go out");
    }

    private void SyncPolling()
    {
        if (!WantsPolling) _since = null;
        TimersChanged?.Invoke();
    }

    /// Switched off, or the server will not do: no pushes waiting, no polling, nothing.
    private void StopAll()
    {
        WantsAwayCheck = false;
        _pending.Clear();
        SyncPolling();
    }

    /// One poll of the reply topic. The host's 3 s timer calls it while `WantsPolling`.
    public async Task Poll()
    {
        if (_polling || PhoneRelay.ServerUrl(PhoneRelayPrefs.Server(_prefs)) is not { } server) return;
        var url = PhoneRelay.PollUrl(server, PhoneRelayPrefs.Topic(_prefs), _since);
        _polling = true;
        string? data;
        try { data = await _transport.Poll(url, Token); }
        catch (Exception) { data = null; }
        finally { _polling = false; }
        if (data is null) return;
        foreach (var reply in PhoneRelay.ParseReplies(data))
        {
            _since = reply.Id;
            Handle(reply);
        }
    }

    /// One reply from the phone. Public for tests; `Poll` is the only caller in the app.
    public void Handle(PhoneRelay.Reply reply)
    {
        if (reply.Verb == "ping" && _test is { } test && test.Nonce == reply.Nonce)
        {
            _test = null;
            test.Done.TrySetResult(Now() - test.SentAt);
            SyncPolling();
            return;
        }
        // One use: the nonce is gone whatever happens next.
        _pending.Remove(reply.Nonce, out var spent);
        try
        {
            if (PhoneRelay.Target(reply, spent, Requests()) is not { } request) return;
            if (Sessions().FirstOrDefault(s => s.Id == request.SessionId) is not { } session) return;
            _answer(new ApprovalAction(request, reply.Verb, session, Via: "phone"));
        }
        finally
        {
            SyncPolling();
        }
    }

    // MARK: - Test

    public sealed class TestFailed : Exception
    {
        public TestFailed(string message) : base(message) { }
        public static readonly string BadServer = "That server address will not do — https, or http on your own network.";
        public static readonly string NotSent = "The server did not take the message.";
        public static readonly string TimedOut = "Nothing came back within two minutes.";
    }

    /// Sends one notification with a single "Tap to confirm" button, and reports how
    /// long the round trip took — which proves the whole path, subscription and
    /// reply topic included, without waiting for an agent to need something. Throws
    /// `TestFailed` with a sentence for the page.
    public async Task<TimeSpan> SendTest()
    {
        if (PhoneRelay.ServerUrl(PhoneRelayPrefs.Server(_prefs)) is not { } server)
            throw new TestFailed(TestFailed.BadServer);
        var nonce = PhoneRelay.NewNonce();
        var body = PhoneRelay.TestBody(PhoneRelayPrefs.Topic(_prefs), server, nonce, Token);
        var done = new TaskCompletionSource<TimeSpan>();
        _test?.Done.TrySetException(new TestFailed(TestFailed.TimedOut));
        _test = (nonce, Now(), done);
        _since ??= (Now().ToUnixTimeSeconds() - 5).ToString(System.Globalization.CultureInfo.InvariantCulture);
        bool ok;
        try { ok = await _transport.Publish(server, body.ToJsonString(), Token); }
        catch (Exception) { ok = false; }
        if (!ok)
        {
            if (_test is { } t && t.Nonce == nonce) _test = null;
            SyncPolling();
            throw new TestFailed(TestFailed.NotSent);
        }
        SyncPolling();
        _ = TimeOut(nonce);
        return await done.Task;
    }

    private async Task TimeOut(string nonce)
    {
        await Delay(TimeSpan.FromSeconds(120));
        if (_test is not { } t || t.Nonce != nonce) return;
        _test = null;
        SyncPolling();
        t.Done.TrySetException(new TestFailed(TestFailed.TimedOut));
    }
}
