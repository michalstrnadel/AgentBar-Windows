using System.Text.Json;
using AgentBar.Core.Recap;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Tests.Recap;

/// The record that outlives `state.d`. Everything here goes through the real
/// `Session.FromJson` decoder rather than a hand-built value, so a change to the
/// state protocol shows up as a failing history test instead of silently writing
/// empty fields into a file nobody reads until a month later.
public sealed class HistoryStoreTests : IDisposable
{
    private readonly TempDir _dir = new("agentbar-history");

    public void Dispose() => _dir.Dispose();

    private string P(string name) => Path.Combine(_dir.Path, name);

    private static Session S(string id, string agent = "codex", string state = "done", bool started = true,
                             double ts = 1_000, double startedAt = 400, string project = "AgentBar") =>
        T.Row(new Dictionary<string, object>
        {
            ["agent"] = agent, ["state"] = state, ["started"] = started, ["ts"] = ts,
            ["started_at"] = startedAt, ["project"] = project, ["label"] = "build",
            ["cwd"] = "/tmp/" + project, ["pid"] = 4242,
        }, id);

    private static Dictionary<string, Session> By(params Session[] sessions) =>
        sessions.ToDictionary(s => s.Id, StringComparer.Ordinal);

    private static HistoryStore.Record? Line(string json) => HistoryStore.Record.FromJsonLine(json);

    private static HistoryStore.Record? RoundTrip(HistoryStore.Record r) =>
        HistoryStore.Record.FromJsonLine(r.JsonLine());

    /// What a session cost goes into its line and comes back out, rounded to a
    /// hundredth of a cent; a line without it is unmeasured, not free.
    [Fact]
    public void TheCostRoundTripsThroughTheHistoryLine()
    {
        var r = Line("""{"agent":"claude","sessionId":"s","endedAt":9}""")!;
        Assert.Null(r.CostUsd);
        Assert.False(r.Json().ContainsKey("costUsd"));
        r.CostUsd = 1.234_567;
        Assert.Equal(1.2346, RoundTrip(r)!.CostUsd);
        // Nonsense on disk reads as unmeasured.
        foreach (var bad in new[] { "-1", "1e9", "\"3\"" })
            Assert.Null(Line("""{"agent":"claude","sessionId":"s","costUsd":""" + bad + "}")?.CostUsd);
    }

    /// A session's comebacks go into its line; none, or nonsense, is no key.
    [Fact]
    public void ComebacksRoundTripThroughTheHistoryLine()
    {
        var r = Line("""{"agent":"claude","sessionId":"s","endedAt":9}""")!;
        Assert.Null(r.Comebacks);
        Assert.False(r.Json().ContainsKey("comebacks"));
        r.Comebacks = 4;
        Assert.Equal(4, RoundTrip(r)!.Comebacks);
        foreach (var bad in new[] { "0", "-2", "5000", "\"3\"" })
            Assert.Null(Line("""{"agent":"claude","sessionId":"s","comebacks":""" + bad + "}")?.Comebacks);
    }

    /// The live row's cost reaches the record written when it ends.
    [Fact]
    public void ASessionsCostIsRecordedWhenItEnds()
    {
        var s = S("costly", agent: "claude", state: "done") with { CostUsd = 4.2 };
        var records = HistoryStore.Records(By(), new[] { s }, 2_000);
        Assert.Equal(4.2, records.First().CostUsd);
    }

    /// The CLI writes the same file and spells the field `agentName`, like the
    /// other history keys; the two sides drifting apart would lose the name of
    /// every third-party agent the moment the other frontend wrote a line.
    [Fact]
    public void AGenericAgentsNameSurvivesTheHistoryLine()
    {
        var s = T.Row(new Dictionary<string, object>
        {
            ["agent"] = "aider", ["agent_name"] = "Aider", ["state"] = "done",
            ["started"] = true, ["ts"] = 1_000, ["started_at"] = 400, ["pid"] = 4242,
        }, "named");
        var record = new HistoryStore.Record(s, 2_000);
        Assert.Equal("Aider", record.Json()["agentName"]);
        var back = RoundTrip(record)!;
        Assert.Equal("Aider", back.ResolvedAgent.Name);
    }

    // MARK: - The edge

    [Fact]
    public void AFinishedTurnIsRecordedOnce()
    {
        var working = S("a", state: "thinking");
        var done = S("a", state: "done");

        var first = HistoryStore.Records(By(working), new[] { done }, 2_000);
        Assert.Single(first);
        Assert.Equal("done", first[0].State);
        Assert.Equal("codex", first[0].Agent);
        Assert.Equal("AgentBar", first[0].Project);
        // `ts` is when the session last did something; "now" is when we noticed.
        Assert.Equal(1_000, first[0].EndedAt);
        Assert.Equal(400, first[0].StartedAt);

        // The row survives in `done` for hours before pruning reaches it. Writing it
        // on each of those ticks would fill the file with one session.
        Assert.Empty(HistoryStore.Records(By(done), new[] { done }, 3_000));
    }

    /// The only end signal several agents give: the file disappears. Nothing else
    /// marks the end of a Codex or Antigravity session.
    [Fact]
    public void ASessionThatDisappearsIsRecorded()
    {
        var working = S("a", state: "tool");
        var outp = HistoryStore.Records(By(working), Array.Empty<Session>(), 2_000);
        Assert.Single(outp);
        Assert.Equal("a", outp[0].SessionId);
        Assert.Equal("tool", outp[0].State);
    }

    /// `idle` is where a Claude session sits *between* turns — open and waiting.
    /// Counting it as an ending would write a record every time someone paused to
    /// read the output, and `IsFinished` includes it, so this is the one place that
    /// must not reuse that helper.
    [Fact]
    public void IdleIsNotAnEnding()
    {
        var working = S("a", agent: "claude", state: "thinking");
        var idle = S("a", agent: "claude", state: "idle");
        Assert.Empty(HistoryStore.Records(By(working), new[] { idle }, 2_000));
    }

    /// A session first seen when it is already over still counts: it ended, we just
    /// missed the middle. Relaunching AgentBar mid-turn is the common way in.
    [Fact]
    public void ASessionFirstSeenFinishedIsStillRecorded()
    {
        Assert.Single(HistoryStore.Records(By(), new[] { S("a", state: "error") }, 2_000));
    }

    /// `started: false` means opened but never used — the protocol says frontends
    /// must hide those, and a digest counting them would inflate every day.
    [Fact]
    public void SessionsThatNeverStartedAreNotRecorded()
    {
        var ghost = S("ghost", state: "done", started: false);
        Assert.Empty(HistoryStore.Records(By(), new[] { ghost }, 2_000));
        Assert.Empty(HistoryStore.Records(By(ghost), Array.Empty<Session>(), 2_000));
    }

    /// A watchdog-synthesized end is not the agent saying it finished, and the
    /// record has to carry that distinction or the digest quietly invents outcomes.
    [Fact]
    public void ADecayedEndIsMarkedAsSuch()
    {
        var decayed = S("a", agent: "antigravity", state: "done") with { Decayed = true };
        var outp = HistoryStore.Records(By(S("a", state: "tool")), new[] { decayed }, 2_000);
        Assert.True(outp.First().Decayed);
    }

    [Fact]
    public void SeveralEndingsInOneTickComeBackInAStableOrder()
    {
        var a = S("a", state: "thinking", ts: 900);
        var b = S("b", state: "thinking", ts: 800);
        var outp = HistoryStore.Records(By(a, b), Array.Empty<Session>(), 2_000);
        Assert.Equal(new[] { "b", "a" }, outp.Select(r => r.SessionId));
    }

    // MARK: - The file

    [Fact]
    public void TheFirstTickIsABaselineAndWritesNothing()
    {
        var url = P("first.jsonl");
        var store = new HistoryStore(url);
        // A relaunch sees every live session at once; those did not just end.
        store.Observe(new[] { S("a", state: "done") });
        store.Flush();
        Assert.False(File.Exists(url));
    }

    [Fact]
    public void RecordsRoundTripThroughTheFile()
    {
        var url = P("rt.jsonl");
        var store = new HistoryStore(url) { Enrich = r => r };   // no git, no transcripts: see `Measure`
        store.Observe(new[] { S("a", state: "thinking") });     // baseline
        store.Observe(new[] { S("a", state: "done") });
        // Records are measured and written on the store's own serial writer, so a
        // test has to wait for it. Nothing on a surface ever does.
        store.Flush();

        var back = HistoryStore.Read(url);
        Assert.Single(back);
        Assert.Equal("a", back[0].SessionId);
        Assert.Equal("done", back[0].State);
        Assert.Equal("/tmp/AgentBar", back[0].Cwd);
    }

    /// The line carries when the session was working, not just how long it was
    /// open: two stretches of thinking, with a pause at the prompt between them.
    [Fact]
    public void TheLineCarriesTheStretchesItWasWorking()
    {
        var url = P("spans.jsonl");
        var store = new HistoryStore(url) { Enrich = r => r };
        store.Observe(new[] { S("a", state: "idle") }, now: 1_000);       // baseline
        store.Observe(new[] { S("a", state: "thinking") }, now: 1_100);
        store.Observe(new[] { S("a", state: "idle") }, now: 1_400);
        store.Observe(new[] { S("a", state: "tool") }, now: 2_000);
        store.Observe(new[] { S("a", state: "done") }, now: 2_060);
        store.Flush();
        var spans = HistoryStore.Read(url).First().Spans;
        Assert.NotNull(spans);
        Assert.Equal(new[] { new WorkSpans.Span(1_100, 1_400), new WorkSpans.Span(2_000, 2_060) }, spans);
    }

    /// A session is written more than once — turn end, then disappearance. The
    /// reader has to collapse those to the newest, or a day's count double-counts.
    [Fact]
    public void TheLastLineForASessionWins()
    {
        var url = P("dup.jsonl");
        var store = new HistoryStore(url) { Enrich = r => r };
        store.Observe(new[] { S("a", state: "thinking") });           // baseline
        store.Observe(new[] { S("a", state: "done", ts: 1_000) });    // turn ended
        store.Observe(Array.Empty<Session>());                        // row disappeared
        store.Flush();

        var lines = File.ReadAllText(url).Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
        Assert.Equal(2, lines);   // both events should be appended
        var back = HistoryStore.Read(url);
        Assert.Single(back);      // but they are one session
        Assert.Equal("done", back[0].State);
    }

    /// A line torn by a crash mid-append must cost that line and nothing else.
    [Fact]
    public void ATornLineIsSkippedRatherThanLosingTheFile()
    {
        var url = P("torn.jsonl");
        const string good = """{"agent":"codex","sessionId":"a","state":"done","endedAt":1000}""";
        File.WriteAllText(url, good + "\n{\"agent\":\"codex\",\"sessi\n" + good.Replace("\"a\"", "\"b\"") + "\n");
        Assert.Equal(new[] { "a", "b" }, HistoryStore.Read(url).Select(r => r.SessionId));
    }

    [Fact]
    public void PruneDropsWhatIsOlderThanTheWindowAndRewritesNothingOtherwise()
    {
        var url = P("prune.jsonl");
        const string old = """{"agent":"codex","sessionId":"old","state":"done","endedAt":1000}""";
        const string @new = """{"agent":"codex","sessionId":"new","state":"done","endedAt":100000}""";
        File.WriteAllText(url, old + "\n" + @new + "\n");

        var now = 100_000 + HistoryStore.MaxAge - 1;
        HistoryStore.Prune(url, now);
        Assert.Equal(new[] { "new" }, HistoryStore.Read(url).Select(r => r.SessionId));

        // Nothing to drop: the file must be left exactly as it is, not rewritten.
        var before = File.ReadAllBytes(url);
        var stamp = File.GetLastWriteTimeUtc(url);
        HistoryStore.Prune(url, now);
        Assert.Equal(before, File.ReadAllBytes(url));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(url));
    }

    /// A session written on every turn is many lines and one record. Counting
    /// records meant a file of nothing but repeats was never compacted.
    [Fact]
    public void PruneCompactsRepeatsOfOneSession()
    {
        var url = P("repeats.jsonl");
        static string L(string s) => "{\"agent\":\"codex\",\"sessionId\":\"a\",\"state\":\"" + s + "\",\"endedAt\":100000}";
        File.WriteAllText(url, string.Join("\n", L("thinking"), L("tool"), L("done")) + "\n");
        HistoryStore.Prune(url, 100_001);
        Assert.Single(File.ReadAllText(url).Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal("done", HistoryStore.Read(url).First().State);
    }

    /// The hard cap holds independently of age: the newest `MaxRecords` survive.
    [Fact]
    public void PruneKeepsTheNewestWhenOverTheCap()
    {
        var url = P("cap.jsonl");
        var lines = Enumerable.Range(0, HistoryStore.MaxRecords + 3)
            .Select(i => "{\"agent\":\"codex\",\"sessionId\":\"s" + i + "\",\"state\":\"done\",\"endedAt\":100000}");
        File.WriteAllText(url, string.Join("\n", lines) + "\n");
        HistoryStore.Prune(url, 100_001);
        var back = HistoryStore.Read(url);
        Assert.Equal(HistoryStore.MaxRecords, back.Count);
        Assert.Equal("s3", back[0].SessionId);
    }

    // MARK: - Weight and repo change

    /// Both are optional, and "absent" has to survive the round trip as null rather
    /// than arriving as a zero somebody then quotes.
    [Fact]
    public void WhatWasNotMeasuredStaysAbsent()
    {
        var url = P("bare.jsonl");
        var store = new HistoryStore(url) { Enrich = r => r };
        store.Observe(new[] { S("a", state: "thinking") });
        store.Observe(new[] { S("a", state: "done") });
        store.Flush();

        var text = File.ReadAllText(url);
        Assert.DoesNotContain("weight", text);
        Assert.DoesNotContain("change", text);
        var back = HistoryStore.Read(url).First();
        Assert.Null(back.Weight);
        Assert.Null(back.Change);
    }

    [Fact]
    public void WeightAndChangeRoundTripThroughTheFile()
    {
        var url = P("weighted.jsonl");
        var store = new HistoryStore(url)
        {
            Enrich = r => r with
            {
                Weight = new Weight(1_330, 622_024, 1_453_897, 220_795_232, "claude-transcript"),
                Change = new RepoChange(7, 210, 80, "3a30264"),
            },
        };
        store.Observe(new[] { S("a", state: "thinking") });
        store.Observe(new[] { S("a", state: "done") });
        store.Flush();

        var back = HistoryStore.Read(url).First();
        Assert.Equal(1_330, back.Weight?.Input);
        Assert.Equal(220_795_232, back.Weight?.CacheRead);
        Assert.Equal("claude-transcript", back.Weight?.Source);
        // Cache reads are excluded from the number a person is shown.
        Assert.Equal(2_077_251, back.Weight?.Total);
        Assert.Equal(new RepoChange(7, 210, 80, "3a30264"), back.Change);
    }

    /// The line's keys are sorted, like the macOS writer's `.sortedKeys`, and
    /// non-ASCII text is written as itself.
    [Fact]
    public void TheLineIsSortedAndReadable()
    {
        var r = Line("""{"agent":"codex","sessionId":"s","project":"Účetnictví","endedAt":9}""")!;
        var line = r.JsonLine();
        Assert.StartsWith("{\"agent\":\"codex\",\"cwd\":", line);
        Assert.Contains("Účetnictví", line);
        Assert.Equal(r, HistoryStore.Record.FromJsonLine(line));
    }

    /// Records supersede each other by session id, so a later one that could not be
    /// measured must not quietly erase a number an earlier one had. It does erase it —
    /// last line wins is the protocol — which is only safe because every reader takes
    /// the running total, not a delta. Pinned here so the rule stays deliberate.
    [Fact]
    public void TheNewestRecordIsTheOneThatCounts()
    {
        var url = P("supersede.jsonl");
        const string withWeight = """{"agent":"claude","sessionId":"a","state":"done","endedAt":1000,"weight":{"in":10,"out":20,"cacheWrite":0,"cacheRead":0,"src":"claude-transcript"}}""";
        const string later = """{"agent":"claude","sessionId":"a","state":"done","endedAt":2000,"weight":{"in":30,"out":40,"cacheWrite":0,"cacheRead":0,"src":"claude-transcript"}}""";
        File.WriteAllText(url, withWeight + "\n" + later + "\n");
        Assert.Equal(70, HistoryStore.Read(url).First().Weight?.Total);
    }

    /// A cost seen on an earlier line is carried onto a later one written without it.
    [Fact]
    public void AnEarlierCostIsCarriedForward()
    {
        var url = P("carry.jsonl");
        File.WriteAllText(url, """{"agent":"claude","sessionId":"a","state":"done","endedAt":500,"costUsd":2.5}""" + "\n");
        var store = new HistoryStore(url) { Enrich = r => r };
        store.Observe(new[] { S("a", agent: "claude", state: "thinking") });
        store.Observe(new[] { S("a", agent: "claude", state: "done") });
        store.Flush();
        Assert.Equal(2.5, HistoryStore.Read(url).First().CostUsd);
    }

    /// The island footer reads this about once a second while an agent works.
    [Fact]
    public void TheCacheReReadsOnlyWhenTheFileMoves()
    {
        var url = P("cached.jsonl");
        const string one = """{"agent":"codex","sessionId":"a","state":"done","endedAt":1000}""";
        File.WriteAllText(url, one + "\n");
        Assert.Single(HistoryStore.Cached(url));

        const string two = """{"agent":"codex","sessionId":"b","state":"done","endedAt":2000}""";
        File.WriteAllText(url, one + "\n" + two + "\n");
        Assert.Equal(2, HistoryStore.Cached(url).Count);
    }

    [Fact]
    public void AMissingFileReadsAsNothing()
    {
        Assert.Empty(HistoryStore.Read(P("nope.jsonl")));
        Assert.Empty(HistoryStore.Cached(P("nope.jsonl")));
    }

    [Fact]
    public void TheFileLivesUnderTheStateRoot()
    {
        Assert.Equal(Path.Combine(_dir.Path, ".agentbar", "history.jsonl"), HistoryStore.FilePath(_dir.Path));
    }
}
