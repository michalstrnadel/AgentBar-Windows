using System.Text;
using System.Text.Json;
using AgentBar.Core.Blast;
using AgentBar.Core.Requests;

namespace AgentBar.Core.Tests.Blast;

/// Allow all alike: the same tool, the whole same input and the same directory —
/// and only the requests that were on screen when the click landed.
public class ApprovalBatchTests
{
    private static ApprovalRequest Request(string session, string tool = "Bash", string input = """{"command":"npm test"}""",
                                           string cwd = "/tmp/proj", int hookPid = 2, int ts = 100)
    {
        var json = $$"""
        {"sessionId":"{{session}}","agent":"claude","toolName":"{{tool}}","display":"{{tool}}: npm test",
         "toolInputPretty":{{JsonSerializer.Serialize(input)}},"cwd":{{JsonSerializer.Serialize(cwd)}},"pid":1,"hookPid":{{hookPid}},"ts":{{ts}}}
        """;
        return ApprovalRequest.FromBytes("batch.json", Encoding.UTF8.GetBytes(json))!;
    }

    [Fact]
    public void TheSameRequestInThreeSessionsIsOneGroup()
    {
        var a = Request("a", hookPid: 2, ts: 100);
        var b = Request("b", hookPid: 3, ts: 101);
        var c = Request("c", hookPid: 4, ts: 99);
        var group = ApprovalBatch.Alike(a, new[] { a, b, c });
        Assert.Equal(3, group.Count);
        Assert.Equal("c", group[0].SessionId);   // oldest first
    }

    [Fact]
    public void ADifferentInputToolOrDirectoryIsNotTheSameRequest()
    {
        var a = Request("a");
        var force = Request("b", input: """{"command":"npm test --force"}""", hookPid: 3);
        var other = Request("c", cwd: "/tmp/other", hookPid: 4);
        var edit = Request("d", tool: "Edit", hookPid: 5);
        Assert.Single(ApprovalBatch.Alike(a, new[] { a, force, other, edit }));
    }

    [Fact]
    public void ADirectoryFromTheSessionCountsWhenTheRequestHasNone()
    {
        var a = Request("a", cwd: "");
        var b = Request("b", cwd: "", hookPid: 3);
        var dirs = new Dictionary<string, string> { ["a"] = "/tmp/x", ["b"] = "/tmp/x" };
        Assert.Equal(2, ApprovalBatch.Alike(a, new[] { a, b }, r => dirs.GetValueOrDefault(r.SessionId, "")).Count);
        // With no directory at all there is no telling where it would run: never batched.
        Assert.Single(ApprovalBatch.Alike(a, new[] { a, b }));
    }

    [Fact]
    public void PlansNeverBatch()
    {
        var a = Request("a", tool: "ExitPlanMode");
        var b = Request("b", tool: "ExitPlanMode", hookPid: 3);
        Assert.Null(ApprovalBatch.Key(a));
        Assert.Single(ApprovalBatch.Alike(a, new[] { a, b }));
    }

    [Fact]
    public void OnlyWhatWasShownAndIsStillWaitingIsAnswered()
    {
        var a = Request("a", hookPid: 2);
        var b = Request("b", hookPid: 3);
        var late = Request("c", hookPid: 4);
        var shown = new[] { a.Identity, b.Identity };
        // b was answered in its terminal meanwhile; c arrived after the button was drawn.
        var now = ApprovalBatch.StillPending(shown, new[] { a, late });
        Assert.Equal(new[] { "a" }, now.Select(r => r.SessionId));
    }

    [Fact]
    public void TwoSpellingsOfOneWindowsFolderAreTwoBatches()
    {
        // A batch one too small costs a click; one too big answers what was not read.
        var a = Request("a", cwd: @"C:\work");
        var b = Request("b", cwd: @"c:\WORK", hookPid: 3);
        Assert.Single(ApprovalBatch.Alike(a, new[] { a, b }));
    }

    [Fact]
    public void TheTitleCounts() => Assert.Equal("Allow all 3", ApprovalBatch.Title(3));
}
