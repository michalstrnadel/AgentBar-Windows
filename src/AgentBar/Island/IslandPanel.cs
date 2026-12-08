using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using AgentBar.Core.Surfaces;

namespace AgentBar.Island;

/// The island's window (macOS `IslandPanel`): borderless, topmost, transparent outside
/// its outline, absent from the taskbar and Alt+Tab (`WS_EX_TOOLWINDOW`), and — the rule
/// the whole surface rests on — **non-activating** (`WS_EX_NOACTIVATE`): clicking a row
/// or a button never takes the keyboard from the terminal the person is typing in.
///
/// It takes the keyboard only when asked (`AcceptsKeys`): a note being typed, the
/// approval queue, a game — each opened by a deliberate act — and gives it back the
/// moment that ends. The collapsed pill is click-through (`WS_EX_TRANSPARENT`).
public sealed class IslandPanel : Window
{
    private IntPtr _hwnd;
    private bool _acceptsKeys;
    private bool _clickThrough;

    public IslandPanel()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = true;
        Title = "AgentBar Island";
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            ApplyStyles();
        };
    }

    public IntPtr Handle => _hwnd;

    /// While false the window never activates — a click on it leaves the keyboard where
    /// it was. Set true only for the length of a deliberate keyboard session.
    public bool AcceptsKeys
    {
        get => _acceptsKeys;
        set
        {
            if (_acceptsKeys == value) return;
            _acceptsKeys = value;
            ApplyStyles();
        }
    }

    /// The collapsed pill floats over whatever the frontmost window keeps at its top
    /// edge (tab strips, title bars); a pill that eats those clicks is worse than none.
    public bool ClickThrough
    {
        get => _clickThrough;
        set
        {
            if (_clickThrough == value) return;
            _clickThrough = value;
            ApplyStyles();
        }
    }

    private void ApplyStyles()
    {
        if (_hwnd == IntPtr.Zero) return;
        var ex = GetWindowLong(_hwnd, GWL_EXSTYLE);
        ex |= WS_EX_TOOLWINDOW | WS_EX_TOPMOST;
        ex = _acceptsKeys ? ex & ~WS_EX_NOACTIVATE : ex | WS_EX_NOACTIVATE;
        ex = _clickThrough ? ex | WS_EX_TRANSPARENT | WS_EX_LAYERED : ex & ~WS_EX_TRANSPARENT;
        SetWindowLong(_hwnd, GWL_EXSTYLE, ex);
    }

    /// The keyboard, for a note, the queue or a game: the window becomes active and the
    /// foreground window it took the keys from is remembered, to hand them back.
    public IntPtr TakeKeys()
    {
        var from = GetForegroundWindow();
        AcceptsKeys = true;
        if (!IsVisible) Show();
        Activate();
        SetForegroundWindow(_hwnd);
        return from == _hwnd ? IntPtr.Zero : from;
    }

    /// The keyboard back to the window that had it (unless a click already sent the
    /// person somewhere else — `to` is zero then).
    public void ReleaseKeys(IntPtr to)
    {
        AcceptsKeys = false;
        if (to != IntPtr.Zero && IsWindow(to)) SetForegroundWindow(to);
    }

    /// Places the panel in device pixels, without activating it.
    public void Place(int x, int y, int width, int height)
    {
        if (_hwnd == IntPtr.Zero) return;
        SetWindowPos(_hwnd, HWND_TOPMOST, x, y, width, height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOACTIVATE = 0x0010, SWP_SHOWWINDOW = 0x0040;

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
}

/// A monitor as the island sees it: its device name (the id `IslandScreen` pins), its
/// work area in device pixels, and its scale.
public sealed record IslandMonitor(string Id, string Name, Int32Rect WorkPx, Int32Rect BoundsPx, double Scale, bool Primary)
{
    /// The work area in DIPs of this monitor — `IslandGeometry` works in these.
    public IslandRect WorkDip => new(WorkPx.X / Scale, WorkPx.Y / Scale, WorkPx.Width / Scale, WorkPx.Height / Scale);
}

/// Which monitors there are and where the pointer is (macOS `IslandScreen`'s platform
/// half; the choice itself is Core's `IslandScreen`).
public static class IslandMonitors
{
    public static IReadOnlyList<IslandMonitor> All()
    {
        var list = new List<IslandMonitor>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (h, _, _, _) =>
        {
            if (Describe(h) is { } m) list.Add(m);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    public static IslandMonitor? UnderPointer()
    {
        if (!GetCursorPos(out var pt)) return null;
        return Describe(MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST));
    }

    /// The pointer in device pixels.
    public static Point? Pointer() => GetCursorPos(out var pt) ? new Point(pt.X, pt.Y) : null;

    private static IslandMonitor? Describe(IntPtr h)
    {
        if (h == IntPtr.Zero) return null;
        var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        if (!GetMonitorInfo(h, ref info)) return null;
        var scale = GetDpiForMonitor(h, 0, out var dpiX, out _) == 0 ? dpiX / 96.0 : 1.0;
        var w = info.rcWork;
        var b = info.rcMonitor;
        return new IslandMonitor(info.szDevice, FriendlyName(info.szDevice),
            new Int32Rect(w.Left, w.Top, w.Right - w.Left, w.Bottom - w.Top),
            new Int32Rect(b.Left, b.Top, b.Right - b.Left, b.Bottom - b.Top),
            scale, (info.dwFlags & 1) != 0);
    }

    private static string FriendlyName(string device)
    {
        var d = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
        return EnumDisplayDevices(device, 0, ref d, 0) && d.DeviceString.Length > 0 ? d.DeviceString : device.TrimStart('\\', '.');
    }

    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevices(string device, uint index, ref DISPLAY_DEVICE dd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT pt);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);
}
