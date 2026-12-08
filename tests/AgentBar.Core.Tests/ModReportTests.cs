using System.Text;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Tests;

/// `mods.d/<id>.json` read the way the protocol says: the one file a reader can catch
/// half-written, from a folder anybody may write to.
public class ModReportTests
{
    public const double Now = 1_791_146_583;

    /// The protocol's own example, nearly verbatim.
    public const string Example = """
        {"v":1,"agent":"claude","session_id":"s1","ts":1791146583,"mod":"1.36.0",
         "cwd":"/Users/me/AgentBar","ended":false,
         "context":{"percent":16,"tokens":31310,"window":200000},
         "rate_limits":[{"kind":"five_hour","percent_used":62,"resets_at":"2026-10-04T23:00:00Z"},
                        {"kind":"seven_day","percent_used":28,"resets_at":"2026-10-10T05:00:00Z"}],
         "subagents":2,
         "decisions":[{"id":"toolu_013T","ts":1791146581,"tool":"Bash",
                       "input":{"command":"git status --short"},
                       "verdict":"allow","by":"rule","rule":"Bash(git status:*)","reason":""}]}
        """;

    private static ModReport? Decode(string text, string id = "s1") => ModReport.Decode(Encoding.UTF8.GetBytes(text), id);

    private static string Sidecar(object[]? decisions = null, Dictionary<string, object?>? extra = null)
    {
        var o = new Dictionary<string, object?>
        {
            ["v"] = 1, ["agent"] = "claude", ["session_id"] = "s1", ["ts"] = Now, ["decisions"] = decisions ?? Array.Empty<object>(),
        };
        if (extra is not null) foreach (var (k, v) in extra) o[k] = v;
        return T.Json(o);
    }

    private static Dictionary<string, object?> Decision(string id, string verdict = "allow", string by = "mode",
                                                       Dictionary<string, object?>? extra = null)
    {
        var d = new Dictionary<string, object?>
        {
            ["id"] = id, ["ts"] = Now - 5, ["tool"] = "Bash", ["input"] = new { command = "ls" }, ["verdict"] = verdict, ["by"] = by,
        };
        if (extra is not null) foreach (var (k, v) in extra) d[k] = v;
        return d;
    }

    [Fact]
    public void TheProtocolsExampleReadsInFull()
    {
        var r = Decode(Example)!;
        Assert.Equal("s1", r.SessionId);
        Assert.Equal(Now, r.Ts);
        Assert.Equal("/Users/me/AgentBar", r.Cwd);
        Assert.Equal("1.36.0", r.Mod);
        Assert.False(r.Ended);
        Assert.Equal(new ModReport.ContextInfo { Percent = 16, Tokens = 31_310, Window = 200_000 }, r.Context);
        Assert.Equal(new[] { "five_hour", "seven_day" }, r.RateLimits.Select(x => x.Kind));
        Assert.Equal(62, r.RateLimits[0].PercentUsed);
        Assert.Equal(DateTimeOffset.Parse("2026-10-04T23:00:00Z"), r.RateLimits[0].ResetsAt);
        Assert.Equal(2, r.Subagents);
        var d = r.Decisions[0];
        Assert.Equal("toolu_013T", d.Id);
        Assert.Equal("git status --short", d.Command);
        Assert.Equal("allow", d.Verdict);
        Assert.Equal("rule", d.By);
        Assert.Equal("Bash(git status:*)", d.Rule);
    }

    /// The mod rewrites in place, so a read can land on any prefix of a file. Every one
    /// of them is "no news", never an exception and never half a report.
    [Fact]
    public void ATornWriteIsNoNewsAtEveryLength()
    {
        var bytes = Encoding.UTF8.GetBytes(Example);
        for (var cut = 0; cut < bytes.Length - 1; cut += 7)
            Assert.Null(ModReport.Decode(bytes.AsMemory(0, cut), "s1"));
    }

    [Fact]
    public void OnlyVersionOneIsRead()
    {
        Assert.Null(Decode(Sidecar(extra: new() { ["v"] = 2 })));
        Assert.Null(Decode(Sidecar(extra: new() { ["v"] = true })));   // a bool is not a 1
        Assert.Null(Decode(Sidecar(extra: new() { ["v"] = "1" })));
        Assert.Null(Decode("[1,2]"));
        Assert.Null(Decode(""));
    }

    /// The file is joined to its session by its name. One that names another session, or
    /// another agent, is not this session's.
    [Fact]
    public void AFileThatSaysItBelongsElsewhereIsNotRead()
    {
        Assert.Null(Decode(Sidecar(), "other"));
        Assert.Null(Decode(Sidecar(extra: new() { ["agent"] = "codex" })));
        Assert.Null(Decode(Sidecar(extra: new() { ["ts"] = 1e300 })));   // no time, no freshness
        Assert.Null(Decode(Sidecar(extra: new() { ["ts"] = -5 })));
    }

    [Fact]
    public void NumbersAreCheckedWhereTheyEnter()
    {
        var r = Decode(Sidecar(extra: new()
        {
            ["context"] = new { percent = 140, tokens = -3, window = 1e300 },
            ["subagents"] = 1e12, ["ended"] = 1,
            ["rate_limits"] = new object[]
            {
                new { kind = "five_hour", percent_used = 130 }, new { kind = "seven_day", percent_used = -1 },
                new { kind = "bad kind!", percent_used = 5 }, new { kind = "x", percent_used = "5" },
            },
        }))!;
        Assert.Equal(100, r.Context?.Percent);   // context is a share: clamped
        Assert.Null(r.Context?.Tokens);
        Assert.Null(r.Context?.Window);
        Assert.Equal(999, r.Subagents);
        Assert.False(r.Ended);                   // only `true` ends a session
        // A spend limit may pass 100 and says so; a negative or a word is not a reading.
        Assert.Equal(new[] { "five_hour" }, r.RateLimits.Select(x => x.Kind));
        Assert.Equal(130, r.RateLimits[0].PercentUsed);
    }

    [Fact]
    public void AContextWithNothingInItIsNoContext() =>
        Assert.Null(Decode(Sidecar(extra: new() { ["context"] = new { percent = "high" } }))!.Context);

    /// Only `allow` and `deny` are verdicts, and only `rule`, `mode`, `hook` and `auto`
    /// decide. Anything else costs that one decision, never the file.
    [Fact]
    public void ADecisionThatIsNotOneIsDropped()
    {
        var r = Decode(Sidecar(new object[]
        {
            Decision("a"), Decision("b", verdict: "ask"), Decision("c", by: "user"),
            Decision("d", extra: new() { ["id"] = "" }), Decision("e", extra: new() { ["tool"] = 5 }),
            Decision("f", extra: new() { ["id"] = "has space" }), Decision("g", verdict: "deny", by: "hook"),
            Decision("h", by: "auto"), new { not = "a decision" },
        }))!;
        Assert.Equal(new[] { "a", "g", "h" }, r.Decisions.Select(d => d.Id));
    }

    [Fact]
    public void AHeldCallIsReadAndCapped()
    {
        var r = Decode(Sidecar(extra: new() { ["held"] = new { tool = "Bash", since = Now, input = new { command = "rm -r build\nsecond" } } }))!;
        Assert.Equal(new ModReport.HeldCall { Tool = "Bash", Command = "rm -r build", Since = Now }, r.Held);   // the first line: a label is one
        Assert.Null(Decode(Sidecar(extra: new() { ["held"] = new { tool = "Bash" } }))!.Held);
        Assert.Null(Decode(Sidecar(extra: new() { ["held"] = "yes" }))!.Held);
    }

    [Fact]
    public void ARuleIsNamedOnlyWhenARuleDecided()
    {
        var r = Decode(Sidecar(new object[]
        {
            Decision("a", by: "mode", extra: new() { ["rule"] = "Bash(*)" }),
            Decision("b", by: "rule", extra: new() { ["rule"] = "Bash(npm test:*)\nsecond line" }),
        }))!;
        Assert.Equal("", r.Decisions[0].Rule);
        Assert.Equal("Bash(npm test:*)", r.Decisions[1].Rule);
    }

    [Fact]
    public void FieldsAreCappedAtWhatTheModKeeps()
    {
        var big = new string('x', 5_000);
        var r = Decode(Sidecar(new object[]
        {
            Decision("a", extra: new() { ["input"] = new { command = big, file_path = big, url = big, description = big }, ["reason"] = big }),
        }))!;
        var d = r.Decisions[0];
        Assert.Equal(ModReport.MaxField, d.Command.Length);
        Assert.Equal(ModReport.MaxField, d.FilePath.Length);
        Assert.Equal(ModReport.MaxField, d.Url.Length);
        Assert.Equal(ModReport.MaxField, d.Description.Length);
        Assert.Equal(ModReport.MaxReason, d.Reason.Length);
    }

    /// The ring holds 200; a file listing more loses the oldest, as the ring would.
    [Fact]
    public void MoreThanTheRingKeepsTheNewest()
    {
        var r = Decode(Sidecar(Enumerable.Range(0, 250).Select(i => (object)Decision($"t{i}")).ToArray()))!;
        Assert.Equal(ModReport.MaxDecisions, r.Decisions.Count);
        Assert.Equal("t50", r.Decisions[0].Id);
        Assert.Equal("t249", r.Decisions[^1].Id);
    }

    [Fact]
    public void AnIdListedTwiceIsOneDecision()
    {
        var r = Decode(Sidecar(new object[] { Decision("a"), Decision("a", verdict: "deny") }))!;
        Assert.Single(r.Decisions);
        Assert.Equal("allow", r.Decisions[0].Verdict);
    }

    [Fact]
    public void ADecisionWithoutATimeTakesTheFilesTime() =>
        Assert.Equal(Now, Decode(Sidecar(new object[] { Decision("a", extra: new() { ["ts"] = "soon" }) }))!.Decisions[0].Ts);

    [Fact]
    public void TwoDecodesOfOneFileAreEqual() => Assert.Equal(Decode(Example), Decode(Example));
}
