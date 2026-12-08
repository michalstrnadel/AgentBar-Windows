using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using AgentBar.Core.Awake;

namespace AgentBar.Awake;

/// The power plan's lid-close action, read and written through powrprof. Reading needs
/// nothing; writing is allowed for a standard user (Power Options does it without a UAC
/// prompt) unless a policy restricts the plan, which shows as ERROR_ACCESS_DENIED.
internal static class LidPlan
{
    public static Guid? ActiveScheme()
    {
        if (AwakeNative.PowerGetActiveScheme(IntPtr.Zero, out var ptr) != AwakeNative.ERROR_SUCCESS || ptr == IntPtr.Zero) return null;
        try { return Marshal.PtrToStructure<Guid>(ptr); }
        finally { AwakeNative.LocalFree(ptr); }
    }

    public static LidSleepPolicy.LidActions? Read(Guid scheme)
    {
        var sub = LidSleepPolicy.SubButtons;
        var setting = LidSleepPolicy.LidAction;
        if (AwakeNative.PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out var ac) != AwakeNative.ERROR_SUCCESS) return null;
        if (AwakeNative.PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out var dc) != AwakeNative.ERROR_SUCCESS) return null;
        return new LidSleepPolicy.LidActions(ac, dc);
    }

    /// Writes what is not null and, when `scheme` is the active plan, applies it — never
    /// switching plans: a plan the person moved away from takes the value when they come
    /// back to it. Returns the first error, or ERROR_SUCCESS.
    public static uint Write(Guid scheme, uint? ac, uint? dc)
    {
        var sub = LidSleepPolicy.SubButtons;
        var setting = LidSleepPolicy.LidAction;
        if (ac is { } a)
        {
            var e = AwakeNative.PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, a);
            if (e != AwakeNative.ERROR_SUCCESS) return e;
        }
        if (dc is { } d)
        {
            var e = AwakeNative.PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, d);
            if (e != AwakeNative.ERROR_SUCCESS) return e;
        }
        if ((ac is not null || dc is not null) && ActiveScheme() == scheme)
            return AwakeNative.PowerSetActiveScheme(IntPtr.Zero, ref scheme);
        return AwakeNative.ERROR_SUCCESS;
    }

    /// Puts the previous values back where ours are still in place. True when nothing of
    /// ours is left afterwards.
    public static bool Restore(Guid scheme, LidSleepPolicy.LidActions previous)
    {
        if (Read(scheme) is not { } current) return false;
        var (ac, dc) = LidSleepPolicy.Restore(previous, current);
        return Write(scheme, ac, dc) == AwakeNative.ERROR_SUCCESS;
    }

    /// Something of ours is still in place in `scheme`.
    public static bool StillOurs(Guid scheme, LidSleepPolicy.LidActions previous) =>
        Read(scheme) is { } current && LidSleepPolicy.Restore(previous, current) is var (ac, dc) && (ac is not null || dc is not null);
}

/// A hidden window that hears the lid switch (`GUID_LIDSWITCH_STATE_CHANGE`; Windows
/// sends the current state right after registering) and the session ending. Hidden
/// top-level, not message-only: message-only windows get no broadcasts, and
/// WM_ENDSESSION is one. It needs its thread to pump messages — the UI thread in the app,
/// the watcher's own loop in the watcher.
internal sealed class LidSwitch : IDisposable
{
    private const uint WM_QUERYENDSESSION = 0x0011;
    private const uint WM_ENDSESSION = 0x0016;
    private static int classCount;

    private readonly AwakeNative.WndProc proc; // kept alive for as long as the window
    private IntPtr hwnd;
    private IntPtr notification;

    /// True closed, false open, null until Windows has said (a desktop never says).
    public bool? IsClosed { get; private set; }
    /// The session is ending (shutdown, restart, sign-out).
    public event Action? EndingSession;

    public LidSwitch()
    {
        proc = WndProc;
        var className = $"AgentBarLidSwitch{Environment.ProcessId}_{System.Threading.Interlocked.Increment(ref classCount)}";
        var wc = new AwakeNative.WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<AwakeNative.WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(proc),
            hInstance = AwakeNative.GetModuleHandle(null),
            lpszClassName = className,
        };
        if (AwakeNative.RegisterClassEx(ref wc) == 0) return;
        hwnd = AwakeNative.CreateWindowEx(0, className, "AgentBar lid", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
        if (hwnd == IntPtr.Zero) return;
        var guid = AwakeNative.GUID_LIDSWITCH_STATE_CHANGE;
        notification = AwakeNative.RegisterPowerSettingNotification(hwnd, ref guid, AwakeNative.DEVICE_NOTIFY_WINDOW_HANDLE);
    }

    private IntPtr WndProc(IntPtr h, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == AwakeNative.WM_POWERBROADCAST && wParam.ToInt64() == AwakeNative.PBT_POWERSETTINGCHANGE && lParam != IntPtr.Zero)
        {
            // POWERBROADCAST_SETTING: GUID PowerSetting; DWORD DataLength; UCHAR Data[].
            var setting = Marshal.PtrToStructure<Guid>(lParam);
            var length = Marshal.ReadInt32(lParam, 16);
            if (setting == AwakeNative.GUID_LIDSWITCH_STATE_CHANGE && length >= 4)
                IsClosed = Marshal.ReadInt32(lParam, 20) == 0;
            return new IntPtr(1);
        }
        if (msg == WM_ENDSESSION && wParam != IntPtr.Zero) EndingSession?.Invoke();
        if (msg == WM_QUERYENDSESSION) return new IntPtr(1);
        return AwakeNative.DefWindowProc(h, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (notification != IntPtr.Zero) AwakeNative.UnregisterPowerSettingNotification(notification);
        notification = IntPtr.Zero;
        if (hwnd != IntPtr.Zero) AwakeNative.DestroyWindow(hwnd);
        hwnd = IntPtr.Zero;
    }
}

/// The watcher: AgentBar's own executable started with `--agentbar-lid-watch …`
/// (`LidSleepPolicy.LidWatchArgs`). It is the Windows twin of the root shell loop
/// macOS starts with `pmset`, and it outlives the app on purpose: whatever happens to
/// AgentBar, the lid action comes back.
///
/// It puts the previous values back when the app's process is gone (the very process it
/// was started for — its start time is checked, so a reused pid is not mistaken for it),
/// the stop file appears, the deadline passes, or the session ends (shutdown or restart
/// would otherwise carry "Do nothing" into the next boot — macOS's TERM trap). Then, with
/// the lid closed, it carries out the action that is back, because Windows acts on the
/// lid's event, not its state.
///
/// **The host must call `TryRun(args)` first thing at startup, before any window and
/// before any single-instance check, and exit when it returns true.**
public static class LidSleepWatcher
{
    /// The host called `TryRun` at startup. Until it does, starting AgentBar's exe as a
    /// watcher would open a second AgentBar instead, so `LidSleep` refuses to start.
    public static bool Wired { get; private set; }

    /// True when `args` asked for the watcher: it has run (or refused malformed
    /// arguments) and the process should exit now.
    public static bool TryRun(string[] args)
    {
        Wired = true;
        if (args.Length == 0 || args[0] != LidSleepPolicy.WatchFlag) return false;
        // Anything it cannot read, it does not act on.
        if (LidSleepPolicy.LidWatchArgs.Parse(args) is not { } a) return true;
        try { Run(a); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ExternalException) { }
        return true;
    }

    private static void Run(LidSleepPolicy.LidWatchArgs a)
    {
        if (a.Mode == LidSleepPolicy.WatchMode.Restore)
        {
            if (LidPlan.Restore(a.Scheme, a.Previous)) DeleteMarker(a);
            return;
        }

        var parent = OpenParent(a);
        if (parent == IntPtr.Zero && a.Mode == LidSleepPolicy.WatchMode.Apply) return; // gone before it began: write nothing
        try
        {
            if (a.Mode == LidSleepPolicy.WatchMode.Apply
                && LidPlan.Write(a.Scheme, LidSleepPolicy.DoNothing, LidSleepPolicy.DoNothing) != AwakeNative.ERROR_SUCCESS)
                return;

            using var lid = new LidSwitch();
            var ending = false;
            // Inside the WM_ENDSESSION handler, not after it: once it returns, Windows may
            // end the process at any moment.
            lid.EndingSession += () =>
            {
                ending = true;
                LidPlan.Restore(a.Scheme, a.Previous);
                DeleteMarker(a);
            };
            var handles = parent != IntPtr.Zero ? new[] { parent } : Array.Empty<IntPtr>();
            while (true)
            {
                if (parent == IntPtr.Zero || ending || File.Exists(a.StopFile)
                    || DateTimeOffset.UtcNow.ToUnixTimeSeconds() >= a.Deadline)
                    break;
                var r = AwakeNative.MsgWaitForMultipleObjects((uint)handles.Length, handles, false,
                                                              (uint)LidSleepPolicy.PollSeconds * 1000, AwakeNative.QS_ALLINPUT);
                if (handles.Length > 0 && r == AwakeNative.WAIT_OBJECT_0) break; // the app is gone
                Pump();
            }

            LidPlan.Restore(a.Scheme, a.Previous);
            DeleteMarker(a);
            if (ending) return;
            Pump(); // the lid state, if it has not been read yet
            if (LidPlan.ActiveScheme() == a.Scheme && LidPlan.Read(a.Scheme) is { } now)
            {
                var onBattery = PowerSource.Reading() is { OnBattery: true };
                switch (LidSleepPolicy.ActionAfterRestore(lid.IsClosed == true, onBattery, now))
                {
                    case LidSleepPolicy.AfterRestore.Sleep: SystemSleep.Now(); break;
                    case LidSleepPolicy.AfterRestore.Hibernate: SystemSleep.Hibernate(); break;
                }
            }
        }
        finally
        {
            if (parent != IntPtr.Zero) AwakeNative.CloseHandle(parent);
        }
    }

    private static void Pump()
    {
        while (AwakeNative.PeekMessage(out var msg, IntPtr.Zero, 0, 0, AwakeNative.PM_REMOVE))
        {
            AwakeNative.TranslateMessage(ref msg);
            AwakeNative.DispatchMessage(ref msg);
        }
    }

    /// A handle to the app's process, or zero when it is gone or the pid now belongs to
    /// another process.
    private static IntPtr OpenParent(LidSleepPolicy.LidWatchArgs a)
    {
        var h = AwakeNative.OpenProcess(AwakeNative.SYNCHRONIZE | AwakeNative.PROCESS_QUERY_LIMITED_INFORMATION, false, a.Pid);
        if (h == IntPtr.Zero) return IntPtr.Zero;
        if (AwakeNative.GetProcessTimes(h, out var created, out _, out _, out _) && created == a.ParentStartTicks) return h;
        AwakeNative.CloseHandle(h);
        return IntPtr.Zero;
    }

    /// The marker goes only when it is the one for this session.
    private static void DeleteMarker(LidSleepPolicy.LidWatchArgs a)
    {
        try
        {
            if (LidSleepPolicy.Marker.Parse(File.ReadAllText(a.MarkerFile)) is { } m && m.Scheme == a.Scheme && m.Previous == a.Previous)
                File.Delete(a.MarkerFile);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// The app's own process start time, in FILETIME ticks, for the watcher's check.
    internal static long OwnStartTicks()
    {
        using var self = Process.GetCurrentProcess();
        return AwakeNative.GetProcessTimes(self.Handle, out var created, out _, out _, out _) ? created : 0;
    }
}
