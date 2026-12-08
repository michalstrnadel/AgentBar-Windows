namespace AgentBar.Core.Mascot;

/// A session's state as the mascot logic reads it — the same seven words as a
/// state file's `state` (docs/protocol.md). Its own enum on purpose: the mascot,
/// the scenes and the office take primitives, so they never depend on how a
/// `Session` is modelled; the host maps its session onto this.
public enum MascotState { Idle, Thinking, Tool, Permission, Question, Done, Error }

public static class MascotStates
{
    public static bool IsWorking(this MascotState s) => s is MascotState.Thinking or MascotState.Tool;

    /// An approval or a question is sitting in front of the human.
    public static bool WaitsOnHuman(this MascotState s) => s is MascotState.Permission or MascotState.Question;

    /// The turn is over either way; only `done` earned the celebration.
    public static bool IsFinished(this MascotState s) => s is MascotState.Done or MascotState.Error or MascotState.Idle;

    /// The protocol's word, or null for one it does not know.
    public static MascotState? Parse(string? raw) => raw switch
    {
        "idle" => MascotState.Idle,
        "thinking" => MascotState.Thinking,
        "tool" => MascotState.Tool,
        "permission" => MascotState.Permission,
        "question" => MascotState.Question,
        "done" => MascotState.Done,
        "error" => MascotState.Error,
        _ => null,
    };
}
