using System.Text;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Tests;

/// When an agent was working, read from Claude Code's transcript, and the stretches
/// AgentBar records itself.
public class WorkSpansTests
{
    private static string Line(string type, string at, string content, bool meta = false) =>
        $"{{\"type\":\"{type}\",\"timestamp\":\"2026-10-07T{at}Z\",\"message\":{{\"role\":\"{type}\",\"content\":{content}}}{(meta ? ",\"isMeta\":true" : "")}}}";

    private const string Prompt = "\"fix the bug\"";
    private const string Step = """[{"type":"tool_use","name":"Bash"}]""";
    private const string Result = """[{"type":"tool_result","content":"ok"}]""";

    /// An absolute path on this platform, escaped for a JSON string.
    private static string Abs(string rel) => Path.Combine(Path.GetTempPath(), "r", rel);
    private static string J(string s) => s.Replace("\\", "\\\\");

    [Fact]
    public void ATurnRunsFromThePromptToItsLastStep()
    {
        var r = WorkSpans.Claude(new[]
        {
            Line("user", "10:00:00", Prompt), Line("assistant", "10:00:20", Step),
            Line("user", "10:01:00", Result),      // a tool result is not a prompt
            Line("assistant", "10:03:00", Step), Line("user", "11:00:00", Prompt), Line("assistant", "11:02:00", Step),
        });
        Assert.Equal(2, r.Prompts.Count);
        Assert.Equal(2, r.Spans.Count);
        Assert.Equal(180, r.Spans[0].Seconds);
        Assert.Equal(120, r.Spans[1].Seconds);
    }

    [Fact]
    public void ALongSilenceInsideATurnIsWaitingNotWork()
    {
        var r = WorkSpans.Claude(new[]
        {
            Line("user", "10:00:00", Prompt), Line("assistant", "10:01:00", Step),
            // twenty minutes on a permission prompt
            Line("assistant", "10:21:00", Step), Line("assistant", "10:22:00", Step),
        });
        Assert.Equal(2, r.Spans.Count);
        Assert.Equal(120, r.Spans.Sum(s => s.Seconds));
    }

    [Fact]
    public void MetaLinesAndUnstampedLinesAreNotPrompts()
    {
        var r = WorkSpans.Claude(new[]
        {
            Line("user", "10:00:00", Prompt, meta: true),
            """{"type":"user","message":{"role":"user","content":"no stamp"}}""",
        });
        Assert.Empty(r.Prompts);
        Assert.Empty(r.Spans);
    }

    /// Every tool call counted by name, and the files the editing ones name — read in
    /// bytes, and never out of a string the agent wrote.
    [Fact]
    public void ToolCallsAreTalliedAndEditsCollected()
    {
        var auth = Abs("App/Auth.swift");
        var neu = Abs("App/Néw.swift");
        var nbp = Abs("a.ipynb");
        var edit = $$$"""[{"type":"tool_use","id":"t1","name":"Edit","input":{"file_path":"{{{J(auth)}}}","old_string":"{\"type\":\"tool_use\",\"name\":\"Fake\"}","new_string":"b"}}]""";
        var two = $$$"""[{"type":"text","text":"x"},{"type":"tool_use","id":"t2","name":"Bash","input":{"command":"ls"}},{"type":"tool_use","id":"t3","name":"Write","input":{"file_path":"{{{J(neu)}}}","content":"\"file_path\":\"/fake\""}}]""";
        var nb = $$$"""[{"type":"tool_use","id":"t4","name":"NotebookEdit","input":{"notebook_path":"{{{J(nbp)}}}","new_source":"x"}}]""";
        var rel = """[{"type":"tool_use","id":"t5","name":"Edit","input":{"file_path":"relative.swift"}}]""";
        var r = WorkSpans.Claude(new[]
        {
            Line("user", "10:00:00", Prompt), Line("assistant", "10:00:10", edit), Line("assistant", "10:00:20", two),
            Line("assistant", "10:00:30", nb), Line("assistant", "10:00:40", rel),
            $$$"""{"type":"assistant","isSidechain":true,"timestamp":"2026-10-07T10:00:50Z","message":{"content":[{"type":"tool_use","id":"t6","name":"Edit","input":{"file_path":"{{{J(Abs("side.swift"))}}}"}}]}}""",
        });
        Assert.Equal(new Dictionary<string, int> { ["Edit"] = 2, ["Bash"] = 1, ["Write"] = 1, ["NotebookEdit"] = 1 }, r.Tools);
        Assert.Equal(new[] { auth, neu, nbp }, r.Edits.Select(e => e.Path));
        Assert.Equal(1_791_367_210, r.Edits[0].Ts);
        Assert.Single(r.Spans);   // the tally does not disturb the stretches
    }

    /// The scan carries its counts between reads, so a transcript that grew is read from
    /// where it stopped without counting the old calls twice.
    [Fact]
    public void TheTallySurvivesAnIncrementalRead()
    {
        using var home = new TempDir("ws");
        var cwd = Path.Combine(Path.GetTempPath(), "tally-proj");
        var dir = home.Sub(Path.Combine(".claude", "projects", WeightReader.Slugify(cwd)));
        var path = Path.Combine(dir, "tally.jsonl");
        var call = """[{"type":"tool_use","id":"t","name":"Bash","input":{"command":"ls"}}]""";
        File.WriteAllText(path, Line("user", "10:00:00", Prompt) + "\n" + Line("assistant", "10:00:10", call) + "\n");
        var first = WorkSpans.Claude("tally", cwd, home.Path);
        Assert.NotNull(first);
        Assert.Equal(1, first!.Tools["Bash"]);
        File.AppendAllText(path, Line("assistant", "10:00:20", call) + "\n");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(2));
        Assert.Equal(2, WorkSpans.Claude("tally", cwd, home.Path)!.Tools["Bash"]);
    }

    [Fact]
    public void NearlyTouchingStretchesAreOne()
    {
        var j = WorkSpans.Joined(new WorkSpans.Span[] { new(0, 10), new(25, 40), new(100, 110) });
        Assert.Equal(new WorkSpans.Span[] { new(0, 40), new(100, 110) }, j);
    }

    [Fact]
    public void SpansRoundTripThroughTheHistoryLine()
    {
        var json = T.Json(WorkSpans.Json(new[] { new WorkSpans.Span(2, 5) }));
        Assert.Equal("[[2,5]]", json);
        Assert.Equal(new[] { new WorkSpans.Span(2, 5) }, WorkSpans.SpansFromJson(T.El(json)));
        Assert.Null(WorkSpans.SpansFromJson(T.El("\"x\"")));
        Assert.Equal(new[] { new WorkSpans.Span(10, 15) }, WorkSpans.Clipped(new[] { new WorkSpans.Span(0, 15), new WorkSpans.Span(20, 30) }, 10, 18));
    }
}

/// The transcript reader works on bytes; these hold it to what a JSON-per-line reader
/// would do, and to the cases it has to get right itself.
public class ClaudeScanTests
{
    private static WorkSpans.Read Read(params string[] lines) => WorkSpans.Claude(lines);

    [Fact]
    public void TheTopLevelTimestampWinsOverOneInsideAToolInput()
    {
        var r = Read(
            """{"type":"user","message":{"role":"user","content":"go"},"timestamp":"2026-10-07T10:00:00.000Z"}""",
            """{"type":"assistant","message":{"content":[{"type":"tool_use","input":{"timestamp":"2020-01-01T00:00:00Z"}}]},"timestamp":"2026-10-07T10:02:30.500Z"}""");
        Assert.Single(r.Prompts);
        Assert.Equal(150.5, r.Spans[0].Seconds, 6);
    }

    [Fact]
    public void QuotedTextCannotPassForStructure()
    {
        // A prompt whose text mentions a tool result is still a prompt: inside a JSON
        // string the quotes are escaped, so it cannot match the key.
        var r = Read("""{"type":"user","message":{"role":"user","content":"why is \"type\":\"tool_result\" here"},"timestamp":"2026-10-07T10:00:00Z"}""");
        Assert.Single(r.Prompts);
    }

    [Fact]
    public void SidechainLinesAreSkipped()
    {
        var r = Read(
            """{"type":"user","message":{"role":"user","content":"go"},"timestamp":"2026-10-07T10:00:00Z"}""",
            """{"isSidechain":true,"type":"assistant","message":{},"timestamp":"2026-10-07T10:04:00Z"}""",
            """{"type":"assistant","message":{},"timestamp":"2026-10-07T10:01:00Z"}""");
        Assert.Equal(60, r.Spans[0].Seconds);
    }

    [Fact]
    public void TheFastDateMatchesTheFormatter()
    {
        foreach (var s in new[] { "2026-10-07T10:00:20.123Z", "2026-02-28T23:59:59Z", "2024-02-29T12:00:00.5Z", "1999-12-31T00:00:00Z" })
        {
            var fast = WorkSpans.ClaudeScan.Iso(Encoding.UTF8.GetBytes(s));
            var slow = WeightReader.ParseISOSeconds(s);
            Assert.NotNull(fast);
            Assert.Equal(slow!.Value, fast!.Value, 6);
        }
        // Anything else goes to the formatter: an offset, here.
        Assert.Equal(WeightReader.ParseISOSeconds("2026-10-07T12:00:00Z"),
                     WorkSpans.ClaudeScan.Iso(Encoding.UTF8.GetBytes("2026-10-07T14:00:00+02:00")));
        Assert.Null(WorkSpans.ClaudeScan.Iso(Encoding.UTF8.GetBytes("yesterday")));
    }
}

/// A Claude Code row stuck on "working" after its turn ended.
public class StalledTurnTests
{
    private const string Use = """{"type":"assistant","message":{"content":[{"type":"tool_use","id":"t1","name":"Bash"}]}}""";
    private const string Result = """{"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"t1","content":"ENOSPC"}]}}""";
    private const string Prompt = """{"type":"user","message":{"content":"fix the deploy"}}""";

    [Fact]
    public void AToolWithoutItsResultIsStillRunning()
    {
        Assert.True(StalledTurn.ToolOutstanding(new[] { Prompt, Use }));
        Assert.False(StalledTurn.ToolOutstanding(new[] { Prompt, Use, Result }));
        Assert.False(StalledTurn.ToolOutstanding(new[] { Prompt }));
        Assert.False(StalledTurn.ToolOutstanding(new[] { "{\"type\":\"user\",\"mess" }));   // a torn line is not a running tool
    }

    [Fact]
    public void OnlyAQuietRowOverAQuietTranscriptWithNothingRunningIsStalled()
    {
        const double q = StalledTurn.Quiet;
        Assert.True(StalledTurn.IsStalled(true, q, q, false));
        Assert.False(StalledTurn.IsStalled(true, q, q, true));        // a long build is a tool still waiting for its result
        Assert.False(StalledTurn.IsStalled(true, q - 1, q, false));
        Assert.False(StalledTurn.IsStalled(true, q, 30, false));      // the transcript moved: the turn is alive
        Assert.False(StalledTurn.IsStalled(true, q, null, false));    // no transcript, no guess
        Assert.False(StalledTurn.IsStalled(false, q, q, false));
    }

    /// The whole check, against a transcript on disk: quiet and finished decays, a tool
    /// still out does not.
    [Fact]
    public void TheCheckReadsTheTranscriptsTail()
    {
        using var home = new TempDir("stalled");
        var cwd = Path.Combine(Path.GetTempPath(), "stalled-proj");
        var dir = home.Sub(Path.Combine(".claude-work", "projects", WeightReader.Slugify(cwd)));
        var now = T.Now;
        var row = T.Row(new { agent = "claude", state = "tool", cwd, ts = now - 3600 }, id: "stuck");

        var path = Path.Combine(dir, "stuck.jsonl");
        File.WriteAllText(path, string.Join("\n", Prompt, Use, Result) + "\n");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-1));
        Assert.True(StalledTurn.Check(row, now, home.Path));

        File.WriteAllText(path, string.Join("\n", Prompt, Use) + "\n");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-59));
        Assert.False(StalledTurn.Check(row, now, home.Path));
        // Not Claude, or not working: never read.
        Assert.False(StalledTurn.Check(row with { AgentId = "codex" }, now, home.Path));
        Assert.False(StalledTurn.Check(row with { State = SessionState.Done }, now, home.Path));
    }
}
