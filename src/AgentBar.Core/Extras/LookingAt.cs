using AgentBar.Core.Sessions;

namespace AgentBar.Core.Extras;

/// Which sessions the person is looking at right now: the session's own window in front,
/// while they are at the keyboard. A cue or a toast for one of those says what the
/// screen already says, so `SoundCenter` and `Notifier` leave them out.
///
/// Only what can be known without guessing. macOS reads the front tab's tty from iTerm2
/// and Terminal; no Windows host says which of its tabs is in front, so a window that
/// hosts tabs (Windows Terminal, VS Code, …) or more than one live session is unknown —
/// and unknown is "not looking": a cue is never dropped on a guess. What is left is the
/// plain console window, one session per window, which the process tree does identify.
public static class LookingAt
{
    /// How long without input before the person is no longer "looking".
    public const double AtKeyboard = 30;

    /// One session's window, as the app found it: a handle, and whether that kind of
    /// window can hold more than one tab.
    public readonly record struct Window(long Handle, bool Tabbed);

    public static HashSet<string> Ids(IReadOnlyList<Session> sessions, bool enabled, double humanIdle,
                                      long foreground, Func<Session, Window?> windowOf)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (!enabled || humanIdle >= AtKeyboard || foreground == 0) return seen;
        var candidates = sessions.Where(s => s.Pid > 0 && s.State != SessionState.Idle && s.Entrypoint != "cloud").ToList();
        var windows = candidates.Select(s => (s, w: windowOf(s))).Where(x => x.w is { Handle: not 0 }).ToList();
        foreach (var (s, w) in windows)
        {
            if (w!.Value.Handle != foreground || w.Value.Tabbed) continue;
            // Two live sessions in one window are two tabs or two panes: which one is in
            // front is not known.
            if (windows.Count(x => x.w!.Value.Handle == foreground) > 1) continue;
            seen.Add(s.Id);
        }
        return seen;
    }
}
