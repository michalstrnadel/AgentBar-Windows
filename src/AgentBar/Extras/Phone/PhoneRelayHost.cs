using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows.Threading;
using AgentBar.Awake;
using AgentBar.Core.Extras;
using AgentBar.Core.Games;
using AgentBar.Core.Requests;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;

namespace AgentBar.Extras;

/// Approvals on the phone (`PhoneRelay`), hosted: the engine fed from the same stores
/// every surface reads, ntfy over HTTP, and the two timers the engine asks for — a
/// 15 s "away yet?" check while requests wait unpushed, and a 3 s poll of the reply
/// topic while a pushed request still waits. Off in Settings means neither runs and no
/// request is made. Create and use on the UI thread.
public sealed class PhoneRelayHost : IDisposable
{
    private readonly PhoneRelayEngine _engine;
    private readonly NtfyTransport _transport = new();
    private readonly IPrefsStore _prefs;
    private DispatcherTimer? _awayTimer;
    private DispatcherTimer? _pollTimer;
    private IReadOnlyList<Session> _sessions = Array.Empty<Session>();
    private IReadOnlyList<ApprovalRequest> _requests = Array.Empty<ApprovalRequest>();

    public PhoneRelayHost(IPrefsStore prefs, AgentActions actions, Func<double> humanIdleSeconds,
                          Func<bool>? screenLocked = null, IPhoneTokenStore? tokens = null)
    {
        _prefs = prefs;
        _engine = new PhoneRelayEngine(prefs, _transport, tokens ?? new DpapiPhoneTokenStore(), actions.Answer)
        {
            Requests = () => _requests,
            Sessions = () => _sessions,
            IdleSeconds = humanIdleSeconds,
            ScreenLocked = screenLocked ?? (() => ScreenLock.Shared.IsLocked),
            Log = m => Debug.WriteLine(m),
        };
        _engine.TimersChanged += SyncTimers;
    }

    /// The stores changed.
    public void Apply(IReadOnlyList<Session> sessions, IReadOnlyList<ApprovalRequest> requests)
    {
        _sessions = sessions;
        _requests = requests;
        _engine.RequestsChanged();
    }

    /// A Settings ▸ Phone control changed something.
    public void SettingsChanged() => _engine.RequestsChanged();

    // What Settings ▸ Phone needs.
    public string Topic => PhoneRelayPrefs.Topic(_prefs);
    public string SubscribeLink => PhoneRelay.SubscribeLink(PhoneRelayPrefs.Server(_prefs), Topic);
    public bool HasToken => !string.IsNullOrEmpty(_engine.Token);
    public bool SetToken(string? token) => _engine.SetToken(token);
    public void RegenerateTopic()
    {
        PhoneRelayPrefs.RegenerateTopic(_prefs);
        _engine.RequestsChanged();
    }
    /// The round trip; throws `PhoneRelayEngine.TestFailed` with a sentence for the page.
    public Task<TimeSpan> SendTest() => _engine.SendTest();

    private void SyncTimers()
    {
        if (_engine.WantsAwayCheck && _awayTimer is null)
        {
            _awayTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            _awayTimer.Tick += (_, _) => _engine.RequestsChanged();
            _awayTimer.Start();
        }
        else if (!_engine.WantsAwayCheck && _awayTimer is not null)
        {
            _awayTimer.Stop();
            _awayTimer = null;
        }

        if (_engine.WantsPolling && _pollTimer is null)
        {
            _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _pollTimer.Tick += (_, _) => _ = _engine.Poll();
            _pollTimer.Start();
        }
        else if (!_engine.WantsPolling && _pollTimer is not null)
        {
            _pollTimer.Stop();
            _pollTimer = null;
        }
    }

    public void Dispose()
    {
        _engine.TimersChanged -= SyncTimers;
        _awayTimer?.Stop();
        _pollTimer?.Stop();
        _awayTimer = _pollTimer = null;
        _transport.Dispose();
    }
}
