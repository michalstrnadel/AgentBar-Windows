using System;
using System.Windows.Threading;
using AgentBar.Core.Awake;

namespace AgentBar.Awake;

/// Keeps chat apps from marking you Away while the PC is kept awake: after four minutes
/// without input (Teams goes Away at five), a mouse-move of zero distance. The pointer
/// does not move, nothing is clicked or typed — but it is a real input event, which is
/// what those apps watch (`GetLastInputInfo`).
///
/// Off unless switched on, and only while Keep Awake holds the PC up. Windows needs no
/// permission for `SendInput` (macOS asks for Accessibility); input into an elevated
/// window is dropped by UIPI, but the idle clock is reset all the same. Every nudge is
/// recorded in `InputIdle`, so AgentBar's own sense of whether you are away is not fooled.
public sealed class PresenceNudge
{
    private DispatcherTimer? timer;

    public bool IsRunning => timer is not null;

    public void SetRunning(bool run)
    {
        if (run && timer is null)
        {
            timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(PresenceNudgePolicy.Interval) };
            timer.Tick += (_, _) => Tick();
            timer.Start();
        }
        else if (!run && timer is not null)
        {
            timer.Stop();
            timer = null;
        }
    }

    private static void Tick()
    {
        if (!PresenceNudgePolicy.ShouldNudge(InputIdleClock.SystemSeconds(), trusted: true)) return;
        var idleBefore = InputIdleClock.Seconds();
        var input = new[]
        {
            new AwakeNative.INPUT
            {
                type = AwakeNative.INPUT_MOUSE,
                mi = new AwakeNative.MOUSEINPUT { dx = 0, dy = 0, dwFlags = AwakeNative.MOUSEEVENTF_MOVE },
            },
        };
        if (AwakeNative.SendInput(1, input, System.Runtime.InteropServices.Marshal.SizeOf<AwakeNative.INPUT>()) == 1)
            InputIdle.NoteNudge(idleBefore);
    }
}
