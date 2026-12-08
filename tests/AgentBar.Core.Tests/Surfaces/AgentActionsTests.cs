using System.Text.Json.Nodes;
using AgentBar.Core.Requests;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;

namespace AgentBar.Core.Tests.Surfaces;

public class AgentActionsTests
{
    private static (AgentActions Actions, FakePlatform Platform, TempDir Dir) Make()
    {
        var dir = new TempDir();
        var p = new FakePlatform();
        return (new AgentActions(p, dir.Path), p, dir);
    }

    private static JsonObject? Answer(TempDir dir, string file)
        => File.Exists(Path.Combine(dir.Path, file)) ? JsonNode.Parse(File.ReadAllText(Path.Combine(dir.Path, file)))!.AsObject() : null;

    [Fact]
    public void AllowWritesTheAnswerAndFocusesNothing()
    {
        var (a, p, dir) = Make();
        using var _ = dir;
        var s = S.Make("s1", SessionState.Permission);
        Assert.True(a.Answer(new ApprovalAction(S.Request("r1.json", "s1"), "allow", s)));
        Assert.Equal("allow", (string?)Answer(dir, "r1.json")!["behavior"]);
        Assert.Empty(p.Calls);
    }

    [Fact]
    public void DenyCarriesTheCleanedNoteAndAllowNever()
    {
        var (a, _, dir) = Make();
        using var __ = dir;
        var s = S.Make("s1", SessionState.Permission);
        a.Answer(new ApprovalAction(S.Request("d.json", "s1"), "deny", s, Note: "use pnpm instead"));
        Assert.Equal("use pnpm instead", (string?)Answer(dir, "d.json")!["message"]);
        a.Answer(new ApprovalAction(S.Request("a.json", "s1"), "allow", s, Note: "smuggled"));
        Assert.Null(Answer(dir, "a.json")!["message"]);
    }

    [Fact]
    public void DeferWritesThenBringsTheTerminalForward()
    {
        var (a, p, dir) = Make();
        using var _ = dir;
        var s = S.Make("s1", SessionState.Permission);
        Assert.True(a.Answer(new ApprovalAction(S.Request("r.json", "s1"), "defer", s)));
        Assert.Equal("defer", (string?)Answer(dir, "r.json")!["behavior"]);
        Assert.Equal(new[] { "focus:s1" }, p.Calls);
    }

    [Fact]
    public void DeferOfADesktopSessionOpensTheApp()
    {
        var (a, p, dir) = Make();
        using var _ = dir;
        var s = S.Make("s1", SessionState.Permission, entrypoint: "claude-desktop");
        a.Answer(new ApprovalAction(S.Request("r.json", "s1"), "defer", s));
        Assert.Equal(new[] { "open:claude" }, p.Calls);
    }

    [Fact]
    public void AFailedWriteIsNotAnAnswer()
    {
        var p = new FakePlatform();
        using var dir = new TempDir();
        // A file where the answers folder should be: nothing can be written under it.
        var blocked = dir.File("not-a-dir", "x");
        var a = new AgentActions(p, Path.Combine(blocked, "answers"));
        var s = S.Make("s1", SessionState.Permission);
        Assert.False(a.Answer(new ApprovalAction(S.Request("r.json", "s1"), "allow", s)));
        // A defer that never reached disk must not send the person to a prompt that
        // will never reappear.
        Assert.False(a.Answer(new ApprovalAction(S.Request("r.json", "s1"), "defer", s)));
        Assert.Empty(p.Calls);
    }

    [Fact]
    public void APlanOnWindowsIsHandedOverNotTypedBlind()
    {
        // No Windows host can aim a tab, so "2" is never typed: the plan is deferred to
        // the terminal, where the dialog is.
        var (a, p, dir) = Make();
        using var _ = dir;
        var s = S.Make("s1", SessionState.Permission);
        var plan = S.Request("plan.json", "s1", tool: "ExitPlanMode");
        Assert.True(a.Answer(new ApprovalAction(plan, "allow", s)));
        Assert.Equal("defer", (string?)Answer(dir, "plan.json")!["behavior"]);
        Assert.Equal(new[] { "focus:s1" }, p.Calls);
        Assert.DoesNotContain(p.Calls, c => c.StartsWith("keys:"));
    }

    [Fact]
    public void APlanTypesTwoOnlyAfterTheTabLanded()
    {
        var (a, p, dir) = Make();
        using var _ = dir;
        p.TabTargetable = true;
        var s = S.Make("s1", SessionState.Permission);
        a.Answer(new ApprovalAction(S.Request("plan.json", "s1", tool: "ExitPlanMode"), "allow", s));
        Assert.Equal(new[] { "focus:s1", $"keys:s1:{AgentActions.PlanApproveKey}:tab-1" }, p.Calls);
        Assert.Null(Answer(dir, "plan.json"));
    }

    [Fact]
    public void APlanWhoseTabWasNotFoundIsDeferred()
    {
        var (a, p, dir) = Make();
        using var _ = dir;
        p.TabTargetable = true;
        p.LandIn = null;
        var s = S.Make("s1", SessionState.Permission);
        a.Answer(new ApprovalAction(S.Request("plan.json", "s1", tool: "ExitPlanMode"), "allow", s));
        Assert.DoesNotContain(p.Calls, c => c.StartsWith("keys:"));
        Assert.Equal("defer", (string?)Answer(dir, "plan.json")!["behavior"]);
    }

    [Fact]
    public void APlanWithoutKeystrokeAccessAsksAndAnswersNothing()
    {
        var (a, p, dir) = Make();
        using var _ = dir;
        p.TabTargetable = true;
        p.Trusted = false;
        var s = S.Make("s1", SessionState.Permission);
        Assert.False(a.Answer(new ApprovalAction(S.Request("plan.json", "s1", tool: "ExitPlanMode"), "allow", s)));
        Assert.Equal(new[] { "grant" }, p.Calls);
    }

    [Fact]
    public void TheDemoWritesNothing()
    {
        var (a, p, dir) = Make();
        using var _ = dir;
        var s = S.Make("agentbar-demo", SessionState.Permission);
        Assert.True(a.Answer(new ApprovalAction(S.Request("demo.json", "agentbar-demo"), "allow", s)));
        Assert.Null(Answer(dir, "demo.json"));
        a.Focus(s, new[] { S.Request("demo.json", "agentbar-demo") });
        Assert.Empty(p.Calls);
    }

    [Fact]
    public void FocusOfAWaitingSessionDefersFirst()
    {
        var (a, p, dir) = Make();
        using var _ = dir;
        var s = S.Make("s1", SessionState.Permission);
        a.Focus(s, new[] { S.Request("r.json", "s1") });
        Assert.Equal("defer", (string?)Answer(dir, "r.json")!["behavior"]);
        Assert.Equal(new[] { "focus:s1" }, p.Calls);
    }

    [Fact]
    public void BringForwardNeverAnswers()
    {
        var (a, p, dir) = Make();
        using var _ = dir;
        a.BringForward(S.Make("s1", SessionState.Permission));
        Assert.Empty(Directory.GetFiles(dir.Path));
        Assert.Equal(new[] { "focus:s1" }, p.Calls);
    }

    [Fact]
    public void ACloudSessionOpensItsUrlAndNeverDefers()
    {
        var (a, p, dir) = Make();
        using var _ = dir;
        var s = S.Make("c1", SessionState.Permission, entrypoint: "cloud", url: "https://cursor.com/agents/1");
        a.Focus(s, new[] { S.Request("r.json", "c1") });
        Assert.Empty(Directory.GetFiles(dir.Path));
        Assert.Equal(new[] { "url:https://cursor.com/agents/1" }, p.Calls);
    }

    [Theory]
    [InlineData("https://example.com/x", true)]
    [InlineData("http://example.com", true)]
    [InlineData("file:///C:/Windows/System32/calc.exe", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("ms-settings:", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void OnlyWebUrlsOpen(string? url, bool opens) => Assert.Equal(opens, AgentActions.OpenableCloudUrl(url));

    [Fact]
    public void KeystrokesNeverAimAtACloudRow()
    {
        Assert.False(AgentActions.MayKeystroke(S.Make("c", SessionState.Permission, agent: "codex", entrypoint: "cloud")));
        Assert.True(AgentActions.MayKeystroke(S.Make("c", SessionState.Permission, agent: "codex")));
        Assert.False(AgentActions.MayKeystroke(S.Make("c", SessionState.Permission, agent: "claude")));
    }

    [Fact]
    public void KeystrokeAllowTakesTheWindowPathOnWindows()
    {
        var (a, p, dir) = Make();
        using var _ = dir;
        a.Keystroke("allow", S.Make("x", SessionState.Permission, agent: "codex"));
        Assert.Single(p.Calls);
        Assert.StartsWith("keys:x:", p.Calls[0]);
    }

    [Fact]
    public void KeystrokeWithoutTrustAsksInstead()
    {
        var (a, p, dir) = Make();
        using var _ = dir;
        p.Trusted = false;
        a.Keystroke("allow", S.Make("x", SessionState.Permission, agent: "codex"));
        Assert.Equal(new[] { "grant" }, p.Calls);
    }

    [Fact]
    public void KeystrokeOpenFocuses()
    {
        var (a, p, dir) = Make();
        using var _ = dir;
        a.Keystroke("open", S.Make("x", SessionState.Permission, agent: "codex"));
        Assert.Equal(new[] { "focus:x" }, p.Calls);
    }

    [Fact]
    public void QuestionAnswersCarryTheLabels()
    {
        var (a, _, dir) = Make();
        using var __ = dir;
        Assert.True(a.AnswerQuestion(new[] { (IReadOnlyList<string>)new[] { "A" } }, S.Question("q.json", "s1")));
        var answers = Answer(dir, "q.json")!["answers"]!.AsArray();
        Assert.Equal("A", (string?)answers[0]![0]);
    }
}
