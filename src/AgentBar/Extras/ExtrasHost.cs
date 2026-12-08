using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using AgentBar.Awake;
using AgentBar.Core.Agents;
using AgentBar.Core.Extras;
using AgentBar.Core.Games;
using AgentBar.Core.Requests;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;
using AgentBar.Surfaces;

namespace AgentBar.Extras;

/// The extras, attached in one call: toasts (`Notifier`), sounds (`SoundCenter`), the
/// phone relay, the launcher and its handoff, `agentbar://` links, drop-to-agent and the
/// screenshot shelf, and the updater's view of the stores. Everything here is off until
/// the person switches it on, and everything here appears only because a click, a
/// keystroke they enabled, or a link that merely fills something in asked for it.
///
/// Wiring (the main session's half):
/// <code>
///   var extras = ExtrasHost.Attach(SurfacePrefs.Shared, AgentActions.Shared, Dispatcher.CurrentDispatcher);
///   Seams.Sounds = extras.Sounds;
///   Seams.Windows = extras.Windows(Seams.Windows);   // ShowLauncher / LauncherShortcutEnabled
///   // on every store change:  extras.Apply(sessions, requests);
///   // after the first poll:    extras.StoresReady();
///   // Settings wrote a pref:   extras.SettingsChanged();
///   // second instance, before exiting: if (ExtrasHost.ForwardLinks(e.Args)) Shutdown();
///   // first instance, at launch:       extras.HandleLinks(e.Args);
/// </code>
public sealed class ExtrasHost : IDisposable
{
    private readonly IPrefsStore _prefs;
    private readonly AgentActions _actions;
    private readonly Dispatcher _dispatcher;
    private readonly WindowsToasts _toasts;
    private readonly Notifier _notifier;
    private readonly SoundCenter _sounds;
    private readonly PhoneRelayHost _phone;
    private readonly LauncherPanel _launcher;
    private readonly URLCommands _links;
    private readonly DispatcherTimer _quietTimer;
    private readonly DispatcherTimer _lookTimer;
    private readonly IDisposable _pipe;
    private IReadOnlyList<Session> _sessions = Array.Empty<Session>();
    private IReadOnlyList<ApprovalRequest> _requests = Array.Empty<ApprovalRequest>();
    private HashSet<string> _looking = new(StringComparer.Ordinal);
    private bool _approvalsWereOn;

    /// The recap of a burst for "All quiet" — the history port supplies it
    /// (`HistoryDigest.digest(since:until:)`'s headline). Unset, no quiet toast is posted.
    public Func<double, double, string?> BurstHeadline
    {
        get => _notifier.BurstHeadline;
        set => _notifier.BurstHeadline = value;
    }

    /// Finished sessions the launcher offers as recent projects (`HistoryStore`).
    public Func<IEnumerable<Launcher.HistoryRecord>> History { get; set; } = Enumerable.Empty<Launcher.HistoryRecord>;

    public ISounds Sounds => _sounds;
    public WindowsToasts Toasts => _toasts;
    public PhoneRelayHost Phone => _phone;
    public LauncherPanel Launcher => _launcher;

    private ExtrasHost(IPrefsStore prefs, AgentActions actions, Dispatcher dispatcher)
    {
        _prefs = prefs;
        _actions = actions;
        _dispatcher = dispatcher;
        Func<bool> locked = () => ScreenLock.Shared.IsLocked;

        _toasts = new WindowsToasts(dispatcher);
        _notifier = new Notifier(_toasts, prefs)
        {
            HumanIdle = InputIdleClock.Seconds,
            ScreenLocked = locked,
            IsLookingAt = IsLookingAt,
        };
        _toasts.Pressed += r => _notifier.Respond(r, _requests, _sessions, _actions);

        _sounds = new SoundCenter(prefs, locked) { IsLookingAt = IsLookingAt };
        _phone = new PhoneRelayHost(prefs, actions, InputIdleClock.Seconds, locked);
        _launcher = new LauncherPanel(() => _sessions, () => History());
        _links = new URLCommands(new LinkTarget(this), m => System.Diagnostics.Debug.WriteLine(m)) { Sessions = () => _sessions };

        // `SessionStore` only calls back when something visibly changed — which is what a
        // quiet spell is the absence of. Hence a slow timer of its own.
        _quietTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(10) };
        _quietTimer.Tick += (_, _) => _notifier.StepQuiet(_sessions);
        _quietTimer.Start();
        _lookTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(1.5) };
        _lookTimer.Tick += (_, _) => Look();
        _lookTimer.Start();

        UrlProtocol.Register();
        _pipe = UrlProtocol.Listen(dispatcher, HandleLinks);

        UpdateChecker.Shared.PendingRequests = () => _requests.Count;
        UpdateChecker.Shared.WaitingSessions = () => _sessions.Count(s => s.State.WaitsOnHuman());
        _approvalsWereOn = ExtrasPrefs.Read(prefs).NotifyApprovals;
    }

    /// The attached extras, for the surfaces' row menus (`HandoffMenu`). Null before
    /// `Attach` and after `Dispose`.
    public static ExtrasHost? Shared { get; private set; }

    /// The one entry point. `prefs` is the app's settings store (`SurfacePrefs.Shared`),
    /// `actions` the one path every answer goes through (`AgentActions.Shared`).
    public static ExtrasHost Attach(IPrefsStore prefs, AgentActions actions, Dispatcher dispatcher) =>
        Shared = new(prefs, actions, dispatcher);

    /// `Seams.Windows` with the launcher filled in; every other member is `inner`'s.
    public IAppWindows Windows(IAppWindows inner) => new AppWindows(this, inner);

    /// Every store change: sessions and requests, the same poll every surface reads.
    public void Apply(IReadOnlyList<Session> sessions, IReadOnlyList<ApprovalRequest> requests)
    {
        var sessionsChanged = !ReferenceEquals(sessions, _sessions);
        var requestsChanged = !ReferenceEquals(requests, _requests);
        _sessions = sessions;
        _requests = requests;
        if (sessionsChanged)
        {
            _notifier.Observe(sessions);
            _sounds.Observe(sessions);
        }
        if (requestsChanged || sessionsChanged) _notifier.RequestsChanged(requests, sessions);
        _phone.Apply(sessions, requests);
    }

    /// Settings wrote a preference. A toast posted a moment ago cannot outlive the switch
    /// that allowed it.
    public void SettingsChanged()
    {
        var p = ExtrasPrefs.Read(_prefs);
        if (_approvalsWereOn && !p.NotifyApprovals) _notifier.WithdrawAll();
        _approvalsWereOn = p.NotifyApprovals;
        if (p.AnyNotification) _toasts.Ensure();
        _notifier.RequestsChanged(_requests, _sessions);
        _phone.SettingsChanged();
    }

    // MARK: - Settings ▸ Notifications

    /// A sample banner, from the page's "Send a test".
    public void NotifyPreview() => _toasts.Preview();

    /// Why Windows is not showing AgentBar's banners, when it is not; else null.
    public string? NotifyProblem() => _toasts.Problem();

    /// A banner on screen must not outlive the switch that allowed it.
    public void WithdrawNotifications() => _notifier.WithdrawAll();

    /// The first poll has landed: a link held since launch runs now.
    public void StoresReady() => _links.StoresReady();

    /// Links from this instance's command line or a second instance's.
    public void HandleLinks(string[] args) => _links.Handle(args.Where(URLCommands.LooksLikeLink));

    /// In the second instance Windows starts for a link: hand it to the running one.
    public static bool ForwardLinks(string[] args) => UrlProtocol.Forward(args);

    // MARK: - Handoff ("Continue in…")

    /// The rows for a session's "Continue in" submenu, for either surface to draw.
    /// `runsOutIn` ("15:40") heads it when the session's quota is about to run out.
    public List<Handoff.MenuItem> HandoffItems(Session s, string? runsOutIn = null) =>
        Handoff.Menu(s, Core.Extras.Launcher.LaunchableAgents(LauncherRunner.Finder()), Directory.Exists, runsOutIn);

    /// A click on "Continue in ▸ agent": the launcher, filled in. Enter is still yours.
    public void ContinueIn(Session s, Agent agent)
    {
        if (!agent.TakesPrompt) CopyHandoffPrompt(s);
        _launcher.Show(Handoff.Fill(s, agent), handedFrom: s.Agent.Name);
    }

    public void CopyHandoffPrompt(Session s)
    {
        try { Clipboard.SetText(Handoff.Prompt(s)); }
        catch (System.Runtime.InteropServices.ExternalException) { }
    }

    // MARK: - Drop to agent and the shelf

    public void HandFiles(IReadOnlyList<string> paths, Session s, Action<DropToAgent.Outcome> done) =>
        DropToAgentHost.Hand(paths, s, done);

    public string? LatestScreenshot() => ScreenshotFolder.Current(_prefs);

    // MARK: - Who is looking

    private bool IsLookingAt(string sessionId) => _looking.Contains(sessionId);

    private void Look()
    {
        var enabled = ExtrasPrefs.Read(_prefs).QuietWhenLooking;
        var front = ExtrasNative.GetForegroundWindow();
        if (!enabled || front == IntPtr.Zero || InputIdleClock.Seconds() >= LookingAt.AtKeyboard)
        {
            if (_looking.Count > 0) _looking = new HashSet<string>(StringComparer.Ordinal);
            return;
        }
        _looking = LookingAt.Ids(_sessions, enabled, InputIdleClock.Seconds(), front.ToInt64(), s =>
        {
            var hwnd = WindowsSurfacePlatform.WindowFor(s);
            return hwnd == IntPtr.Zero ? null
                : new LookingAt.Window(hwnd.ToInt64(), ExtrasNative.ClassName(hwnd) != ExtrasNative.ConsoleWindowClass);
        });
    }

    public void Dispose()
    {
        _quietTimer.Stop();
        _lookTimer.Stop();
        _pipe.Dispose();
        _phone.Dispose();
        _sounds.Dispose();
        _launcher.Close();
        if (ReferenceEquals(Shared, this)) Shared = null;
    }

    /// What a link opens. Every member shows something and waits for the person.
    private sealed class LinkTarget : URLCommands.ITarget
    {
        private readonly ExtrasHost _host;
        public LinkTarget(ExtrasHost host) => _host = host;

        /// A row click without its hand-off: no request is deferred by a link.
        public void Focus(Session session) => _host._actions.Focus(session, Array.Empty<ApprovalRequest>());
        public void ShowLauncher(URLCommands.Prefill prefill) => _host._launcher.Show(prefill);
        public void ShowSettings(string? page) => Seams.Windows.ShowSettings(page);
        public void ShowWelcome() => Seams.Windows.ShowWelcome();
        /// Opens Your Day on the range the link named; it never saves, copies or shares.
        public void ShowRecap(URLCommands.RecapRange range) => Recap.WrapWindow.OpenFromLink(range switch
        {
            URLCommands.RecapRange.Week => "week",
            URLCommands.RecapRange.Month => "month",
            _ => "day",
        });
        public void ShowWrapped() => Recap.WrapWindow.OpenFromLink("year");
    }

    private sealed class AppWindows : IAppWindows
    {
        private readonly ExtrasHost _host;
        private readonly IAppWindows _inner;

        public AppWindows(ExtrasHost host, IAppWindows inner)
        {
            _host = host;
            _inner = inner;
        }

        public void ShowSettings(string? page = null) => _inner.ShowSettings(page);
        public void RefreshSettingsIfVisible() => _inner.RefreshSettingsIfVisible();
        public void ShowWelcome() => _inner.ShowWelcome();
        /// The hotkey and the menu row: open it, or close it if it is the thing in front.
        public void ShowLauncher() => _host._launcher.Toggle();
        public bool LauncherShortcutEnabled => ExtrasPrefs.Read(_host._prefs).LauncherShortcut;
        public void AddRule(string decision, ApprovalRequest request, string cwd) => _inner.AddRule(decision, request, cwd);
    }
}
