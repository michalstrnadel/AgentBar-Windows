using System;
using System.Collections.Generic;
using System.Linq;
using AgentBar.Awake;
using AgentBar.Core.Awake;
using AgentBar.Core.Blast;
using AgentBar.Core.Integration;
using AgentBar.Core.Settings;
using AgentBar.Core.Requests;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;
using AgentBar.Island;
using AgentBar.Extras;
using AgentBar.Stores;
using AgentBar.Tray;
using AgentBar.Core.Usage;
using AgentBar.Core.Recap;

namespace AgentBar.Surfaces;

/// The stores, and the two surfaces fed from them (rule 2: the tray icon and the island,
/// both drawn from the same sessions and requests through `MascotDriver` / `AgentActions`,
/// never one from the other's code). Which of them is up is the person's choice
/// (`Presentation`), switched live from Settings.
public sealed class SurfaceHub : IDisposable
{
    private readonly SessionStore _sessionStore = new();
    private readonly RequestStore _requestStore = new();
    private readonly MascotRenderer _mascot = new();
    private readonly StatusItemController _tray;
    private readonly IslandController _island;
    private readonly Shortcuts _shortcuts = new();

    private IReadOnlyList<Session> _sessions = Array.Empty<Session>();
    private IReadOnlyList<ApprovalRequest> _requests = Array.Empty<ApprovalRequest>();
    private ExtrasHost? _extras;
    private bool _storesReady;

    /// Toasts, sounds, the phone, the launcher and links (`ExtrasHost`), attached by the
    /// app before `Start`: they read the same poll every surface does, never a demo.
    public ExtrasHost? Extras
    {
        get => _extras;
        set
        {
            _extras = value;
            _extras?.Apply(_sessions, _requests);
        }
    }

    public SurfaceHub()
    {
        AgentActions.Shared = new AgentActions(WindowsSurfacePlatform.Shared) { CurrentSessions = () => _sessions };
        _tray = new StatusItemController(_mascot) { ApprovalShortcutEnabled = () => _shortcuts.ApprovalOn };
        _island = new IslandController(_mascot);

        _shortcuts.Allow = () => _tray.ShortcutAnswer("allow");
        _shortcuts.Deny = () => _tray.ShortcutAnswer("deny");
        _shortcuts.Queue = _island.BeginQueue;
        _shortcuts.Launcher = () => Seams.Windows.ShowLauncher();
        _shortcuts.KeepAwake = () => KeepAwake.Shared.ToggleFromShortcut();

        // Rules answer before a request reaches a surface; Claude Code's own decisions
        // go to the ledger as its, never yours.
        DecisionWiring.Attach(_sessionStore, _requestStore, () => _sessions);
        // Settings ▸ General's Collision Radar switch, read per pass.
        _sessionStore.CollisionRadarEnabled = () => SurfacePrefs.Shared.GetBool(Collisions.PrefKey) ?? true;
        // The recap's and usage's half, before the store starts: the budget
        // (`CostBudget.IsOver`), the live Claude quota, Codex's rollouts, and every
        // published list fed to the timeline, the context trend, the history and the
        // work diff — subscribed first, so a row is drawn from a timeline that has seen it.
        RecapWiring.Wire(_sessionStore);
    }

    public void Start()
    {
        _sessionStore.Changed += OnSessions;
        _requestStore.Changed += OnRequests;
        SurfacePrefs.Changed += OnSettingsChanged;
        UpdateChecker.Shared.Changed += OnAppStateChanged;
        UsageCenter.Shared.Changed += OnUsageChanged;
        KeepAwake.Shared.Changed += OnAppStateChanged;
        KeepAwake.Shared.Changed += Seams.Windows.RefreshSettingsIfVisible;
        // "Try an approval": the demo row joins what every surface draws. Its timer
        // fires off the UI thread.
        DemoApproval.Shared.OnChange = () => System.Windows.Application.Current?.Dispatcher.BeginInvoke(Republish);

        ApplyPresentation();
        _shortcuts.Apply();
        KeepAwake.Shared.Launch();
        _sessionStore.Start();
        _requestStore.Start();
        UpdateChecker.Shared.StartPeriodicChecks();
    }

    private void OnSessions(IReadOnlyList<Session> sessions)
    {
        _sessions = sessions;
        _mascot.Update(DemoApproval.Shared.Merged(sessions));
        // "While agents work" and sleep-when-done read the same rows the surfaces do.
        KeepAwake.Shared.Observe(sessions.Select(s => new AwakeSession(
            s.State.Raw(), s.Entrypoint, s.Decayed, s.Ts)).ToList());
        Push();
        // A link that launched the app waited for this: before the first poll there is
        // no session for `agentbar://focus` to find.
        if (!_storesReady && _extras is not null)
        {
            _storesReady = true;
            _extras.StoresReady();
        }
    }

    private void OnRequests(IReadOnlyList<ApprovalRequest> requests)
    {
        _requests = requests;
        Push();
    }

    private void Push()
    {
        var sessions = DemoApproval.Shared.Merged(_sessions);
        var requests = DemoApproval.Shared.Merged(_requests);
        _tray.Apply(sessions, requests);
        _island.Apply(sessions, requests);
        // The real rows only: a made-up request must never reach a toast or a phone.
        _extras?.Apply(_sessions, _requests);
    }

    /// A quota moved: the island's footer meter and the menu's block redraw.
    private void OnUsageChanged()
    {
        var d = System.Windows.Application.Current?.Dispatcher;
        if (d is null) return;
        d.BeginInvoke(() =>
        {
            _island.SettingsChanged();
            _tray.AppStateChanged();
        });
    }

    private void Republish()
    {
        _mascot.Update(DemoApproval.Shared.Merged(_sessions));
        Push();
    }

    /// Presentation, the island's hide rules or screen, the colour, a shortcut, the quiet
    /// threshold, the budget: Settings calls `SurfacePrefs.NotifyChanged` after writing any.
    private void OnSettingsChanged()
    {
        SettingsChoices.Apply(SurfacePrefs.Shared);
        _mascot.ColorChanged();
        ApplyPresentation();
        _shortcuts.Apply();
        _island.SettingsChanged();
        _extras?.SettingsChanged();
    }

    /// Keep PC Awake or an update changed: both surfaces draw it. The island used to
    /// hear only through the next store tick, so with no agent working a click on its
    /// cup changed the state and left the old cup on screen.
    private void OnAppStateChanged()
    {
        _tray.AppStateChanged();
        _island.SettingsChanged();
    }

    private const string TrayPromotedKey = "trayPromoted";
    private Presentation? _presentation;

    private void ApplyPresentation()
    {
        var p = Presentations.Current(SurfacePrefs.Shared);
        // The tray icon is brought out of the ^ overflow when the person asked for it:
        // the first launch that shows it, and each pick of a mode that adds it.
        var picked = _presentation is { } before && !before.ShowsStatusItem();
        if (p.ShowsStatusItem())
        {
            _tray.Show();
            if (picked || SurfacePrefs.Shared.GetBool(TrayPromotedKey) != true)
            {
                SurfacePrefs.Shared.SetBool(TrayPromotedKey, true);
                AgentBar.Tray.TrayPromotion.Promote();
            }
        }
        else _tray.Hide();
        _presentation = p;
        if (p.ShowsIsland()) _island.Start(); else _island.Stop();
        Push();
    }

    public void Dispose()
    {
        SurfacePrefs.Changed -= OnSettingsChanged;
        UpdateChecker.Shared.Changed -= OnAppStateChanged;
        UsageCenter.Shared.Changed -= OnUsageChanged;
        KeepAwake.Shared.Changed -= OnAppStateChanged;
        KeepAwake.Shared.Changed -= Seams.Windows.RefreshSettingsIfVisible;
        DemoApproval.Shared.OnChange = () => { };
        _extras?.Dispose();
        _shortcuts.Dispose();
        _sessionStore.Dispose();
        _requestStore.Dispose();
        _island.Dispose();
        _tray.Dispose();
        _mascot.Dispose();
    }
}
