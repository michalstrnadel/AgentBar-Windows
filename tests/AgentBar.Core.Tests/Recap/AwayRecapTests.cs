using AgentBar.Core.Games;
using AgentBar.Core.Recap;
using AgentBar.Core.Sessions;
using Xunit;
using Item = AgentBar.Core.Recap.LiveFeed.Item;

namespace AgentBar.Core.Tests.Recap;

/// Said once, on coming back, about the whole span away — and only when
/// something happened in it.
public sealed class AwayRecapTests
{
    [Fact]
    public void ComingBackShowsWhatHappenedSinceTheInputStopped()
    {
        var w = new AwayWatch();
        double? asked = null;
        AwayRecap Make(double since)
        {
            asked = since;
            return new AwayRecap { Since = since, Done = 3, Waiting = 1 };
        }
        Assert.False(w.Tick(60, 1_000, Make));
        Assert.False(w.Tick(200, 1_140, Make));   // away since 940
        Assert.True(w.Tick(1, 2_000, Make));
        Assert.Equal(940, asked);
        Assert.Equal("away · 1 waiting · 3 done", w.Current?.Pill);
    }

    [Fact]
    public void NothingHappenedSaysNothing()
    {
        var w = new AwayWatch();
        w.Tick(300, 1_000, s => new AwayRecap { Since = s });
        Assert.False(w.Tick(0, 1_100, s => new AwayRecap { Since = s }));
        Assert.Null(w.Current);
    }

    [Fact]
    public void ItGoesAfterAMinuteAndAHalfOrOnceSeen()
    {
        var w = new AwayWatch();
        w.Tick(300, 1_000, s => new AwayRecap { Since = s, Done = 1 });
        w.Tick(0, 1_100, s => new AwayRecap { Since = s, Done = 1 });
        Assert.NotNull(w.Current);
        Assert.True(w.Tick(3, 1_100 + AwayWatch.ShowFor + 1, s => new AwayRecap { Since = s }));
        Assert.Null(w.Current);

        w.Tick(300, 2_000, s => new AwayRecap { Since = s, Done = 1 });
        w.Tick(0, 2_100, s => new AwayRecap { Since = s, Done = 1 });
        Assert.NotNull(w.Current);
        w.Seen();
        Assert.Null(w.Current);
    }

    [Fact]
    public void TheSentenceSaysAllOfIt()
    {
        var r = new AwayRecap { Since = 0, Done = 2, Failed = 1, Waiting = 1, LongestWait = 300, ByRules = 4 };
        Assert.Equal("While you were away (30 min): 2 finished, 1 failed, 1 waiting on you, the longest 5 min, your rules answered 4.",
                     r.Sentence(1_800));
    }

    [Fact]
    public void ItIsOnUnlessSwitchedOff()
    {
        var prefs = new MemoryPrefs();
        Assert.True(AwayWatch.Enabled(prefs));
        AwayWatch.SetEnabled(prefs, false);
        Assert.False(AwayWatch.Enabled(prefs));
        Assert.False(prefs.GetBool("awayRecap"));
    }

    [Fact]
    public void RulesAloneAreSaidOnThePill()
    {
        var r = AwayRecap.Make(1_000, 2_000, [], [new LedgerEntry { Ts = 1_500, Via = "rule", Decision = "allow" }], []);
        Assert.Equal("away · rules: 1", r.Pill);
        Assert.False(r.IsEmpty);
    }

    // MARK: - A failure, in one clause

    private static Session Row(string id, string agent = "claude", SessionState state = SessionState.Done,
                                   string project = "agentbar", double ts = 0) =>
        new() { Id = id, AgentId = agent, State = state, Project = project, Ts = ts };

    private static LiveFeed.Feed FailedBash(string command) =>
        new(new Item[] { new Item.Tool("Read", "a.swift"), new Item.Tool("Bash", command) },
            new LiveFeed.Output(new[] { "error" }, true, 1));

    [Fact]
    public void AFailedTestRunIsNamedAsTests()
    {
        var s = Row("a", ts: 1_500);
        var f = AwayFailure.From([s], 1_000, 2_000, _ => FailedBash("swift test --filter X"));
        var r = new AwayRecap { Since = 1_000, Done = 1, Failure = AwayFailure.Clause(f, 1_000, 2_000) };
        Assert.Equal("away · 1 done · tests failed in agentbar", r.Pill);
        Assert.Equal("While you were away (20 min): 1 finished, tests failed in agentbar.", r.Sentence(2_200));
    }

    [Fact]
    public void AnyOtherCommandClaimsNoMoreThanACommand()
    {
        Assert.Equal("a command failed in web",
                     AwayFailure.Clause([new AwayFailure("web", "npm run build", 5)], 0, 10));
        // "test" has to be a word: a file called latest.txt is not a test run.
        Assert.False(AwayFailure.IsTestRun("cat latest.txt"));
        Assert.True(AwayFailure.IsTestRun("./Scripts/test/cli-test.sh"));
        Assert.True(AwayFailure.IsTestRun("python -m pytest -q"));
    }

    [Fact]
    public void AnErroredSessionCountsAndAFailureAloneIsWorthSaying()
    {
        var s = Row("e", agent: "gemini", state: SessionState.Error, project: "api", ts: 1_500);
        var f = AwayFailure.From([s], 1_000, 2_000, _ => new LiveFeed.Feed(Array.Empty<Item>()));
        var r = new AwayRecap { Since = 1_000, Failure = AwayFailure.Clause(f, 1_000, 2_000) };
        Assert.False(r.IsEmpty);
        Assert.Equal("away · an error in api", r.Pill);
    }

    [Fact]
    public void OnlyWhatHappenedWhileAwayAndNotWhileStillWorking()
    {
        var before = Row("b", ts: 900);                          // wrote before leaving
        var working = Row("w", state: SessionState.Tool, ts: 1_500); // still on it
        var passed = Row("p", ts: 1_500);                        // newest command passed
        var feeds = new Dictionary<string, LiveFeed.Feed>
        {
            ["b"] = FailedBash("swift test"), ["w"] = FailedBash("swift test"),
            ["p"] = new(new Item[] { new Item.Tool("Bash", "swift test") }, new LiveFeed.Output(new[] { "ok" }, false, 0)),
        };
        var f = AwayFailure.From([before, working, passed], 1_000, 2_000, s => feeds[s.Id]);
        Assert.Empty(f);
        Assert.Null(AwayFailure.Clause(f, 1_000, 2_000));
    }

    [Fact]
    public void SeveralAreOneClauseNeverAList()
    {
        var all = new[]
        {
            new AwayFailure("a", null, 1_100), new AwayFailure("b", "go test ./...", 1_800),
            new AwayFailure("c", "make", 1_400),
        };
        Assert.Equal("tests failed in b +2 more", AwayFailure.Clause(all, 1_000, 2_000));
    }
}
