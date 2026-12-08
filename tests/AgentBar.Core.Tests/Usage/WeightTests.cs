using AgentBar.Core.Sessions;
using AgentBar.Core.Usage;

namespace AgentBar.Core.Tests.Usage;

/// What a session cost. Every test here is really the same test: the number has to be
/// the agent's own, or there has to be no number.
public sealed class WeightTests : IDisposable
{
    private readonly TempDir _dir = new("agentbar-weight");
    private string Dir => _dir.Path;
    public void Dispose() => _dir.Dispose();

    // MARK: - Claude Code

    private string Transcript(string sessionId, string root = ".claude", string project = "-tmp-AgentBar", params string[] lines) =>
        _dir.File(Path.Combine(root, "projects", project, sessionId + ".jsonl"), string.Join("\n", lines) + "\n");

    private static string AssistantLine(string id, long input, long output, long cacheWrite = 0, long cacheRead = 0) =>
        "{\"type\":\"assistant\",\"timestamp\":\"2026-09-16T12:00:00.000Z\",\"message\":{\"id\":\"" + id + "\",\"usage\":"
        + "{\"input_tokens\":" + input + ",\"output_tokens\":" + output + ","
        + "\"cache_creation_input_tokens\":" + cacheWrite + ",\"cache_read_input_tokens\":" + cacheRead + "}}}";

    /// One assistant message spans several transcript lines — one per content block —
    /// each repeating the same `usage` object verbatim.
    [Fact]
    public void LinesSharingAMessageIdAreCountedOnce()
    {
        Transcript("s1", lines: new[]
        {
            AssistantLine("msg_1", 10, 20, 5, 1_000),
            AssistantLine("msg_1", 10, 20, 5, 1_000),
            AssistantLine("msg_2", 1, 2),
        });
        var w = WeightReader.Claude("s1", "/tmp/AgentBar", Dir)!.Value;
        Assert.Equal(11, w.Input);
        Assert.Equal(22, w.Output);
        Assert.Equal(5, w.CacheWrite);
        Assert.Equal(1_000, w.CacheRead);
        Assert.Equal("claude-transcript", w.Source);
    }

    [Fact]
    public void TheShownTotalLeavesCacheReadsOut()
    {
        var w = new Weight(1_330, 622_024, 1_453_897, 220_795_232);
        Assert.Equal(2_077_251, w.Total);
    }

    [Fact]
    public void NonUsageLinesAndATornTailAreIgnored()
    {
        var body = "{\"type\":\"user\",\"message\":{\"content\":\"hi\"}}\n"
            + AssistantLine("m", 7, 3) + "\n"
            + "{\"type\":\"assistant\",\"message\":{\"id\":\"m2\",\"usa";
        _dir.File(".claude/projects/-tmp-AgentBar/s2.jsonl", body);
        var w = WeightReader.Claude("s2", "/tmp/AgentBar", Dir)!.Value;
        Assert.Equal(7, w.Input);
        Assert.Equal(3, w.Output);
    }

    [Fact]
    public void AnyClaudeRootIsSearchedNotJustTheThreeFamiliarOnes()
    {
        Transcript("s3", ".claude-science", lines: new[] { AssistantLine("m", 5, 5) });
        Assert.Equal(10, WeightReader.Claude("s3", "/tmp/AgentBar", Dir)?.Total);
    }

    [Fact]
    public void ATranscriptIsFoundEvenWhenTheProjectSlugDoesNotMatch()
    {
        Transcript("s4", project: "-somewhere-else", lines: new[] { AssistantLine("m", 5, 5) });
        Assert.Equal(10, WeightReader.Claude("s4", "/tmp/AgentBar", Dir)?.Total);
    }

    [Fact]
    public void NoTranscriptMeansNoNumberRatherThanZero() =>
        Assert.Null(WeightReader.Claude("nope", "/tmp/AgentBar", Dir));

    [Theory]
    [InlineData("/Users/me/src/My App", "-Users-me-src-My-App")]
    [InlineData("/tmp/a.b", "-tmp-a-b")]
    [InlineData(@"C:\src\My App", "C--src-My-App")]
    public void SlugsFollowClaudesOwnRule(string path, string want) => Assert.Equal(want, WeightReader.Slugify(path));

    /// Appended lines are read incrementally: the second read adds only the new message.
    [Fact]
    public void AnAppendedTranscriptIsReadFromWhereItLeftOff()
    {
        var p = Transcript("s5", lines: new[] { AssistantLine("m1", 1, 1) });
        Assert.Equal(2, WeightReader.Claude("s5", "/tmp/AgentBar", Dir)?.Total);
        File.AppendAllText(p, AssistantLine("m1", 1, 1) + "\n" + AssistantLine("m2", 3, 3) + "\n");
        Assert.Equal(8, WeightReader.Claude("s5", "/tmp/AgentBar", Dir)?.Total);
    }

    // MARK: - Codex

    private void Rollout(string id, params (long input, long cached, long output)[] usages)
    {
        var lines = new List<string> { "{\"type\":\"session_meta\",\"payload\":{\"id\":\"" + id + "\",\"cwd\":\"/tmp\"}}" };
        foreach (var u in usages)
            lines.Add("{\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":{"
                + "\"total_token_usage\":{\"input_tokens\":" + u.input + ",\"cached_input_tokens\":" + u.cached + ","
                + "\"cache_write_input_tokens\":0,\"output_tokens\":" + u.output + ",\"total_tokens\":0}}}}");
        _dir.File($".codex/sessions/2026/09/16/rollout-2026-09-16T11-51-27-{id}.jsonl", string.Join("\n", lines) + "\n");
    }

    [Fact]
    public void TheLastTokenCountWinsBecauseItIsAlreadyCumulative()
    {
        Rollout("01a0aa0e", (10, 0, 1), (60, 40, 5), (125_900, 106_496, 812));
        var w = WeightReader.Codex("codex-01a0aa0e", Path.Combine(Dir, ".codex"))!.Value;
        Assert.Equal(19_404, w.Input);
        Assert.Equal(106_496, w.CacheRead);
        Assert.Equal(812, w.Output);
        Assert.Equal("codex-rollout", w.Source);
    }

    [Fact]
    public void AnIdThatMatchesNoRolloutProducesNoWeight()
    {
        Rollout("01a0aa0e", (10, 0, 1));
        Assert.Null(WeightReader.Codex("codex-99999", Path.Combine(Dir, ".codex")));
    }

    [Fact]
    public void ARolloutWithNoTokenCountsProducesNoWeight()
    {
        Rollout("empty");
        Assert.Null(WeightReader.Codex("codex-empty", Path.Combine(Dir, ".codex")));
    }

    // MARK: - Copilot

    private string CopilotDB(params (string session, long input, long output, long cacheWrite, long cacheRead)[] rows)
    {
        var b = _dir.Sub("copilot");
        using var db = Sqlite.OpenForWriting(Path.Combine(b, "session-store.db"));
        Assert.NotNull(db);
        Assert.True(Sqlite.Exec(db!, """
            CREATE TABLE assistant_usage_events (
                id INTEGER PRIMARY KEY AUTOINCREMENT, session_id TEXT NOT NULL,
                model TEXT NOT NULL, input_tokens INTEGER, output_tokens INTEGER,
                cache_read_tokens INTEGER, cache_write_tokens INTEGER, total_nano_aiu INTEGER,
                created_at TEXT);
            """));
        foreach (var r in rows)
            Assert.True(Sqlite.Exec(db!, $"""
                INSERT INTO assistant_usage_events
                  (session_id, model, input_tokens, output_tokens, cache_read_tokens, cache_write_tokens, total_nano_aiu, created_at)
                VALUES ('{r.session}', 'gpt-5.6', {r.input}, {r.output}, {r.cacheRead}, {r.cacheWrite}, 7, '2026-09-16T12:00:00.000Z');
                """));
        return b;
    }

    [Fact]
    public void CopilotSumsTheRowsForOneSession()
    {
        var b = CopilotDB(("s-a", 100, 10, 5, 1_000), ("s-a", 200, 20, 5, 2_000), ("s-b", 999, 99, 9, 9));
        var w = WeightReader.Copilot("s-a", b)!.Value;
        Assert.Equal(300, w.Input);
        Assert.Equal(30, w.Output);
        Assert.Equal(10, w.CacheWrite);
        Assert.Equal(3_000, w.CacheRead);
        Assert.Equal("copilot-db", w.Source);
    }

    [Fact]
    public void ASessionWithNoRowsProducesNoWeight()
    {
        var b = CopilotDB(("s-a", 1, 1, 1, 1));
        Assert.Null(WeightReader.Copilot("unknown", b));
    }

    [Fact]
    public void NoDatabaseProducesNoWeight() => Assert.Null(WeightReader.Copilot("s-a", Path.Combine(Dir, "nope")));

    /// The day is a local day computed as a UTC range, not a string prefix.
    [Fact]
    public void CopilotSpendCountsOneLocalDay()
    {
        var b = CopilotDB(("s-a", 100, 10, 5, 1_000), ("s-a", 200, 20, 5, 2_000));
        var spend = WeightReader.CopilotSpendOn(new DateTimeOffset(2026, 9, 16, 15, 0, 0, TimeSpan.Zero), TimeZoneInfo.Utc, b)!.Value;
        Assert.Equal(2, spend.Events);
        Assert.Equal(340, spend.Tokens);
        Assert.Equal(14, spend.NanoAIU);
        var other = WeightReader.CopilotSpendOn(new DateTimeOffset(2026, 9, 17, 15, 0, 0, TimeSpan.Zero), TimeZoneInfo.Utc, b)!.Value;
        Assert.Equal(0, other.Events);
    }

    [Fact]
    public void UtcStampMatchesTheColumnsShape() =>
        Assert.Equal("2026-09-16T19:36:51.160Z", WeightReader.UtcStamp(new DateTimeOffset(2026, 9, 16, 21, 36, 51, 160, TimeSpan.FromHours(2))));

    // MARK: - The seven that publish nothing

    [Theory]
    [InlineData("gemini")] [InlineData("antigravity")] [InlineData("cursor")]
    [InlineData("qwen")] [InlineData("opencode")] [InlineData("devin")]
    public void AgentsWithNothingOnDiskReportNothing(string agent) => Assert.Null(WeightReader.Read(agent, "x", "/tmp"));

    // MARK: - Numbers and lines out of somebody else's file

    [Fact]
    public void ATokenCountTooBigForAnIntIsNoCountAtAll()
    {
        Transcript("big", lines: new[]
        {
            "{\"type\":\"assistant\",\"timestamp\":\"2026-09-16T12:00:00.000Z\",\"message\":{\"id\":\"m1\",\"usage\":"
                + "{\"input_tokens\":1e19,\"output_tokens\":20}}}",
        });
        var w = WeightReader.Claude("big", "/tmp/AgentBar", Dir);
        Assert.Equal(20, w?.Output);
        Assert.Equal(0, w?.Input);
    }

    [Fact]
    public void ARolloutFullOfNonsenseIsReadOrRefused()
    {
        foreach (var text in new[]
        {
            "{\"payload\":{\"type\":\"token_count\",\"info\":{\"total_token_usage\":{\"input_tokens\":1e19,\"output_tokens\":5}}}}",
            "{\"payload\":{\"type\":\"token_count\",\"info\":{\"total_token_usage\":{\"input_tokens\":\"lots\"}}}}",
            "{\"payload\":{\"type\":\"token_count\",\"info\":{\"total_token_usage\":[1,2,3]}}}",
            "{\"payload\":{\"type\":\"token_count\",\"info\":null}}",
            "token_count but not JSON at all",
            "",
        })
        {
            var w = WeightReader.CodexRollout(text);
            Assert.True(w is null || w.Value.Output >= 0);
        }
    }

    [Fact]
    public void MoreCacheThanInputFloorsAtZero()
    {
        var w = WeightReader.CodexRollout("{\"payload\":{\"type\":\"token_count\",\"info\":{\"total_token_usage\":"
            + "{\"input_tokens\":10,\"cached_input_tokens\":99,\"output_tokens\":7}}}}")!.Value;
        Assert.Equal(0, w.Input);
        Assert.Equal(99, w.CacheRead);
        Assert.Equal(7, w.Output);
    }

    [Fact]
    public void ATornLineCostsOnlyItself()
    {
        Transcript("torn", lines: new[]
        {
            AssistantLine("m1", 10, 20),
            "{\"type\":\"assistant\",\"message\":{\"id\":\"m2\",\"usage\":{\"input_tok",
            AssistantLine("m3", 1, 2),
        });
        var w = WeightReader.Claude("torn", "/tmp/AgentBar", Dir)!.Value;
        Assert.Equal(11, w.Input);
        Assert.Equal(22, w.Output);
    }

    [Fact]
    public void WeightRoundTripsThroughItsJson()
    {
        var w = new Weight(1, 2, 3, 4, "x");
        var back = Weight.FromJson(T.El(T.Json(w.Json())));
        Assert.Equal(w, back);
        Assert.Null(Weight.FromJson(T.El("[1]")));
    }

    [Theory]
    [InlineData(999, "999")] [InlineData(45_600, "46k")] [InlineData(1_234_567, "1.2M")]
    public void CompactNumbers(long n, string want) => Assert.Equal(want, UsageCenter.Compact(n));
}
