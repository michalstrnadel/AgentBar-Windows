using System;
using System.Windows.Threading;
using AgentBar.Core.Sessions;

namespace AgentBar.Input;

/// Best-effort approval for agents without decision hooks (Codex, Copilot): bring the
/// session's terminal window forward, then send the agent's approval keystroke.
/// Honestly labelled in the UI as "sends keystroke" — delivery to the right tab is not
/// guaranteed (one window can host many tabs). SendInput also can't reach an elevated
/// window from a non-elevated app.
public static class KeystrokeApprover
{
    public static void Approve(Session session, IReadOnlyList<ushort> keys)
    {
        var hwnd = TerminalWindow.FindForProcess(session.Pid);
        if (hwnd == IntPtr.Zero) return; // no window located — best-effort ends here

        TerminalWindow.BringToForeground(hwnd);

        // Give the window time to come forward before typing into it (~0.7s).
        var timer = new DispatcherTimer(DispatcherPriority.Normal)
        {
            Interval = TimeSpan.FromMilliseconds(700),
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            // Never type into a window that is not the session's terminal: if it did not
            // come forward (foreground lock, a window opened meanwhile), the keys would
            // answer something else. Nothing is sent, and the terminal prompt stays.
            if (!TerminalWindow.IsForeground(hwnd)) return;
            foreach (var key in keys) Keyboard.Tap(key);
        };
        timer.Start();
    }
}
