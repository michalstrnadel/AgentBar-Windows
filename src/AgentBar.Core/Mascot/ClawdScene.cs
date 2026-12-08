namespace AgentBar.Core.Mascot;

/// What Clawd is seen doing while a Claude session works, chosen from what the
/// session reports and never made up: a book when it reads, a hammer when it runs
/// a command. Pure on purpose — the clock is passed in, so every choice can be
/// read and tested without a timer. The pictures are `ClawdSceneArt`'s; when to
/// cut from one to the next is `MascotReel`'s.
public enum ClawdScene
{
    /// Nothing more specific is known — a tool AgentBar has no picture for.
    Walk,
    Think, Type, Read, Search, Hammer, Web, Delegate, Compact,
    /// A test run, and three failed calls in a row (`SessionSignals`).
    Test, Sweat,
    /// Waiting on the human, not working — the mascot driver picks these from the
    /// state itself: a permission request, a question, and a long quiet.
    Approve, Ask, Sleep,
    /// A turn that ended in an error, held for a moment (`SadFor`) before rest.
    Sad,
}

/// What `ClawdScenes.Scene` reads from a session — primitives, so this does not
/// depend on how the host models a session.
/// `Sweating`: the session's signals say three failed calls in a row, recently
/// (`SessionSignals.sweating(now:)` on macOS) — the host works that out.
public sealed record ClawdSceneInput(
    MascotState State,
    string Label,
    IReadOnlyList<string> Activity,
    double Ts,
    bool Sweating = false)
{
    /// Compacting is a working state with the compacting label (`Session.isCompacting`).
    public bool IsCompacting => State.IsWorking() && Label == ClawdScenes.CompactingLabel;
}

/// A scene's poses, and which pose plays on each frame of its loop.
public sealed class Reel
{
    public IReadOnlyList<int> Rhythm { get; }
    public IReadOnlyList<string> Poses { get; }

    public Reel(int[] rhythm, string[] poses)
    {
        Rhythm = rhythm;
        // Raw string literals carry the file's line endings; a CRLF checkout must
        // not turn every pose one column wider.
        Poses = poses.Select(p => p.Replace("\r\n", "\n")).ToArray();
    }
}

public static class ClawdScenes
{
    public static readonly IReadOnlyList<ClawdScene> All = Enum.GetValues<ClawdScene>();

    /// `Session.compactingLabel`: what update.js writes while Claude compacts.
    public const string CompactingLabel = "Compacting…";

    /// How long the sad picture stays before the mark goes back to rest.
    public const double SadFor = 8;

    /// How long nothing has to happen before Clawd falls asleep.
    public const double SleepsAfter = 10 * 60;

    /// Asleep when no session has worked or waited on you for `SleepsAfter`.
    public static bool Asleep(double lastBusy, double now) => now - lastBusy >= SleepsAfter;

    /// After this long without a word from the session it is chewing on
    /// something, not still busy with its last tool.
    public const double Lingering = 6;

    /// `stalled`: nothing has changed in the session for a while (`Tempo`). A
    /// tool with a picture of its own keeps it — a long build is still a build —
    /// but the walk, which says only "some tool", gives way to thinking.
    public static ClawdScene Scene(ClawdSceneInput session, double now, bool stalled = false)
    {
        if (session.IsCompacting) return ClawdScene.Compact;
        if (session.State.IsWorking() && session.Sweating) return ClawdScene.Sweat;
        switch (session.State)
        {
            case MascotState.Tool:
            {
                var scene = SceneForTool(session.Label) ?? ClawdScene.Walk;
                return stalled && scene == ClawdScene.Walk ? ClawdScene.Think : scene;
            }
            case MascotState.Thinking:
                // Between two tool calls Claude is mostly going over what the last
                // one gave back, so that tool's scene holds for a while. A turn that
                // has not touched a tool yet, or a long silence, is thinking.
                if (now - session.Ts < Lingering && session.Activity.Count > 0
                    && SceneForTool(session.Activity[^1]) is { } held)
                    return held;
                return ClawdScene.Think;
            default:
                return ClawdScene.Walk;
        }
    }

    /// The tool labels scripts/hooks/claude/update.js writes (Qwen's tools map onto
    /// the same words there).
    public static ClawdScene? SceneForTool(string label) => label switch
    {
        "Editing" or "Writing" or "Noting" => ClawdScene.Type,
        "Reading" => ClawdScene.Read,
        "Searching" => ClawdScene.Search,
        "Running command" => ClawdScene.Hammer,
        "Running tests" => ClawdScene.Test,
        "Browsing web" or "Searching web" => ClawdScene.Web,
        "Delegating" => ClawdScene.Delegate,
        "Planning" => ClawdScene.Think,
        _ => null,
    };

    /// Marks that keep their colour in System mode, where everything else turns
    /// to ink: the "!" and the "?" say what the badge dot used to, and the dot was
    /// never monochrome either.
    public static IReadOnlySet<char> KeepsColour(this ClawdScene scene) => scene switch
    {
        ClawdScene.Approve => new HashSet<char> { 'y' },
        ClawdScene.Ask => new HashSet<char> { 'v' },
        _ => new HashSet<char>(),
    };

    /// Null for the walk, which plays the GIF.
    public static Reel? Reel(this ClawdScene scene) => ClawdSceneArt.ReelFor(scene);

    /// The art key of a pose: art/clawd-scene/<key>_<pose>.png.
    public static string ArtKey(this ClawdScene scene)
    {
        var name = scene.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    /// Which pose plays on frame `frame` of the scene's loop; 0 while motion is
    /// reduced (the first pose held still), null for the walk.
    public static int? PoseAt(this ClawdScene scene, int frame, bool reduceMotion = false)
    {
        var reel = scene.Reel();
        if (reel is null || reel.Rhythm.Count == 0) return null;
        if (reduceMotion) return 0;
        var i = ((frame % reel.Rhythm.Count) + reel.Rhythm.Count) % reel.Rhythm.Count;
        return reel.Rhythm[i];
    }
}
