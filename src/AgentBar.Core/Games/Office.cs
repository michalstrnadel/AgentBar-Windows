using AgentBar.Core.Mascot;

namespace AgentBar.Core.Games;

/// **The office**: the island opened into a room with a desk for each session on
/// screen, everyone at work in the pose they are in right now. Not a game — it
/// keeps no score — but it opens and closes like one (`GameChoice.Office`), so
/// it is a break by the same rules: only on a click, Esc gives the keys back, and
/// its clock runs only while it is looked at.
///
/// Pure on purpose, like `ClawdScene`: who sits where, what each one is seen
/// doing, where a click on a desk leads and when the office steps aside are all
/// worked out here from the sessions, so they can be read and tested without a
/// view. `OfficeView` only draws it.
public static class Office
{
    /// More than this and the rest are a "+N" — the room has no more desks.
    public const int MaxDesks = 8;
    public const int Columns = 2;
    public const int Rows = 4;

    /// The room, in the view's points (origin bottom left): the wall along the
    /// top, the footer along the bottom, the desks in between.
    public static readonly (double Width, double Height) Size = (432, 470);
    public const double WallHeight = 50;
    public const double FooterHeight = 38;
    public const double Margin = 12;
    public const double Gap = 8;

    /// A rectangle in the room's points, origin bottom left, y up (CGRect's sense).
    public readonly record struct Rect(double X, double Y, double Width, double Height)
    {
        public double MinX => X;
        public double MinY => Y;
        public double MaxX => X + Width;
        public double MaxY => Y + Height;
        public double MidX => X + Width / 2;
        public double MidY => Y + Height / 2;

        public bool Contains(double px, double py) => px >= MinX && px < MaxX && py >= MinY && py < MaxY;
        public bool Contains(Rect r) => r.MinX >= MinX && r.MaxX <= MaxX && r.MinY >= MinY && r.MaxY <= MaxY;
        public bool Intersects(Rect r) => r.MinX < MaxX && r.MaxX > MinX && r.MinY < MaxY && r.MaxY > MinY;
        public Rect Inset(double dx, double dy) => new(X + dx, Y + dy, Width - 2 * dx, Height - 2 * dy);
    }

    /// One session as the office reads it — primitives, so the office does not
    /// depend on how the host models a session. `Scene` input comes from the same
    /// fields (`ClawdSceneInput`). `AgentName` is the display name ("Codex"; the
    /// row's own `agent_name` for an agent AgentBar does not know); `SubagentLines`
    /// are the helpers' one-line descriptions for the desk's tooltips
    /// (`SubagentLine.text` on macOS), worked out by the host.
    public sealed record Seat(
        string Id,
        string AgentId,
        string Project,
        MascotState State,
        string Label,
        IReadOnlyList<string> Activity,
        double Ts,
        int SubagentCount = 0,
        bool Sweating = false,
        string AgentName = "",
        IReadOnlyList<string>? SubagentLines = null)
    {
        /// What a desk is called: the project, or the agent when there is none.
        public string DisplayName => string.IsNullOrEmpty(Project) ? AgentName : Project;

        public ClawdSceneInput SceneInput => new(State, Label, Activity, Ts, Sweating);
    }

    /// One desk and who sits at it.
    /// `Scene`: what Clawd is drawn doing; for every other agent, only whether its
    /// mark moves (working), raises a sign (waiting) or rests.
    public sealed record Desk(string SessionId, string AgentId, string Project, MascotState State,
                              ClawdScene Scene, int Subagents, Rect Rect)
    {
        /// A permission or a question: the hand is up.
        public bool HandRaised => State.WaitsOnHuman();
    }

    public sealed record Layout(IReadOnlyList<Desk> Desks, int Overflow)
    {
        public static readonly Layout Empty = new(Array.Empty<Desk>(), 0);

        public bool Equals(Layout? other)
            => other is not null && Overflow == other.Overflow && Desks.SequenceEqual(other.Desks);

        public override int GetHashCode() => HashCode.Combine(Desks.Count, Overflow);
    }

    /// The sessions in the order they come (the island's: whatever needs the
    /// person first), the first `MaxDesks` at desks, row by row from the top left.
    public static Layout LayoutFor(IReadOnlyList<Seat> sessions, double now)
    {
        var desks = sessions.Take(MaxDesks).Select((s, i) =>
            new Desk(s.Id, s.AgentId, s.Project, s.State, Scene(s, now), s.SubagentCount, DeskRect(i))).ToList();
        return new Layout(desks, Math.Max(0, sessions.Count - MaxDesks));
    }

    /// Desk `index`'s cell: two to a row, the first row just under the wall.
    public static Rect DeskRect(int index)
    {
        var w = Math.Floor((Size.Width - Margin * 2 - Gap) / Columns);
        var h = Math.Floor((Size.Height - WallHeight - FooterHeight) / Rows);
        int col = index % Columns, row = index / Columns;
        return new Rect(Margin + col * (w + Gap), Size.Height - WallHeight - (row + 1) * h, w, h);
    }

    /// What a session is seen doing at its desk. Waiting on the person is the hand
    /// up — the amber "!" for an approval, the blue "?" for a question — whatever
    /// it was doing before; a finished turn is asleep. A working session does
    /// what `ClawdScene` says, except that at a desk "nothing more specific" is
    /// typing, not walking.
    public static ClawdScene Scene(Seat s, double now)
    {
        switch (s.State)
        {
            case MascotState.Permission: return ClawdScene.Approve;
            case MascotState.Question: return ClawdScene.Ask;
            case MascotState.Done or MascotState.Idle or MascotState.Error: return ClawdScene.Sleep;
            default:
                var scene = ClawdScenes.Scene(s.SceneInput, now);
                return scene == ClawdScene.Walk ? ClawdScene.Type : scene;
        }
    }

    /// Where a click on a desk leads.
    /// `ShowRequest`: the hand is up — the office closes onto the island's rows,
    /// with that request in them. Never a focus: focusing a waiting session hands
    /// its request back to the terminal (`AgentActions.focus` writes `defer`), and
    /// a click on a picture must not answer anything.
    /// `Focus`: everyone else — their terminal comes forward and the office closes.
    public enum TargetKind { ShowRequest, Focus }

    public readonly record struct Target(TargetKind Kind, string SessionId)
    {
        public static Target ShowRequest(string sessionId) => new(TargetKind.ShowRequest, sessionId);
        public static Target Focus(string sessionId) => new(TargetKind.Focus, sessionId);
    }

    public static Target TargetFor(Desk desk)
        => desk.HandRaised ? Target.ShowRequest(desk.SessionId) : Target.Focus(desk.SessionId);

    /// The desk under (x, y), room points, if any.
    public static Desk? DeskAt(double x, double y, Layout layout)
        => layout.Desks.FirstOrDefault(d => d.Rect.Contains(x, y));

    /// Whether the office steps aside, given the waiting keys when it opened and
    /// now (the island's waiting keys: `req:<file>` and `ses:<id>`).
    ///
    /// Unlike a game it does **not** step aside for a session already at a desk
    /// that starts waiting — its hand going up is the signal, and the pill still
    /// turns amber — nor for that session's request. Something new from a session
    /// the office has no desk for steps it aside, as it does a game.
    public static bool Yields(IReadOnlySet<string> before, IReadOnlySet<string> now,
                              IReadOnlySet<string> seated, IReadOnlyDictionary<string, string> requestSessions)
    {
        return now.Where(k => !before.Contains(k)).Any(key =>
        {
            if (key.StartsWith("ses:", StringComparison.Ordinal)) return !seated.Contains(key[4..]);
            if (key.StartsWith("req:", StringComparison.Ordinal)
                && requestSessions.TryGetValue(key[4..], out var session))
                return !seated.Contains(session);
            return true;
        });
    }

    /// What a desk says under it.
    public static string StateWord(Desk desk, string label) => desk.State switch
    {
        MascotState.Permission => "waits on you",
        MascotState.Question => "has a question",
        MascotState.Done => "done",
        MascotState.Idle => "idle",
        MascotState.Error => "stopped on an error",
        _ => string.IsNullOrEmpty(label) ? (desk.State == MascotState.Thinking ? "thinking" : "working") : label,
    };
}
