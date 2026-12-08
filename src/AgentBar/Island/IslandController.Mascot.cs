using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;
using AgentBar.Surfaces;

namespace AgentBar.Island;

/// The island's share of Clawd's personality (`IslandMascot`): the look on every
/// pointer poll, the sparkle, confetti or carry-in on a store tick, and the launch's
/// one hello. Only the pill's mark is ever looked from; the open panel's marks are
/// poked, and wired in `IslandRowView`.
public sealed partial class IslandController
{
    private static IslandMascot Personality => IslandMascot.Shared;

    private void StartMascot()
    {
        Personality.Renderer = _mascot;
        // The hello, once the pill has settled. The pill as it is at that moment
        // decides, once for the whole launch.
        var settle = new DispatcherTimer { Interval = TimeSpan.FromSeconds(0.4) };
        settle.Tick += (_, _) =>
        {
            settle.Stop();
            if (!_started) return;
            Personality.Greet(pillVisible: _panel.IsVisible && !_host.Hidden,
                              collapsed: _host.Current == IslandHost.Mode.Collapsed,
                              flashing: _host.Flash is not null,
                              redraw: RedecoratePill);
        };
        settle.Start();
    }

    private void StopMascot()
    {
        Personality.EndGreeting();
        Personality.Rest();
    }

    private void RedecoratePill()
    {
        if (_started && _host.Current == IslandHost.Mode.Collapsed && !_host.Hidden) _pill.Redecorate();
    }

    /// The eyes ride the pointer poll rather than a loop of their own, and only look
    /// from a pill that is on screen and showing its mark. A session waiting on the
    /// person is worth a look of its own: its app's window (`SessionWindow`).
    private void LookAround()
    {
        if (_host.Flash is not null) { Personality.Rest(); return; }
        if (IslandMonitors.Pointer() is not { } pointer) return;
        var scale = _monitor?.Scale is > 0 and var s ? s : 1;
        var looking = _panel.IsVisible && _host.Current == IslandHost.Mode.Collapsed && !_host.Hidden;
        (double X, double Y)? mark = looking && _pill.MarkCentreOnScreen() is { } m ? (m.X / scale, m.Y / scale) : null;
        (double X, double Y)? target = null;
        if (mark is not null
            && _host.VisibleSessions.FirstOrDefault(x => x.State.WaitsOnHuman() && x.Pid > 0) is { } waiting
            && SessionWindowCache.Shared.CentreOf(waiting) is { } c)
            target = (c.X / scale, c.Y / scale);
        if (Personality.Look((pointer.X / scale, pointer.Y / scale), mark, target)) RedecoratePill();
    }

    /// Inside the pill or not at all: an open panel, a flash or a hidden pill lets the
    /// finish pass unmarked.
    private void MascotCue(IReadOnlyList<Session> sessions, bool arrived)
    {
        var cue = Personality.Observe(sessions);
        var inPill = _started && _host.Current == IslandHost.Mode.Collapsed && _host.Flash is null
                     && !_host.Hidden && _panel.IsVisible;
        if (!inPill) return;
        if (cue == IslandMascot.Cue.Confetti) _pill.Mark.Confetti();
        else if (cue == IslandMascot.Cue.Sparkle) _pill.Mark.Celebrate();
        else if (arrived && IslandMascot.Plays) _pill.Mark.CarryIn();
    }
}
