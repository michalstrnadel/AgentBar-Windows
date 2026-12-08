using System;

namespace AgentBar.Awake;

/// Puts the PC to sleep now — "Sleep When Agents Are Done". `SetSuspendState`, the same
/// request the Start menu's Sleep makes; it needs the shutdown privilege, which every
/// interactive user holds but which starts disabled, so it is enabled first. On a
/// Modern Standby PC, which has no S3 sleep to enter, `SetSuspendState` fails; there the
/// honest equivalent is turning the display off, which is how such a PC enters standby.
public static class SystemSleep
{
    public static bool Now()
    {
        EnableShutdownPrivilege();
        if (!IsModernStandby() && AwakeNative.SetSuspendState(false, false, false)) return true;
        return AwakeNative.PostMessage(AwakeNative.HWND_BROADCAST, AwakeNative.WM_SYSCOMMAND,
                                       new IntPtr(AwakeNative.SC_MONITORPOWER), new IntPtr(2));
    }

    /// Hibernate, for the lid watcher carrying out a "Hibernate" lid action.
    public static bool Hibernate()
    {
        EnableShutdownPrivilege();
        return AwakeNative.SetSuspendState(true, false, false) || Now();
    }

    /// S0 low-power idle ("Modern Standby"): no sleep state to suspend into.
    public static bool IsModernStandby()
    {
        var caps = new byte[AwakeNative.CapsSize];
        return AwakeNative.GetPwrCapabilities(caps) && caps[AwakeNative.CapsAoAc] != 0;
    }

    /// The machine has a lid at all — a desktop has no closed-lid mode to offer.
    public static bool LidPresent()
    {
        var caps = new byte[AwakeNative.CapsSize];
        return AwakeNative.GetPwrCapabilities(caps) && caps[AwakeNative.CapsLidPresent] != 0;
    }

    private static void EnableShutdownPrivilege()
    {
        if (!AwakeNative.OpenProcessToken(AwakeNative.GetCurrentProcess(),
                AwakeNative.TOKEN_ADJUST_PRIVILEGES | AwakeNative.TOKEN_QUERY, out var token)) return;
        try
        {
            if (!AwakeNative.LookupPrivilegeValue(null, "SeShutdownPrivilege", out var luid)) return;
            var tp = new AwakeNative.TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Privilege = new AwakeNative.LUID_AND_ATTRIBUTES { Luid = luid, Attributes = AwakeNative.SE_PRIVILEGE_ENABLED },
            };
            AwakeNative.AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
        }
        finally
        {
            AwakeNative.CloseHandle(token);
        }
    }
}
