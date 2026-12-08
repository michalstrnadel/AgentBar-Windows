namespace AgentBar.Core.Surfaces;

/// Where on screen a session's app is, so Clawd can look at the session that is
/// waiting on the person rather than at nothing (macOS `SessionWindow`). It knows the
/// app's frontmost window, not the tab: honest enough for a glance, and all there is to
/// know without asking for anything — `EnumWindows`, the owning pid and `GetWindowRect`
/// need no permission (a window's title is never read).
///
/// The choice of window is pure (`Frontmost`), so it is tested on lists written in the
/// test. The live half (`App/Surfaces/SessionWindow.cs`) asks the window manager off the
/// UI thread, at most once every `MaxAge` per session, and answers from what it last
/// heard.
public static class SessionWindow
{
    /// One top-level window as `EnumWindows` lists it, front to back. `Bounds` is in
    /// physical screen pixels, origin at the top left of the primary monitor, y down —
    /// the space the pointer is in too.
    public readonly record struct Window(int Pid, bool Visible, bool Minimized, bool Cloaked, bool Owned,
                                         (double X, double Y, double W, double H) Bounds);

    /// Anything smaller is a tray flyout, a tooltip or a sliver of a window being
    /// dragged — not the app's window.
    public const double MinSide = 80;
    public const double MaxAge = 2;

    /// Whether `w` counts as an app's window at all: visible, not minimised, not
    /// cloaked (on another virtual desktop, or a suspended UWP frame), not owned by
    /// another window (a dialog or a panel), and big enough to be a window.
    public static bool IsNormal(Window w) =>
        w.Visible && !w.Minimized && !w.Cloaked && !w.Owned
        && w.Bounds.W >= MinSide && w.Bounds.H >= MinSide;

    /// The topmost normal window `pid` owns. The list is front to back, as
    /// `EnumWindows` gives it, so the first that qualifies is the one on top.
    public static (double X, double Y, double W, double H)? Frontmost(int pid, IReadOnlyList<Window> windows)
    {
        foreach (var w in windows)
            if (w.Pid == pid && IsNormal(w)) return w.Bounds;
        return null;
    }

    /// The middle of `bounds`. Windows counts y down for windows and the pointer
    /// alike, so unlike macOS there is no flip.
    public static (double X, double Y) Centre((double X, double Y, double W, double H) bounds) =>
        (bounds.X + bounds.W / 2, bounds.Y + bounds.H / 2);

    /// The window to look at for a session whose process is `pid`: the nearest process
    /// at or above it that owns a normal window (the agent runs under a shell under the
    /// terminal), and that process's frontmost window.
    public static (double X, double Y)? CentreFor(int pid, IReadOnlyList<Window> windows, Func<int, int?> parent)
    {
        if (pid <= 0) return null;
        var host = ProcessAncestry.HostPid(pid, parent, p => Frontmost(p, windows) is not null);
        return host is { } h && Frontmost(h, windows) is { } b ? Centre(b) : null;
    }
}
