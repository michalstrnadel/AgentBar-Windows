using System;
using System.Windows.Threading;
using Microsoft.Win32;

namespace AgentBar.Awake;

/// Locks the screen the way Win+L does, and knows whether it is locked.
///
/// The lock is `LockWorkStation`, documented and permission-free; a policy that disables
/// locking makes it fail, and then Keep Awake simply never locks (`CanLock` turns false).
/// The locked state comes from the input desktop at launch — while the lock screen is up
/// the input desktop is not ours to switch to — and the session-switch notifications
/// after it.
public sealed class ScreenLock
{
    private static readonly Lazy<ScreenLock> shared = new(() => new ScreenLock());
    public static ScreenLock Shared => shared.Value;

    /// Fires on the UI thread when the screen locks or unlocks.
    public event Action? Changed;
    public bool IsLocked { get; private set; }
    public bool CanLock { get; private set; } = true;
    private readonly Dispatcher dispatcher;

    private ScreenLock()
    {
        dispatcher = Dispatcher.CurrentDispatcher;
        IsLocked = InputDesktopIsLocked();
        SystemEvents.SessionSwitch += (_, e) =>
        {
            bool? locked = e.Reason switch
            {
                SessionSwitchReason.SessionLock => true,
                SessionSwitchReason.SessionUnlock => false,
                _ => null,
            };
            if (locked is not { } value) return;
            dispatcher.BeginInvoke(() =>
            {
                IsLocked = value;
                Changed?.Invoke();
            });
        };
    }

    /// Locks now. False if this PC offers no way to (a policy forbids it).
    public bool Lock()
    {
        if (AwakeNative.LockWorkStation()) return true;
        CanLock = false;
        return false;
    }

    /// While the lock screen (or a UAC prompt's secure desktop) is up, the input desktop
    /// cannot be opened or switched to from the user's session.
    private static bool InputDesktopIsLocked()
    {
        var desk = AwakeNative.OpenInputDesktop(0, false, AwakeNative.DESKTOP_SWITCHDESKTOP);
        if (desk == IntPtr.Zero) return true;
        try { return !AwakeNative.SwitchDesktop(desk); }
        finally { AwakeNative.CloseDesktop(desk); }
    }
}
