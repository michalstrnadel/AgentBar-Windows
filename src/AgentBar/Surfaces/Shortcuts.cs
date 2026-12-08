using System;
using AgentBar.Core.Awake;
using AgentBar.Core.Surfaces;
using AgentBar.Input;

namespace AgentBar.Surfaces;

/// Registers exactly the global shortcuts the person switched on (`ShortcutPrefs`,
/// `KeepAwakePrefs.Shortcut`) and nothing else; re-applied whenever Settings changes one.
public sealed class Shortcuts : IDisposable
{
    private const int AllowId = 1, DenyId = 2, QueueId = 3, LauncherId = 4, KeepAwakeId = 5;
    private readonly HotKeyCenter _center = new();

    /// The one the app runs, for Settings' recorders: they suspend every chord while
    /// they listen and re-apply when they stop (macOS `HotKeyCenter.shared`).
    public static Shortcuts? Live { get; private set; }

    public Shortcuts() => Live = this;

    /// Release every chord until the next `Apply`.
    public void Suspend() => _center.Suspend();

    public Action? Allow { get; set; }
    public Action? Deny { get; set; }
    public Action? Queue { get; set; }
    public Action? Launcher { get; set; }
    public Action? KeepAwake { get; set; }

    public bool ApprovalOn => ShortcutPrefs.Approval(SurfacePrefs.Shared);

    public void Apply()
    {
        var d = SurfacePrefs.Shared;
        Set(AllowId, ShortcutPrefs.Approval(d), KeyCombo.Allow, Allow);
        Set(DenyId, ShortcutPrefs.Approval(d), KeyCombo.Deny, Deny);
        Set(QueueId, ShortcutPrefs.Queue(d), KeyCombo.Queue, Queue);
        Set(LauncherId, ShortcutPrefs.Launcher(d) && Seams.Windows.LauncherShortcutEnabled, KeyCombo.Launch, Launcher);
        Set(KeepAwakeId, KeepAwakePrefs.Shortcut(), KeyCombo.KeepAwake, KeepAwake);
    }

    private void Set(int id, bool on, KeyCombo combo, Action? action)
    {
        if (on && action is not null) _center.Register(id, combo, action);
        else _center.Unregister(id);
    }

    public void Dispose() => _center.Dispose();
}
