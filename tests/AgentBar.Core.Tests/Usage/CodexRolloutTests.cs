using AgentBar.Core.Sessions;
using AgentBar.Core.Usage;
using Xunit;

namespace AgentBar.Core.Tests.Usage;

/// Context and subagents for Codex rows, out of the rollout. The lines are written
/// for these tests in the shapes measured on Codex CLI 0.153–0.157 rollouts; none
/// is copied from a real session.
public class CodexRolloutTests
{
    private static string Tokens(long last, long input = 0, long cached = 0, long total = 40_000_000, long window = 258_400) =>
        ("{\"timestamp\":\"t\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":{\"total_token_usage\":{\"input_tokens\":" + (total) + ",\"cached_input_tokens\":" + (total - 1000) + ",\"output_tokens\":5000,\"total_tokens\":" + (total + 5000) + "},\"last_token_usage\":{\"input_tokens\":" + (input) + ",\"cached_input_tokens\":" + (cached) + ",\"output_tokens\":51,\"total_tokens\":" + (last) + "},\"model_context_window\":" + (window) + "},\"rate_limits\":{\"limit_id\":\"codex\",\"primary\":{\"used_percent\":4.0,\"window_minutes\":300,\"resets_at\":1790000000}}}}");

    private static string Turn(string kind) =>
        ("{\"timestamp\":\"t\",\"type\":\"event_msg\",\"payload\":{\"type\":\"" + (kind) + "\",\"turn_id\":\"t1\"}}");

    private static string Activity(string kind, string path, long ms = 1_790_000_000_000) =>
        ("{\"timestamp\":\"t\",\"type\":\"event_msg\",\"payload\":{\"type\":\"item_completed\",\"thread_id\":\"p\",\"turn_id\":\"t1\",\"item\":{\"type\":\"SubAgentActivity\",\"id\":\"call_x\",\"kind\":\"" + (kind) + "\",\"agent_thread_id\":\"c-" + (path) + "\",\"agent_path\":\"" + (path) + "\"},\"started_at_ms\":" + (ms) + ",\"completed_at_ms\":" + (ms) + "}}");

    private const string Spawn = """{"timestamp":"t","type":"response_item","payload":{"type":"function_call","name":"spawn_agent","namespace":"collaboration","arguments":"{\"task_name\":\"core_review\",\"fork_turns\":\"none\",\"message\":\"opaque\"}"}}""";

    private static Session CodexRow() => T.Row(new { agent = "codex", state = "thinking", project = "p", label = "" }, "codex-x");

    // MARK: - Context

    /// The last request's whole size over the window — not the thread's running
    /// total, which is tens of millions, and not input plus cached, which counts
    /// the cache twice.
    [Fact]
    public void ContextIsTheLastRequestOverTheWindow()
    {
        var r = new CodexRollout(new[] { Tokens(last: 129_200, input: 129_149, cached: 120_000) });
        Assert.Equal(50, r.ContextPercent);
    }

    [Fact]
    public void TheNewestReportWinsAndANullInfoSaysNothing()
    {
        var r = new CodexRollout(new[]
        {
            Tokens(last: 25_840),
            Tokens(last: 77_520),
            """{"timestamp":"t","type":"event_msg","payload":{"type":"token_count","info":null,"rate_limits":{}}}""",
        });
        Assert.Equal(30, r.ContextPercent);
    }

    [Fact]
    public void NoReportNoWindowOrNonsenseIsNoFigure()
    {
        Assert.Null(new CodexRollout(new[] { Turn("task_started") }).ContextPercent);
        Assert.Null(new CodexRollout(new[] { Tokens(last: 1000, window: 0) }).ContextPercent);
        Assert.Null(new CodexRollout(new[] { "not json", "{\"type\":\"event_msg\"}" }).ContextPercent);
        // Over the window reads as full, never more.
        Assert.Equal(100, new CodexRollout(new[] { Tokens(last: 400_000) }).ContextPercent);
    }

    [Fact]
    public void InputPlusOutputWhenTheTotalIsMissing()
    {
        Assert.Equal(20, CodexRollout.Percent(T.El("""{"model_context_window":1000,"last_token_usage":{"input_tokens":150,"output_tokens":50}}""")));
        Assert.Null(CodexRollout.Percent(T.El("""{"model_context_window":true,"last_token_usage":{"total_tokens":10}}""")));
    }

    /// A compaction shows as the drop it is — and the drop is what resets the
    /// compacts-soon forecast.
    [Fact]
    public void ACompactionDrops()
    {
        var r = new CodexRollout(new[] { Tokens(last: 230_000), Turn("task_started"), Tokens(last: 20_000) });
        Assert.Equal(8, r.ContextPercent);
    }

    /// The gauge and the forecast are Claude's code, fed nothing Claude-specific:
    /// a Codex row whose rollout climbs turn by turn gets "compacts soon".
    [Fact]
    public void TheForecastWorksForACodexRow()
    {
        var trend = new ContextTrend();
        var row = CodexRow();
        foreach (var last in new long[] { 180_000, 196_000, 212_000 })   // 70%, 76%, 82%
        {
            row = row with { State = SessionState.Thinking };
            row = CodexRolloutReader.Apply(new CodexRollout(new[] { Tokens(last) }), row);
            trend.Observe(new[] { row });
            row = row with { State = SessionState.Done };
            trend.Observe(new[] { row });
        }
        Assert.Equal(82, row.ContextPercent);
        Assert.Equal(new ContextTrend.Forecast(2), trend.ForecastFor(row));
        Assert.NotNull(ContextGauge.Detail(row.ContextPercent, trend.ForecastFor(row)));
    }

    [Fact]
    public void ApplyLeavesWhatTheRolloutLacks()
    {
        var row = CodexRow() with { ContextPercent = 40 };
        var outRow = CodexRolloutReader.Apply(new CodexRollout(), row);
        Assert.Equal(40, outRow.ContextPercent);
        Assert.Empty(outRow.SubagentDetails);
    }

    [Fact]
    public void ApplyMergesPatchesWithTheRowsEditsNewestPerFile()
    {
        var cwd = Path.Combine(Path.GetTempPath(), "repo");
        var row = CodexRow() with
        {
            Cwd = cwd,
            Edits = new[] { new WorkSpans.Edit(5, Path.Combine(cwd, "a.txt")), new WorkSpans.Edit(1, Path.Combine(cwd, "z.txt")) },
        };
        var r = new CodexRollout(new[]
        {
            """{"timestamp":"2026-10-29T10:00:10Z","type":"response_item","payload":{"type":"custom_tool_call","name":"apply_patch","input":"*** Begin Patch\n*** Update File: a.txt\n*** Add File: b.txt\n*** End Patch"}}""",
        });
        Assert.Equal(2, r.Patches.Count);
        var outRow = CodexRolloutReader.Apply(r, row);
        var stamp = WeightReader.ParseISOSeconds("2026-10-29T10:00:10Z")!.Value;
        Assert.Equal(new[]
        {
            new WorkSpans.Edit(1, Path.Combine(cwd, "z.txt")),
            new WorkSpans.Edit(stamp, Path.Combine(cwd, "a.txt")),
            new WorkSpans.Edit(stamp, Path.Combine(cwd, "b.txt")),
        }, outRow.Edits);
    }

    // MARK: - Subagents

    [Fact]
    public void StartedSubagentsCountUntilTheyComplete()
    {
        var r = new CodexRollout(new[]
        {
            Turn("task_started"), Spawn,
            Activity("started", "/root/core_review", ms: 1_790_000_000_000),
            Activity("started", "/root/ui_review", ms: 1_790_000_005_000),
        });
        Assert.Equal(new[] { "core_review", "ui_review" }, r.Agents.Select(a => a.What));
        Assert.Equal(new[] { "agent", "agent" }, r.Agents.Select(a => a.Type));
        Assert.Equal(1_790_000_000, r.Agents[0].Since);
        r.Feed(Activity("completed", "/root/core_review"));
        Assert.Equal(new[] { "ui_review" }, r.Agents.Select(a => a.What));
        // A message to a running child is not a second child.
        r.Feed(Activity("interacted", "/root/ui_review"));
        Assert.Single(r.Agents);
    }

    /// A child sent a follow-up after it had finished is working again.
    [Fact]
    public void AFollowUpBringsAFinishedChildBack()
    {
        var r = new CodexRollout(new[]
        {
            Turn("task_started"),
            Activity("started", "/root/core_review"),
            Activity("completed", "/root/core_review"),
            Activity("interacted", "/root/core_review", ms: 1_790_000_100_000),
        });
        Assert.Equal(new[] { "core_review" }, r.Agents.Select(a => a.What));
        Assert.Equal(1_790_000_100, r.Agents[0].Since);
    }

    /// Measured: a turn can end with children it sent follow-ups to and no
    /// `completed` for any of them. Past the turn's end the file cannot tell
    /// running from abandoned, so nothing is claimed.
    [Fact]
    public void OnlyTheCurrentTurnCounts()
    {
        var started = new[] { Turn("task_started"), Activity("started", "/root/a") };
        Assert.Empty(new CodexRollout(started.Append(Turn("task_complete"))).Agents);
        Assert.Empty(new CodexRollout(started.Append(Turn("turn_aborted"))).Agents);
        Assert.Empty(new CodexRollout(started.Append(Turn("task_started"))).Agents);
    }

    [Fact]
    public void TheParentItselfAndUnknownKindsChangeNothing()
    {
        var r = new CodexRollout(new[]
        {
            Turn("task_started"),
            Activity("interacted", "/root"),            // a child talking to its parent
            Activity("started", "/root/a"),
            Activity("errored", "/root/a"),            // a kind never measured
            Spawn,                                      // the call alone is not the start
        });
        Assert.Equal(new[] { "a" }, r.Agents.Select(a => a.What));
    }

    // MARK: - Reading as the file grows

    [Fact]
    public void TheReaderFoldsOnlyWholeAppendedLines()
    {
        using var dir = new TempDir("codex-rollout");
        var path = Path.Combine(dir.Path, "rollout-x.jsonl");
        var stamp = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        void Write(string text, bool append = true)
        {
            if (append) File.AppendAllText(path, text); else File.WriteAllText(path, text);
            stamp = stamp.AddSeconds(1);
            File.SetLastWriteTimeUtc(path, stamp);
        }
        var reader = new CodexRolloutReader();
        Write(Turn("task_started") + "\n" + Tokens(last: 25_840) + "\n", append: false);
        Assert.Equal(10, reader.Read(path)?.ContextPercent);

        // Half a line: not read until its newline lands.
        var next = Tokens(last: 51_680);
        Write(next[..40]);
        Assert.Equal(10, reader.Read(path)?.ContextPercent);
        Write(next[40..] + "\n" + Activity("started", "/root/a") + "\n");
        Assert.Equal(20, reader.Read(path)?.ContextPercent);
        Assert.Single(reader.Read(path)!.Agents);

        // Replaced by a shorter file: read again from the start.
        Write(Tokens(last: 12_920) + "\n", append: false);
        Assert.Equal(5, reader.Read(path)?.ContextPercent);
        Assert.Empty(reader.Read(path)!.Agents);
    }

    [Fact]
    public void AnAdvanceNeverChangesThePriorFold()
    {
        using var dir = new TempDir("codex-rollout");
        var path = dir.File("rollout-y.jsonl", Tokens(last: 25_840) + "\n");
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var first = CodexRolloutReader.Advance(null, path)!;
        File.AppendAllText(path, Tokens(last: 51_680) + "\n");
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 1, 0, 0, 1, DateTimeKind.Utc));
        var second = CodexRolloutReader.Advance(first, path)!;
        Assert.Equal(10, first.Fold.ContextPercent);
        Assert.Equal(20, second.Fold.ContextPercent);
        Assert.Null(CodexRolloutReader.Advance(first, Path.Combine(dir.Path, "gone.jsonl")));
    }

    /// The store's seam: a local Codex row gets its rollout's figures; a cloud row, a
    /// row the mod reported for, and every other agent's row come back as they were.
    [Fact]
    public void MergeFillsLocalCodexRowsOnly()
    {
        using var home = new TempDir("codex-merge");
        var day = home.Sub(Path.Combine("sessions", "2026", "10", "29"));
        var thread = "merge-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(Path.Combine(day, $"rollout-2026-10-29T10-00-00-{thread}.jsonl"), Tokens(last: 129_200) + "\n");
        var reader = new CodexRolloutReader(home.Path, inline: true);
        var local = T.Row(new { agent = "codex", state = "thinking" }, "codex-" + thread);
        var cloud = T.Row(new { agent = "codex", state = "thinking", entrypoint = "cloud" }, "codex-" + thread);
        var claude = T.Row(new { agent = "claude", state = "thinking" }, thread);
        var merged = reader.Merge(new[] { local, cloud, claude, local with { ModSeen = true } });
        Assert.Equal(50, merged[0].ContextPercent);
        Assert.Null(merged[1].ContextPercent);
        Assert.Same(claude, merged[2]);
        Assert.Null(merged[3].ContextPercent);
        Func<IReadOnlyList<Session>, IReadOnlyList<Session>> seam = CodexRolloutReader.SharedMerge;
        Assert.NotNull(seam);
    }
}
