namespace AgentBar.Core.Sessions;

/// Lifecycle state of one agent session (`Session.State` on macOS). The raw strings
/// match the hook JSON (`docs/protocol.md`, state.d).
public enum SessionState { Idle, Thinking, Tool, Permission, Question, Done, Error }

public static class SessionStateExtensions
{
    /// The state a row's `state` string names; anything unknown is `Idle`.
    public static SessionState Parse(string? raw) => raw switch
    {
        "idle" => SessionState.Idle,
        "thinking" => SessionState.Thinking,
        "tool" => SessionState.Tool,
        "permission" => SessionState.Permission,
        "question" => SessionState.Question,
        "done" => SessionState.Done,
        "error" => SessionState.Error,
        _ => SessionState.Idle,
    };

    /// The protocol's spelling.
    public static string Raw(this SessionState s) => s switch
    {
        SessionState.Idle => "idle",
        SessionState.Thinking => "thinking",
        SessionState.Tool => "tool",
        SessionState.Permission => "permission",
        SessionState.Question => "question",
        SessionState.Done => "done",
        SessionState.Error => "error",
        _ => "idle",
    };

    public static bool IsWorking(this SessionState s) => s is SessionState.Thinking or SessionState.Tool;

    /// An approval or a question is sitting in front of the human.
    public static bool WaitsOnHuman(this SessionState s) => s is SessionState.Permission or SessionState.Question;

    /// The turn is over either way; only `Done` earned the celebration.
    public static bool IsFinished(this SessionState s) => s is SessionState.Done or SessionState.Error or SessionState.Idle;

    /// Sort/priority weight: what the tray should surface first.
    public static int Priority(this SessionState s) => s switch
    {
        SessionState.Permission => 4,
        SessionState.Question => 3,
        SessionState.Thinking or SessionState.Tool => 2,
        // Above the clean finishes so a failure can't be buried under them, but below
        // live work: an errored session must never take the hero slot (or the mascot)
        // from an agent that is still going.
        SessionState.Error => 1,
        _ => 0,
    };
}
