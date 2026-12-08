using AgentBar.Core.Recap;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;

namespace AgentBar.Recap;

/// Your Day and Replay behind the surfaces' seam (`Seams.Replay`). Each member is the
/// consequence of a click on a row or a menu item: a recap that opens on a schedule, or
/// a replay that starts because a turn ended, would be a window unfolding on its own
/// (CLAUDE.md rule 2).
public sealed class RecapReplay : IReplay
{
    public static RecapReplay Shared { get; } = new();

    private RecapReplay() { }

    public bool CanReplay(Session session) => ReplayMenu.CanReplay(session);

    /// A row's **Replay Last Turn…**.
    public void ReplayLastTurn(Session session) => WrapWindow.ShowReplay(session);

    /// **Your Day…** in a menu.
    public void OpenYourDay() => WrapWindow.OpenFromMenu();
}
