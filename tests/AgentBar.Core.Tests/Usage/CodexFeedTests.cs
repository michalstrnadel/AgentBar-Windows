using AgentBar.Core.Recap;
using AgentBar.Core.Sessions;
using AgentBar.Core.Usage;
using Xunit;
using Item = AgentBar.Core.Recap.LiveFeed.Item;

namespace AgentBar.Core.Tests.Usage;

/// Over the shoulder for Codex: the current turn read out of a rollout's end.
/// The lines are written for these tests in the shapes measured on Codex CLI
/// 0.92–0.157 rollouts; none is copied from a real session.
public class CodexFeedTests
{
    private static Item Tool(string n, string a) => new Item.Tool(n, a);

    /// 0.153+: calls arrive as JavaScript `exec` cells, and `item_completed` repeats
    /// them after they finish — which must not show twice.
    [Fact]
    public void CodeModeCellsInTheCurrentTurnOnly()
    {
        var feed = CodexFeed.Items(new[]
        {
            """{"timestamp":"t","type":"event_msg","payload":{"type":"task_started","turn_id":"a"}}""",
            """{"timestamp":"t","type":"response_item","payload":{"type":"custom_tool_call","name":"exec","call_id":"c0","input":"text(await tools.exec_command({cmd:\"ls old\"}))"}}""",
            """{"timestamp":"t","type":"event_msg","payload":{"type":"task_started","turn_id":"b"}}""",
            """{"timestamp":"t","type":"event_msg","payload":{"type":"item_completed","item":{"type":"UserMessage","content":[{"type":"text","text":"fix the build"}]}}}""",
            """{"timestamp":"t","type":"response_item","payload":{"type":"message","role":"user","content":[{"type":"input_text","text":"fix the build"}]}}""",
            """{"timestamp":"t","type":"response_item","payload":{"type":"message","role":"assistant","content":[{"type":"output_text","text":"I'll run the tests first."}],"phase":"commentary"}}""",
            """{"timestamp":"t","type":"response_item","payload":{"type":"reasoning","summary":[],"encrypted_content":"x"}}""",
            """{"timestamp":"t","type":"response_item","payload":{"type":"custom_tool_call","name":"exec","call_id":"c1","input":"text(await tools.exec_command({cmd:\"swift test --filter \\\"Feed\\\"\\necho ok\",yield_time_ms:1000}))"}}""",
            """{"timestamp":"t","type":"event_msg","payload":{"type":"item_completed","item":{"type":"CommandExecution","id":"call_9","command":["/bin/zsh","-lc","swift test"],"status":"completed"}}}""",
            """{"timestamp":"t","type":"response_item","payload":{"type":"custom_tool_call_output","call_id":"c1","output":[{"type":"input_text","text":"Script completed"}]}}""",
            """{"timestamp":"t","type":"response_item","payload":{"type":"custom_tool_call","name":"exec","call_id":"c2","input":"text(await tools.apply_patch(\"*** Begin Patch\\n*** Update File: /repo/Sources/App/Main.swift\\n@@\\n-a\\n+b\\n*** End Patch\"))"}}""",
            """{"timestamp":"t","type":"event_msg","payload":{"type":"item_completed","item":{"type":"FileChange","changes":{"/repo/Sources/App/Main.swift":{"type":"update"}},"status":"completed"}}}""",
            """{"timestamp":"t","type":"response_item","payload":{"type":"function_call","name":"wait","arguments":"{\"cell_id\":\"3\"}","call_id":"c3"}}""",
        });
        Assert.Equal(new[]
        {
            new Item.Said("I'll run the tests first."),
            Tool("Shell", "swift test --filter \"Feed\""),
            Tool("Edit", "Main.swift"),
        }, feed);
    }

    /// 0.92–0.106: direct function calls, a raw patch, and `user_message` as the
    /// turn's start where `task_started` does not exist yet.
    [Fact]
    public void OlderDirectCalls()
    {
        var feed = CodexFeed.Items(new[]
        {
            """{"type":"event_msg","payload":{"type":"user_message","message":"old"}}""",
            """{"type":"response_item","payload":{"type":"function_call","name":"shell_command","arguments":"{\"command\":\"ls\"}","call_id":"a"}}""",
            """{"type":"event_msg","payload":{"type":"user_message","message":"install it"}}""",
            """{"type":"event_msg","payload":{"type":"agent_message","message":"Checking first."}}""",
            """{"type":"response_item","payload":{"type":"message","role":"assistant","content":[{"type":"output_text","text":"Checking first."}]}}""",
            """{"type":"response_item","payload":{"type":"function_call","name":"exec_command","arguments":"{\"cmd\":\"brew install x\",\"workdir\":\"/w\"}","call_id":"b"}}""",
            """{"type":"response_item","payload":{"type":"web_search_call","status":"completed","action":{"type":"open_page","url":"https://example.com/docs"}}}""",
            """{"type":"response_item","payload":{"type":"custom_tool_call","name":"apply_patch","call_id":"c","input":"*** Begin Patch\n*** Add File: /w/a.txt\n+x\n*** Update File: /w/b.txt\n*** End Patch"}}""",
            """{"type":"response_item","payload":{"type":"function_call","name":"shell","arguments":"{\"command\":[\"bash\",\"-lc\",\"make\"]}","call_id":"d"}}""",
        });
        Assert.Equal(new[]
        {
            Tool("Shell", "brew install x"),
            Tool("Web", "example.com"),
            Tool("Edit", "a.txt +1"),
            Tool("Shell", "make"),
        }, feed);
    }

    [Fact]
    public void CallsSayTheirArgumentAndBookkeepingIsLeftOut()
    {
        Assert.Equal(Tool("Agent", "review deps"), CodexFeed.Call("spawn_agent", T.El(new { task_name = "review deps", message = "…" })));
        Assert.Equal(Tool("Message", "/root/review"), CodexFeed.Call("send_message", T.El(new { target = "/root/review" })));
        Assert.Null(CodexFeed.Call("wait", T.El(new { cell_id = "1" })));
        Assert.Null(CodexFeed.Call("write_stdin", T.El("{}")));
        Assert.Equal(Tool("mystery", ""), CodexFeed.Call("mystery", T.El("{}")));
        Assert.Equal(Tool("Shell", ""), CodexFeed.Call("shell", null));
    }

    [Fact]
    public void ACellWithSeveralCallsKeepsTheirOrder()
    {
        const string js = """const a = await tools.exec_command({cmd:"git status"}); await tools.write_stdin({session_id:1}); await tools.web__run({q:"x"}); const v = cmd; await tools.exec_command({cmd: v})""";
        Assert.Equal(new[] { Tool("Shell", "git status"), Tool("Web", ""), Tool("Shell", "") }, CodexFeed.Cell(js));
    }

    [Fact]
    public void AtMostFourNewestLast()
    {
        var calls = Enumerable.Range(1, 6).Select(n =>
            ("{\"type\":\"response_item\",\"payload\":{\"type\":\"function_call\",\"name\":\"exec_command\",\"arguments\":\"{\\\"cmd\\\":\\\"step " + (n) + "\\\"}\"}}"));
        var feed = CodexFeed.Items(calls);
        Assert.Equal(LiveFeed.MaxItems, feed.Count);
        Assert.Equal(Tool("Shell", "step 6"), feed[^1]);
    }

    [Fact]
    public void ARolloutIsFoundByThreadIdAndRead()
    {
        using var home = new TempDir("codexfeed");
        var day = home.Sub(Path.Combine("sessions", "2026", "10", "29"));
        var body = string.Join("\n",
            """{"type":"event_msg","payload":{"type":"task_started"}}""",
            """{"type":"response_item","payload":{"type":"function_call","name":"exec_command","arguments":"{\"cmd\":\"npm test\"}"}}""") + "\n";
        var path = Path.Combine(day, "rollout-2026-10-29T10-00-00-feed-thread.jsonl");
        File.WriteAllText(path, body);
        Assert.Equal(Path.GetFileName(path), Path.GetFileName(WeightReader.Rollout("feed-thread", home.Path)));
        Assert.Equal(new[] { Tool("Shell", "npm test") }, CodexFeed.Items(LiveFeed.Tail(path)));
        // And through the session, as the island reads it.
        var row = T.Row(new { agent = "codex", state = "tool" }, "codex-feed-thread");
        Assert.Equal(new[] { Tool("Shell", "npm test") }, LiveFeed.Read(row, codexBase: home.Path).Items);
    }

    // MARK: - Edits

    [Fact]
    public void PatchTouchesNeedATimeAndAnApplyPatch()
    {
        const string direct = """{"timestamp":"2026-10-29T10:00:00Z","type":"response_item","payload":{"type":"custom_tool_call","name":"apply_patch","input":"*** Begin Patch\n*** Update File: src/a.txt\n*** End Patch"}}""";
        // Absolute on this platform: `/abs` is relative to the drive on Windows.
        var abs = OperatingSystem.IsWindows() ? "C:/abs/b.txt" : "/abs/b.txt";
        var cell = """{"timestamp":"2026-10-29T10:00:05.500Z","type":"response_item","payload":{"type":"custom_tool_call","name":"exec","input":"await tools.apply_patch(\"*** Begin Patch\\n*** Delete File: ABS\\n*** End Patch\")"}}""".Replace("ABS", abs);
        const string noTime = """{"type":"response_item","payload":{"type":"custom_tool_call","name":"apply_patch","input":"*** Update File: c.txt\n"}}""";
        var t0 = WeightReader.ParseISOSeconds("2026-10-29T10:00:00Z")!.Value;
        Assert.Equal(new[] { new WorkSpans.Edit(t0, "src/a.txt") }, CodexFeed.PatchTouches(direct));
        Assert.Equal(new[] { new WorkSpans.Edit(t0 + 5.5, abs) }, CodexFeed.PatchTouches(cell));
        Assert.Empty(CodexFeed.PatchTouches(noTime));

        var cwd = Path.Combine(Path.GetTempPath(), "w");
        var edits = CodexFeed.Edits(new[] { direct, cell, noTime }, cwd);
        Assert.Equal(new[] { Path.Combine(cwd, "src", "a.txt"), PathText(abs) }, edits.Select(e => e.Path));
        // A relative path with no directory to read it against is left out.
        Assert.Null(CodexFeed.Resolve(new WorkSpans.Edit(1, "x.txt"), ""));
    }

    private static string PathText(string p) => AgentBar.Core.Text.PathText.Standardize(p);

    [Fact]
    public void ASessionsEditsComeFromItsWholeRollout()
    {
        using var home = new TempDir("codexedits");
        var day = home.Sub(Path.Combine("sessions", "2026", "10", "29"));
        var thread = "edits-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(Path.Combine(day, $"rollout-2026-10-29T10-00-00-{thread}.jsonl"), string.Join("\n",
            """{"timestamp":"2026-10-29T10:00:00Z","type":"response_item","payload":{"type":"custom_tool_call","name":"apply_patch","input":"*** Add File: n.txt\n"}}""",
            """{"timestamp":"2026-10-29T10:00:01Z","type":"response_item","payload":{"type":"function_call","name":"exec_command","arguments":"{}"}}"""));
        var cwd = Path.Combine(Path.GetTempPath(), "proj");
        var edits = CodexFeed.Edits("codex-" + thread, cwd, home.Path);
        Assert.Equal(new[] { Path.Combine(cwd, "n.txt") }, edits.Select(e => e.Path));
        Assert.Empty(CodexFeed.Edits("codex-nothing-here", cwd, home.Path));
    }
}
