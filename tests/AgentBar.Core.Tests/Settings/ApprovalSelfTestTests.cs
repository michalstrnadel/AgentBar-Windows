using System.Text.Json.Nodes;
using AgentBar.Core.Settings;

namespace AgentBar.Core.Tests.Settings;

/// Reading what `permission.js` printed the way an agent reads it. The run itself needs
/// node and a waiting human; the reading is what can go wrong quietly.
public class ApprovalSelfTestTests
{
    [Fact]
    public void AnAnswerIsReadFromTheHookOutput()
    {
        var o = ApprovalSelfTest.Interpret(
            "{\"hookSpecificOutput\":{\"hookEventName\":\"PermissionRequest\",\"decision\":{\"behavior\":\"deny\"}}}", 3, 90);
        Assert.Equal(new ApprovalSelfTest.Outcome.Answered("deny"), o);
    }

    [Fact]
    public void OutputThatIsNotAnAnswerIsAFailureNotAnAllow()
    {
        Assert.IsType<ApprovalSelfTest.Outcome.Failed>(ApprovalSelfTest.Interpret("{\"x\":1}", 3, 90));
        Assert.IsType<ApprovalSelfTest.Outcome.Failed>(ApprovalSelfTest.Interpret("not json", 3, 90));
        Assert.IsType<ApprovalSelfTest.Outcome.Failed>(
            ApprovalSelfTest.Interpret("{\"hookSpecificOutput\":{\"decision\":{\"behavior\":7}}}", 3, 90));
    }

    /// The exit code cannot tell the two silences apart; the clock can.
    [Fact]
    public void SilenceIsATimeoutOnlyWhenTheWholeWaitWasUsed()
    {
        Assert.IsType<ApprovalSelfTest.Outcome.TimedOut>(ApprovalSelfTest.Interpret("  \n", 89, 90));
        Assert.IsType<ApprovalSelfTest.Outcome.TimedOut>(ApprovalSelfTest.Silence(88, 90));
        Assert.IsType<ApprovalSelfTest.Outcome.FellThrough>(ApprovalSelfTest.Silence(1, 90));
        Assert.IsType<ApprovalSelfTest.Outcome.FellThrough>(ApprovalSelfTest.Interpret("", 87.9, 90));
    }

    [Fact]
    public void ThePayloadIsAHarmlessBashCommandInTheHome()
    {
        var o = JsonNode.Parse(ApprovalSelfTest.Payload("/h"))!;
        Assert.Equal(ApprovalSelfTest.SessionId, o["session_id"]!.GetValue<string>());
        Assert.Equal("Bash", o["tool_name"]!.GetValue<string>());
        Assert.StartsWith("echo ", o["tool_input"]!["command"]!.GetValue<string>());
        Assert.Equal("/h", o["cwd"]!.GetValue<string>());
    }

    /// The session row and request the hook wrote do not outlive the test.
    [Fact]
    public void CleanUpRemovesOnlyTheTestsFiles()
    {
        using var dir = new TempDir("agentbar-selftest");
        var row = dir.File($"state.d/{ApprovalSelfTest.SessionId}.json", "{}");
        var req = dir.File($"requests.d/{ApprovalSelfTest.SessionId}-self-test.json", "{}");
        var other = dir.File("requests.d/real-session.json", "{}");
        ApprovalSelfTest.CleanUp(dir.Path);
        Assert.False(File.Exists(row));
        Assert.False(File.Exists(req));
        Assert.True(File.Exists(other));
    }

    [Fact]
    public async Task NoNodeOrNoHookSaysSoWithoutRunningAnything()
    {
        using var dir = new TempDir("agentbar-selftest");
        var o = await ApprovalSelfTest.Run(1, node: "node", hook: Path.Combine(dir.Path, "missing.js"), @base: dir.Path);
        Assert.IsType<ApprovalSelfTest.Outcome.NoHook>(o);
        Assert.Contains("not installed", o.Line);
    }
}
