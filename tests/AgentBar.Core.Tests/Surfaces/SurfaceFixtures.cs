using AgentBar.Core.Agents;
using AgentBar.Core.Requests;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;

namespace AgentBar.Core.Tests.Surfaces;

internal static class S
{
    public static Session Make(string id, SessionState state, string agent = "claude", string entrypoint = "cli",
                               string label = "", string termProgram = "WindowsTerminal", string url = "", double ts = 0)
        => new()
        {
            Id = id, AgentId = agent, State = state, Entrypoint = entrypoint, Label = label,
            TermProgram = termProgram, Url = url, Ts = ts == 0 ? Session.UnixNow() : ts, Cwd = "C:\\repo", Project = "repo",
        };

    public static ApprovalRequest Request(string file, string session, string tool = "Bash", double ts = 100,
                                          ApprovalContext? context = null, string display = "npm test", string cwd = "C:\\repo")
        => new()
        {
            FileName = file, SessionId = session, ToolName = tool, Ts = ts, Display = display, Context = context,
            Cwd = cwd, ToolInputPretty = "{\"command\":\"npm test\"}",
        };

    public static ApprovalRequest Question(string file, string session, bool multi = false, int count = 1)
        => Request(file, session, tool: "AskUserQuestion", context: new ApprovalContext.Question(
            Enumerable.Range(0, count).Select(i => new ApprovalContext.QuestionItem($"Pick {i}?", "H",
                new[] { new ApprovalContext.Option("A", "first"), new ApprovalContext.Option("B", "") }, multi)).ToList()));
}

/// Records every platform call; answers what each test sets.
internal sealed class FakePlatform : ISurfacePlatform
{
    public List<string> Calls { get; } = new();
    public bool Trusted { get; set; } = true;
    public bool TabTargetable { get; set; }
    public string? LandIn { get; set; } = "tab-1";

    public void OpenAgent(Agent agent, IReadOnlyList<Session> sessions) => Calls.Add($"open:{agent.Id}");
    public void OpenUrl(string url) => Calls.Add($"url:{url}");
    public void FocusSession(Session session, Action<string?>? done = null)
    {
        Calls.Add($"focus:{session.Id}");
        done?.Invoke(LandIn);
    }
    public bool CanTargetTab(string termProgram) => TabTargetable;
    public bool KeystrokeTrusted => Trusted;
    public void RequestKeystrokeAccess() => Calls.Add("grant");
    public void SendKeystrokes(Session session, IReadOnlyList<ushort> keys, string? landedIn = null)
        => Calls.Add($"keys:{session.Id}:{string.Join(",", keys)}:{landedIn ?? "-"}");
    public void Log(string message) => Calls.Add("log");
}
