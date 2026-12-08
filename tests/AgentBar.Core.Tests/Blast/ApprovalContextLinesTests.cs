using AgentBar.Core.Blast;
using AgentBar.Core.Requests;
using C = AgentBar.Core.Requests.ApprovalContext;

namespace AgentBar.Core.Tests.Blast;

/// A MultiEdit shows every edit it can fit, a Write says what it does to the file,
/// and an MCP call shows its arguments (FileChangeCardTests + McpRulesTests on macOS).
public class ApprovalContextLinesTests
{
    [Fact]
    public void EveryEditOfAMultiEditIsShown()
    {
        var c = new C.Diff("a", "b", 2, new[] { new C.Edit("c", "d"), new C.Edit("e", "f") }, false);
        var t = ApprovalContextLines.Texts(c);
        Assert.Contains("edit 1 of 3", t);
        Assert.Contains("edit 3 of 3", t);
        Assert.Contains("f", t);
        Assert.DoesNotContain(t, l => l.Contains("more edit"));
    }

    [Fact]
    public void EditsTheHookDidNotSendAreCounted()
    {
        var c = new C.Diff("a", "b", 6, new[] { new C.Edit("c", "d") }, false);
        Assert.Equal("+5 more edits", ApprovalContextLines.Texts(c)[^1]);
    }

    [Fact]
    public void ReplaceAllIsSaid()
    {
        var t = ApprovalContextLines.Texts(new C.Diff("foo", "bar", 0, Array.Empty<C.Edit>(), true));
        Assert.Equal("every occurrence in the file", t[0]);
    }

    [Fact]
    public void AWriteSaysWhetherItMakesOrReplaces()
    {
        Assert.Equal("new file · 42 lines", new C.WriteTarget(false, null, 42).Text);
        Assert.Equal("replaces 120 lines with 42", new C.WriteTarget(true, 120, 42).Text);
        Assert.Equal("overwrites the file · 1 line", new C.WriteTarget(true, null, 1).Text);
        Assert.Equal("3 lines", new C.WriteTarget(null, null, 3).Text);
        var t = ApprovalContextLines.Texts(new C.Write("x", new C.WriteTarget(false, null, 1)));
        Assert.Equal("new file · 1 line", t[0]);
    }

    [Fact]
    public void ALongCommandIsCutAndSaysSo()
    {
        var t = ApprovalContextLines.Texts(new C.Bash("1\n2\n3\n4\n5\n6\n7"));
        Assert.Equal(5, t.Count);
        Assert.Equal("… (+3 more lines)", t[^1]);
    }

    [Fact]
    public void AnMcpCallShowsItsArguments()
    {
        var lines = ApprovalContextLines.ArgumentLines("""{"repo":"a/b","body":"line one\nline two","n":3}""");
        Assert.Equal(new[] { "body: line one line two", "n: 3", "repo: a/b" }, lines);
        Assert.False(ApprovalContextLines.HasArguments("{}"));
        Assert.False(ApprovalContextLines.HasArguments("  \n"));
        // Cut at 4 KB by the hook, so no longer JSON: shown as it came.
        Assert.Equal(new[] { "{", "  \"q\": \"abc" }, ApprovalContextLines.ArgumentLines("{\n  \"q\": \"abc"));
    }

    [Fact]
    public void ANestedArgumentIsCompactWithSortedKeys()
    {
        var lines = ApprovalContextLines.ArgumentLines("""{"o":{"b":1,"a":[true,null]}}""");
        Assert.Equal(new[] { "o: {\"a\":[true,null],\"b\":1}" }, lines);
    }

    [Fact]
    public void APairIsSlidTogether()
    {
        var a = new string('x', 60) + "maxAge else";
        var b = new string('x', 60) + "Self.maxAge else";
        var lines = new[]
        {
            new ApprovalContextLines.Line(a, ApprovalContextLines.Kind.Del, (60, 66)),
            new ApprovalContextLines.Line(b, ApprovalContextLines.Kind.Add, (60, 71)),
        };
        var starts = ApprovalContextLines.WindowStarts(lines, 40);
        Assert.Equal(starts[0], starts[1]);
    }
}
