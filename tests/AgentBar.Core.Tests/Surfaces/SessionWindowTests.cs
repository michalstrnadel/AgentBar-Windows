using AgentBar.Core.Surfaces;
using G = AgentBar.Core.Mascot.MascotPersonality.Gaze;
using Pupil = AgentBar.Core.Mascot.MascotPersonality.Pupil;

namespace AgentBar.Core.Tests.Surfaces;

/// Which of an app's windows Clawd looks at when its session waits, and the gaze that
/// goes there (macOS `SessionWindowTests`).
public class SessionWindowTests
{
    private static SessionWindow.Window W(int pid, double x, double y, double w, double h,
                                          bool visible = true, bool minimized = false, bool cloaked = false, bool owned = false)
        => new(pid, visible, minimized, cloaked, owned, (x, y, w, h));

    [Fact]
    public void TheTopmostNormalWindowOfTheAppIsTheOne()
    {
        var list = new[]
        {
            W(7, 0, 0, 900, 600),                    // another app, on top
            W(42, 0, 0, 300, 300, owned: true),      // its dialog
            W(42, 0, 0, 500, 500, visible: false),   // invisible
            W(42, 0, 0, 500, 500, minimized: true),  // minimised
            W(42, 0, 0, 500, 500, cloaked: true),    // on another desktop
            W(42, 10, 10, 40, 20),                   // a sliver
            W(42, 100, 200, 800, 500),               // the window
            W(42, 0, 0, 1200, 800),                  // behind it
        };
        Assert.Equal((100.0, 200.0, 800.0, 500.0), SessionWindow.Frontmost(42, list));
        Assert.Null(SessionWindow.Frontmost(99, list));
        Assert.Null(SessionWindow.Frontmost(42, Array.Empty<SessionWindow.Window>()));
    }

    /// Windows counts y down for windows and the pointer alike: no flip.
    [Fact]
    public void TheCentreIsInScreenSpace()
    {
        Assert.Equal((200.0, 50.0), SessionWindow.Centre((100, 0, 200, 100)));
    }

    /// The agent runs under a shell under the terminal: the window is the nearest
    /// ancestor's that has one.
    [Fact]
    public void TheWindowIsTheNearestAncestorsThatHasOne()
    {
        var parents = new Dictionary<int, int> { [300] = 200, [200] = 100, [100] = 50 };
        int? Parent(int p) => parents.TryGetValue(p, out var v) ? v : null;
        var list = new[] { W(100, 0, 0, 1000, 800), W(50, 0, 0, 400, 400) };
        Assert.Equal((500.0, 400.0), SessionWindow.CentreFor(300, list, Parent));
        Assert.Null(SessionWindow.CentreFor(300, Array.Empty<SessionWindow.Window>(), Parent));
        Assert.Null(SessionWindow.CentreFor(0, list, Parent));
    }

    [Fact]
    public void TheEyesTurnTowardTheWindowWhereverItIs()
    {
        // Far away, below and to the left — no reach limit, unlike the pointer.
        Assert.Equal(new Pupil(-1, -1), G.Toward(-3000, -3000, Pupil.Ahead));
        Assert.Equal(new Pupil(1, 0), G.Toward(5000, 0, Pupil.Ahead));
        // Straight under the mark: keeps what it had.
        Assert.Equal(new Pupil(1, 0), G.Toward(1, 1, new Pupil(1, 0)));
        // Hysteresis: a diagonal just under `Engage` keeps an eye that already looks.
        var angle = Math.Asin(0.4);
        var (dx, dy) = (Math.Cos(angle) * 500, Math.Sin(angle) * 500);
        Assert.Equal(new Pupil(1, 0), G.Toward(dx, dy, Pupil.Ahead));
        Assert.Equal(new Pupil(1, 1), G.Toward(dx, dy, new Pupil(1, 1)));
    }
}
