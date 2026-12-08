using AgentBar.Core.Sessions;

namespace AgentBar.Core.Recap;

/// **Replay Last Turn…** on a row's right-click menu: the only way, with Your
/// Day's Share menu, that a replay opens — a click, never a link or a turn
/// ending (CLAUDE.md rule 2).
///
/// The pure half of macOS's `ReplayMenu`: which rows get the item, what it says,
/// and what it replays. The WPF side builds a `MenuItem` from each spec and, on
/// its click, calls `WrapWindow.ShowReplay(spec.Subject)`. Nothing here opens
/// anything.
public static class ReplayMenu
{
    /// What a click on the item does: the session's last turn, or Your Day's longest run.
    public const string ReplayAction = "replay";
    public const string ReplayLongestAction = "replayLongest";

    /// One menu row. `Icon` names the macOS SF Symbol (`play.rectangle`); the WPF
    /// side picks its own glyph. `Subject` is what to replay when it is clicked.
    public sealed record Item(string Title, bool Enabled, string Action, string Tooltip, string Icon,
                              ReplayTurn.Subject Subject);

    /// Replays read Claude Code's transcript, which says when each step happened.
    public static bool CanReplay(Session s) =>
        s.AgentId == "claude" && s.Entrypoint != "cloud" && s.Id.Length > 0;

    /// The row menu's item for a session, or null when it has none.
    public static Item? ItemFor(Session s) =>
        CanReplay(s)
            ? new Item("Replay Last Turn…", true, ReplayAction,
                       "Watch this session's last turn played back as a little level, in Your Day's window.",
                       "play.rectangle", new ReplayTurn.Subject(s.Id, s.Cwd, s.Project, s.AgentId))
            : null;

    /// The items to append to a session row's right-click menu (after a separator
    /// when the menu already has rows): none, or "Replay Last Turn…".
    public static IReadOnlyList<Item> Items(Session s) =>
        ItemFor(s) is { } item ? new[] { item } : Array.Empty<Item>();

    /// Your Day's Share menu: the longest run, replayed from the turn under way
    /// when it began. Only Claude Code's transcript says when each step happened.
    public static IReadOnlyList<Item> Items(DayWrap w)
    {
        if (w.Longest is not { } l || l.Agent != "claude" || l.SessionId.Length == 0) return Array.Empty<Item>();
        return new[]
        {
            new Item("Replay the Longest Run…", true, ReplayLongestAction,
                     "Watch the turn that ran longest played back as a little level.", "play.rectangle",
                     new ReplayTurn.Subject(l.SessionId, l.Cwd, l.Project, By: l.From > 0 ? l.From + 1 : null)),
        };
    }
}
