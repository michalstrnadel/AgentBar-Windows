using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Threading;
using AgentBar.Core.Sessions;
using AgentBar.Input;
using W = AgentBar.Core.Surfaces.SessionWindow;

namespace AgentBar.Surfaces;

/// The live half of `SessionWindow` (macOS `SessionWindow.Cache`): where a session's
/// app window is on screen, asked of the window manager off the UI thread at most once
/// every `MaxAge` per session, answered from what it last heard. Physical pixels, the
/// space `GetCursorPos` reports in under per-monitor DPI awareness.
public sealed class SessionWindowCache
{
    public static SessionWindowCache Shared { get; } = new();

    private sealed record Entry((double X, double Y)? Centre, double At);
    private readonly Dictionary<string, Entry> _entries = new();
    private readonly HashSet<string> _inFlight = new();

    /// What was last heard for `session`, asking again in the background when that is
    /// older than `MaxAge`. UI thread only.
    public (double X, double Y)? CentreOf(Session session)
    {
        var now = Session.UnixNow();
        var hit = _entries.TryGetValue(session.Id, out var entry);
        if ((!hit || now - entry!.At >= W.MaxAge) && !_inFlight.Contains(session.Id))
            Refresh(session.Id, session.Pid, Dispatcher.CurrentDispatcher);
        return hit ? entry!.Centre : null;
    }

    private void Refresh(string id, int pid, Dispatcher ui)
    {
        _inFlight.Add(id);
        Task.Run(() =>
        {
            (double X, double Y)? centre = null;
            try
            {
                var parents = TerminalWindow.BuildParentMap();
                centre = W.CentreFor(pid, Windows(), p => parents.TryGetValue(p, out var parent) ? parent : null);
            }
            catch { /* no answer is an answer: the eyes look ahead */ }
            ui.BeginInvoke(() =>
            {
                _inFlight.Remove(id);
                var at = Session.UnixNow();
                _entries[id] = new Entry(centre, at);
                if (_entries.Count > 32)
                    foreach (var key in new List<string>(_entries.Keys))
                        if (_entries[key].At <= at - 60) _entries.Remove(key);
            });
        });
    }

    /// Every top-level window, front to back, as `EnumWindows` gives them.
    private static List<W.Window> Windows()
    {
        var list = new List<W.Window>();
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            var cloaked = DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int c, sizeof(int)) == 0 && c != 0;
            GetWindowRect(hwnd, out var r);
            list.Add(new W.Window((int)pid, IsWindowVisible(hwnd), IsIconic(hwnd), cloaked,
                GetWindow(hwnd, GW_OWNER) != IntPtr.Zero, (r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top)));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    // MARK: - Interop

    private const uint GW_OWNER = 4;
    private const int DWMWA_CLOAKED = 14;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);
}
