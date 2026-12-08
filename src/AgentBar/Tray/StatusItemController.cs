using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Hardcodet.Wpf.TaskbarNotification;
using AgentBar.Core.Blast;
using AgentBar.Core.Requests;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;
using AgentBar.Input;
using AgentBar.Surfaces;

namespace AgentBar.Tray;

/// The notification-area item (macOS `StatusItemController`): the mascot, and — on a
/// click — the dropdown the menu bar item opens on macOS, built by `MenuBuilder` from
/// `MenuModel`. No main window, no taskbar button, no Alt+Tab presence.
///
/// It renders only from the stores and the shared `MascotRenderer`, never from the
/// island's code (CLAUDE.md rule 2); every answer goes through `AgentActions`.
public sealed class StatusItemController : IDisposable
{
    private TaskbarIcon? _icon;
    private readonly ContextMenu _menu = new();
    private readonly MascotRenderer _mascot;
    private IReadOnlyList<Session> _sessions = Array.Empty<Session>();
    private IReadOnlyList<ApprovalRequest> _requests = Array.Empty<ApprovalRequest>();

    /// Reads whether the global Allow / Deny chord is on, for the row's tick.
    public Func<bool> ApprovalShortcutEnabled { get; set; } = () => false;

    public StatusItemController(MascotRenderer mascot)
    {
        _mascot = mascot;
        _menu.Opened += (_, _) => _isOpen = true;
        _menu.Closed += (_, _) => _isOpen = false;
    }

    private bool _isOpen;

    public bool IsShown => _icon is not null;

    public void Show()
    {
        if (_icon is not null) return;
        _icon = new TaskbarIcon
        {
            ToolTipText = "AgentBar",
            ContextMenu = _menu,
            // A click opens the dropdown, as the menu bar item does; right-click too.
            MenuActivation = PopupActivationMode.LeftOrRightClick,
        };
        _icon.PreviewTrayContextMenuOpen += (_, _) => Populate();
        _mascot.Sink("tray", (image, _) => { if (_icon is not null) _icon.IconSource = image; });
        UpdateToolTip();
    }

    public void Hide()
    {
        if (_icon is null) return;
        _mascot.Sink("tray", null);
        _menu.IsOpen = false;
        _icon.Dispose();
        _icon = null;
    }

    public void Apply(IReadOnlyList<Session> sessions, IReadOnlyList<ApprovalRequest> requests)
    {
        _sessions = sessions;
        _requests = requests;
        UpdateToolTip();
        if (!_isOpen) return;
        // An open WPF menu grows fine, so growth repopulates; everything else stays put.
        if (!MenuBuilder.UpdateInPlace(_menu, sessions, requests)) Populate();
        else AppMenuRenderer.Refresh(_menu.Items, AppMenuModel.AppSection(AppMenuActions.Inputs()), AppMenuActions.Perform);
    }

    /// A shared row changed (Keep Awake, the update check): refresh it if the menu is open.
    public void AppStateChanged()
    {
        if (_isOpen) AppMenuRenderer.Refresh(_menu.Items, AppMenuModel.AppSection(AppMenuActions.Inputs()), AppMenuActions.Perform);
    }

    private void UpdateToolTip()
    {
        if (_icon is null) return;
        var waiting = _sessions.Count(s => s.State.WaitsOnHuman());
        _icon.ToolTipText = _sessions.Count == 0 ? "AgentBar — idle"
            : waiting > 0 ? $"AgentBar — {waiting} waiting on you"
            : $"AgentBar — {_sessions.Count} active";
    }

    private void Populate()
    {
        var entries = MenuModel.Build(new MenuModel.Inputs
        {
            Sessions = _sessions,
            Requests = _requests,
            FirstRun = EmptyState.FirstRun(),
            ShowsIsland = Presentations.Current(SurfacePrefs.Shared).ShowsIsland(),
            KeystrokeTrusted = AgentActions.Shared.Platform.KeystrokeTrusted,
            InstalledTerminals = InstalledTerminals(),
            ChosenTerminalExe = SurfacePrefs.Shared.GetString(TerminalApp.PreferredKey),
            ShortcutEnabled = ApprovalShortcutEnabled(),
            AllowKeys = KeyCombo.Allow.Display,
            DenyKeys = KeyCombo.Deny.Display,
            LaunchKeys = KeyCombo.Launch.Display,
            App = AppMenuActions.Inputs(),
            Now = DateTimeOffset.Now,
        });
        MenuBuilder.Populate(_menu, entries, this);
    }

    // MARK: - Clicks (MenuBuilder calls these)

    public void SessionRowClicked(Session s) => AgentActions.Shared.Focus(s, _requests);

    /// The Collision Radar line: brings the other session forward and nothing else.
    public void CollisionNoteClicked(string targetId)
    {
        if (_sessions.FirstOrDefault(s => s.Id == targetId) is { } other) AgentActions.Shared.BringForward(other);
        else Seams.Sounds.Beep();
    }

    public void Answer(ApprovalAction a) => AgentActions.Shared.Answer(a);

    /// "Allow all N": each request that was on screen when the menu was drawn and is still
    /// waiting, answered as if Allow had been pressed on it — its own ledger row.
    public void AllowAllAlike(IReadOnlyList<string> identities)
    {
        foreach (var q in ApprovalBatch.StillPending(identities, _requests))
        {
            if (_sessions.FirstOrDefault(s => s.Id == q.SessionId) is not { } s) continue;
            AgentActions.Shared.Answer(new ApprovalAction(q, "allow", s));
        }
    }

    public void QuestionOptionClicked(ApprovalRequest r, string label)
        => AgentActions.Shared.AnswerQuestion(new[] { (IReadOnlyList<string>)new[] { label } }, r);

    public void OpenTerminalClicked(TerminalApp t)
    {
        SurfacePrefs.Shared.SetString(TerminalApp.PreferredKey, t.Exe);
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(t.Exe) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { Seams.Sounds.Beep(); }
    }

    /// The global chord: the newest pending request, the one its notification names.
    public void ShortcutAnswer(string behavior)
    {
        var r = _requests.FirstOrDefault(q => q.Questions is null);
        if (r is null || _sessions.FirstOrDefault(s => s.Id == r.SessionId) is not { } s) { Seams.Sounds.Beep(); return; }
        AgentActions.Shared.Answer(new ApprovalAction(r, behavior, s));
    }

    /// Terminals present on this PC: on PATH or as an App Execution Alias.
    public static IReadOnlyList<TerminalApp> InstalledTerminals()
    {
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps"))
            .Where(d => d.Length > 0).ToList();
        return TerminalApp.Known.Where(t =>
            t.Exe.Equals("conhost.exe", StringComparison.OrdinalIgnoreCase)
            || dirs.Any(d => Exists(d, t.Exe) || (t.TermProgram == "WindowsTerminal" && Exists(d, "wt.exe"))))
            .ToList();
    }

    private static bool Exists(string dir, string exe)
    {
        try { return File.Exists(Path.Combine(dir, exe)); }
        catch (ArgumentException) { return false; }
    }

    public void Dispose() => Hide();
}
