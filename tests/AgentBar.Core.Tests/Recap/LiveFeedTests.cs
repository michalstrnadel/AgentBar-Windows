using AgentBar.Core.Recap;
using Xunit;
using Item = AgentBar.Core.Recap.LiveFeed.Item;

namespace AgentBar.Core.Tests.Recap;

/// Over the shoulder: the current turn's tools and words, from the transcript's end.
public class LiveFeedTests
{
    private static Item Tool(string n, string a) => new Item.Tool(n, a);
    private static Item Said(string t) => new Item.Said(t);

    [Fact]
    public void TheCurrentTurnOnlyNewestLast()
    {
        var feed = LiveFeed.Items(new[]
        {
            """{"type":"user","message":{"role":"user","content":"old task"}}""",
            """{"type":"assistant","message":{"content":[{"type":"tool_use","name":"Read","input":{"file_path":"/a/Old.swift"}}]}}""",
            """{"type":"user","message":{"role":"user","content":[{"type":"text","text":"fix the tests"}]}}""",
            """{"type":"assistant","message":{"content":[{"type":"text","text":"Let me look."},{"type":"tool_use","name":"Read","input":{"file_path":"/x/Session.swift"}}]}}""",
            """{"type":"user","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"t","content":"ok"}]}}""",
            """{"type":"user","isMeta":true,"message":{"role":"user","content":"<system-reminder>x</system-reminder>"}}""",
            """{"type":"user","message":{"role":"user","content":"<task-notification>done</task-notification>"}}""",
            """{"type":"assistant","message":{"content":[{"type":"tool_use","name":"Bash","input":{"command":"swift test\necho done"}},{"type":"tool_use","name":"TodoWrite","input":{}}]}}""",
        });
        Assert.Equal(new[] { Said("Let me look."), Tool("Read", "Session.swift"), Tool("Bash", "swift test") }, feed);
    }

    [Fact]
    public void EachToolSaysItsArgument()
    {
        Assert.Equal(Tool("Grep", "isWorking"), LiveFeed.Tool("Grep", T.El(new { pattern = "isWorking" })));
        Assert.Equal(Tool("WebFetch", "docs.example.com"), LiveFeed.Tool("WebFetch", T.El(new { url = "https://docs.example.com/a" })));
        Assert.Equal(Tool("Agent", "find auth code"), LiveFeed.Tool("Agent", T.El(new { description = "find auth code" })));
        Assert.Equal(Tool("create_issue", ""), LiveFeed.Tool("mcp__github__create_issue", T.El("{}")));
        Assert.Null(LiveFeed.Tool("TaskUpdate", T.El("{}")));
    }

    [Fact]
    public void AWindowsPathSaysItsFileName()
    {
        Assert.Equal(Tool("Edit", "Session.cs"), LiveFeed.Tool("Edit", T.El(new { file_path = @"C:\repo\src\Session.cs" })));
        Assert.Equal(Tool("Write", "a.ipynb"), LiveFeed.Tool("Write", T.El(new { notebook_path = "/n/a.ipynb" })));
        Assert.Null(LiveFeed.Tool("", null));
    }

    // MARK: - Peek at output

    private const string Prompt = """{"type":"user","message":{"role":"user","content":"run it"}}""";

    private static string Bash(string id, string cmd) =>
        ("{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"tool_use\",\"id\":\"" + (id) + "\",\"name\":\"Bash\",\"input\":{\"command\":\"" + (cmd) + "\"}}]}}");

    private static string Result(string id, string content, bool error = false) =>
        ("{\"type\":\"user\",\"message\":{\"role\":\"user\",\"content\":[{\"type\":\"tool_result\",\"tool_use_id\":\"" + (id) + "\",\"is_error\":" + ((error ? "true" : "false")) + ",\"content\":" + (content) + "}]}}");

    [Fact]
    public void OutputIsMatchedToItsCommandById()
    {
        var feed = LiveFeed.FeedOf(new[]
        {
            Prompt,
            Bash("a", "ls"), Bash("b", "make"),
            // Results arrive out of order; each finds its own call.
            Result("b", "\"built\\n\""), Result("a", "\"one\\ntwo\""),
        });
        Assert.Equal(new[] { Tool("Bash", "ls"), Tool("Bash", "make") }, feed.Items);
        // The newest command with a result wins, not the newest result line.
        Assert.Equal(new LiveFeed.Output(new[] { "built" }, false, 1), feed.Output);
    }

    [Fact]
    public void NoResultNoOutput()
    {
        Assert.Null(LiveFeed.FeedOf(new[] { Prompt, Bash("a", "sleep 9") }).Output);
        Assert.Null(LiveFeed.FeedOf(new[] { Prompt, Bash("a", "x"), Result("zz", "\"orphan\"") }).Output);
    }

    [Fact]
    public void BlockContentAndStringContentReadAlike()
    {
        var feed = LiveFeed.FeedOf(new[]
        {
            Prompt, Bash("a", "git status"),
            Result("a", """[{"type":"text","text":"On branch main"},{"type":"image","source":{}},{"type":"text","text":"nothing to commit"}]"""),
        });
        Assert.Equal(new[] { "On branch main", "nothing to commit" }, feed.Output?.Lines);
    }

    [Fact]
    public void LastThreeNonEmptyLinesWithoutEscapes()
    {
        var tail = LiveFeed.OutputTail("1\n2\n\n  \n\u001B[32m3 ok\u001B[0m\n4\t done\n\n\u001B]0;title\u00075\n\n");
        Assert.Equal(new[] { "3 ok", "4   done", "5" }, tail);
        Assert.Equal(new[] { "100%" }, LiveFeed.OutputTail("10%\r50%\r100%"));
        Assert.Empty(LiveFeed.OutputTail((System.Text.Json.JsonElement?)null));
        Assert.Equal("red", LiveFeed.StripANSI("\u001B[1;31mred\u001B[K"));
    }

    [Fact]
    public void WindowsLineEndingsAreLinesNotRedraws()
    {
        Assert.Equal(new[] { "Build succeeded.", "0 Warning(s)", "0 Error(s)" },
            LiveFeed.OutputTail("Restore\r\nBuild succeeded.\r\n0 Warning(s)\r\n0 Error(s)\r\n"));
    }

    [Fact]
    public void AFailedCommandSaysSo()
    {
        var feed = LiveFeed.FeedOf(new[] { Prompt, Bash("a", "false"), Result("a", "\"Exit code 1\"", error: true) });
        Assert.Equal(new LiveFeed.Output(new[] { "Exit code 1" }, true, 0), feed.Output);
    }

    [Fact]
    public void AResultFromAnEarlierTurnIsNotShown()
    {
        var feed = LiveFeed.FeedOf(new[]
        {
            Prompt, Bash("a", "ls"), Result("a", "\"old\""),
            """{"type":"user","message":{"role":"user","content":"now the tests"}}""",
            """{"type":"assistant","message":{"content":[{"type":"text","text":"On it."}]}}""",
            // A late result for the old call does not count either.
            Result("a", "\"late\""),
        });
        Assert.Equal(new[] { Said("On it.") }, feed.Items);
        Assert.Null(feed.Output);
    }

    [Fact]
    public void TheFeedStaysWithinSixLines()
    {
        var feed = LiveFeed.FeedOf(new[]
        {
            Prompt,
            """{"type":"assistant","message":{"content":[{"type":"text","text":"First."},{"type":"text","text":"Second."}]}}""",
            Bash("a", "make"), Result("a", "\"1\\n2\\n3\\n4\""),
            """{"type":"assistant","message":{"content":[{"type":"text","text":"Done."}]}}""",
        });
        Assert.Equal(new[] { Said("Second."), Tool("Bash", "make"), Said("Done.") }, feed.Items);
        Assert.Equal(new LiveFeed.Output(new[] { "2", "3", "4" }, false, 1), feed.Output);
        // The command scrolled off the top: its output goes with it.
        var gone = LiveFeed.FeedOf(new[]
        {
            Prompt, Bash("a", "make"), Result("a", "\"x\""),
            """{"type":"assistant","message":{"content":[{"type":"text","text":"a"},{"type":"text","text":"b"},{"type":"text","text":"c"},{"type":"text","text":"d"}]}}""",
        });
        Assert.Null(gone.Output);
    }

    [Fact]
    public void LongWordsEndAtTheLastSentence()
    {
        var text = string.Concat(Enumerable.Repeat("word ", 40)) + "First part. And this is the end.";
        Assert.Equal("And this is the end.", LiveFeed.LastWords(text));
        Assert.Equal("a b", LiveFeed.LastWords("a\nb"));
        // No sentence boundary in the last 140 characters: an ellipsis and the tail.
        var run = string.Concat(Enumerable.Repeat("x", 200));
        Assert.Equal("…" + run[60..], LiveFeed.LastWords(run));
    }

    // MARK: - Calm by default

    [Fact]
    public void TheCdAgentsPutInFrontIsLeftOut()
    {
        Assert.Equal("swift test", LiveFeed.WithoutCd("cd \"/Users/me/My Repo\" && swift test"));
        Assert.Equal("make", LiveFeed.WithoutCd("cd /a; cd b && make"));
        Assert.Equal("git status", LiveFeed.WithoutCd("cd '/x y' && git status"));
        Assert.Equal("cd /tmp", LiveFeed.WithoutCd("cd /tmp"));
        Assert.Equal("ls && cd x", LiveFeed.WithoutCd("ls && cd x"));
        Assert.Equal("dotnet test", LiveFeed.WithoutCd("cd \"C:\\Users\\me\\repo\" && dotnet test"));
        Assert.Equal(Tool("Bash", "npm test"), LiveFeed.Tool("Bash", T.El(new { command = "cd \"/r\" && npm test\nmore" })));
    }

    [Fact]
    public void CalmKeepsTheNewestStepAndWordsAndOnlyAFailure()
    {
        var items = new[] { Tool("Read", "A.swift"), Tool("Bash", "swift test"), Said("Running them."), Tool("Edit", "B.swift") };
        var ok = LiveFeed.Calm(new LiveFeed.Feed(items, new LiveFeed.Output(new[] { "a", "b", "c" }, false, 1)));
        Assert.Equal(new[] { Said("Running them."), Tool("Edit", "B.swift") }, ok.Items);
        Assert.Null(ok.Output);
        var failedLast = new[] { Said("Building."), Tool("Bash", "npm run build") };
        var bad = LiveFeed.Calm(new LiveFeed.Feed(failedLast, new LiveFeed.Output(new[] { "x", "y", "z" }, true, 1)));
        Assert.Equal(failedLast, bad.Items);
        Assert.Equal(new LiveFeed.Output(new[] { "y", "z" }, true, 1), bad.Output);
        // A failure under a step that is no longer the newest goes with it.
        var gone = LiveFeed.Calm(new LiveFeed.Feed(items, new LiveFeed.Output(new[] { "x" }, true, 1)));
        Assert.Null(gone.Output);
        Assert.True(LiveFeed.Calm(new LiveFeed.Feed(Array.Empty<Item>())).IsEmpty);
    }

    // MARK: - What the island draws (LiveFeedView)

    [Fact]
    public void LinesPutOutputUnderItsCommandAndTheNewestIsMarked()
    {
        var feed = new LiveFeed.Feed(new[] { Tool("Bash", "make"), Said("Done.") },
            new LiveFeed.Output(new[] { "1", "2" }, true, 0));
        var lines = LiveFeed.Lines(feed);
        Assert.Equal(new LiveFeed.Line[]
        {
            new LiveFeed.Line.ItemLine(Tool("Bash", "make"), false),
            new LiveFeed.Line.OutputLine("1", true),
            new LiveFeed.Line.OutputLine("2", true),
            new LiveFeed.Line.ItemLine(Said("Done."), true),
        }, lines);
        Assert.Equal(15 + 13 + 13 + 15 + 10, LiveFeed.Height(feed));
        // A box that lost room drops its oldest lines first.
        Assert.Equal(new LiveFeed.Line[]
        {
            new LiveFeed.Line.OutputLine("2", true),
            new LiveFeed.Line.ItemLine(Said("Done."), true),
        }, LiveFeed.Fitting(feed, 15 + 13 + 10));
        Assert.Equal("Right now: Bash make, failed: 1 / 2, said Done.", LiveFeed.AccessibilityLabel(feed));
    }

    // Not ported: `subagentsShareOneLine` (SubagentLine) and
    // `theModelChipOnlyWhenTwoRowsNameDifferentModels` (IslandController) test island
    // units this port does not own.

    // MARK: - Reading

    [Fact]
    public void TheTailDropsABrokenFirstLine()
    {
        using var dir = new TempDir("livefeed");
        var path = dir.File("t.jsonl", "aaaaaaaaaa\nbbbb\ncccc\n");
        Assert.Equal(new[] { "bbbb", "cccc" }, LiveFeed.Tail(path, 12));
        Assert.Equal(new[] { "aaaaaaaaaa", "bbbb", "cccc" }, LiveFeed.Tail(path));
        Assert.Empty(LiveFeed.Tail(Path.Combine(dir.Path, "missing.jsonl")));
    }
}
