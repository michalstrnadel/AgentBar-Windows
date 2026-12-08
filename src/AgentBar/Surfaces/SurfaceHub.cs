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
using AgentBar.Stores;
using AgentBar.Tray;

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
        // Settings ▸ General's Collision Radar switch and Usage's budget, read per pass.
        _sessionStore.CollisionRadarEnabled = () => SurfacePrefs.Shared.GetBool(Collisions.PrefKey) ?? true;
        _sessionStore.IsOverBudget = CostBudget.IsOver;
    }

    public void Start()
    {
        _sessionStore.Changed += OnSessions;
        _requestStore.Changed += OnRequests;
        SurfacePrefs.Changed += OnSettingsChanged;
        UpdateChecker.Shared.Changed += OnAppStateChanged;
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
        ContextTrend.Shared.Observe(sessions);
        SessionTimeline.Shared.Observe(sessions);
        _mascot.Update(DemoApproval.Shared.Merged(sessions));
        // "While agents work" and sleep-when-done read the same rows the surfaces do.
        KeepAwake.Shared.Observe(sessions.Select(s => new AwakeSession(
            s.State.Raw(), s.Entrypoint, s.Decayed, s.Ts)).ToList());
        Push();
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
    }

    private void OnAppStateChanged() => _tray.AppStateChanged();

    private void ApplyPresentation()
    {
        var p = Presentations.Current(SurfacePrefs.Shared);
        if (p.ShowsStatusItem()) _tray.Show(); else _tray.Hide();
        if (p.ShowsIsland()) _island.Start(); else _island.Stop();
        Push();
    }

    public void Dispose()
    {
        SurfacePrefs.Changed -= OnSettingsChanged;
        UpdateChecker.Shared.Changed -= OnAppStateChanged;
        KeepAwake.Shared.Changed -= OnAppStateChanged;
        KeepAwake.Shared.Changed -= Seams.Windows.RefreshSettingsIfVisible;
        DemoApproval.Shared.OnChange = () => { };
        _shortcuts.Dispose();
        _sessionStore.Dispose();
        _requestStore.Dispose();
        _island.Dispose();
        _tray.Dispose();
        _mascot.Dispose();
    }
}
