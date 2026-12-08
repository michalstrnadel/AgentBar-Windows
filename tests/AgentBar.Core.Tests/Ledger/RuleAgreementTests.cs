using AgentBar.Core.Ledger;
using AgentBar.Core.Rules;
using static AgentBar.Core.Tests.Ledger.L;

namespace AgentBar.Core.Tests.Ledger;

/// Whether a watching rule matched **you**, not just a prompt. Most of these are
/// about the one thing the count must never do: call something agreement that
/// nobody witnessed — a terminal answer, a keystroke, a timeout, a rule.
public sealed class RuleAgreementTests
{
    private const double T0 = 1_789_646_400;
    private const double Day = 86_400;
    private const string Shape = "bash:git status";
    private const double Now = T0 + 3600;

    private static DecisionLedger.Record Watch(double ts, string session = "s1", string rule = "r-1",
                                               string would = "allow", string shape = Shape, string tool = "Bash") =>
        new()
        {
            Ts = ts, SessionId = session, Shape = shape, Tool = tool, Decision = "watch", Would = would,
            Via = "rule", Rule = rule, Display = "Bash: git status",
        };

    private static DecisionLedger.Record Human(double ts, string decision, string session = "s1", string shape = Shape,
                                               string tool = "Bash", string via = "app",
                                               string display = "Bash: git status") =>
        new() { Ts = ts, SessionId = session, Shape = shape, Tool = tool, Decision = decision, Via = via, Display = display };

    private static DecisionLedger.Agreement Agreement(IEnumerable<DecisionLedger.Record> rows, double since = 0) =>
        DecisionLedger.AgreementOf("r-1", rows.ToList(), since);

    private static RulesStore.Rule WatchingRule(RulesStore.Mode mode = RulesStore.Mode.Watch, double created = 0) =>
        new("r-1", "allow", Shape, "/work/proj", mode: mode, created: created);

    // MARK: - Matching

    [Fact]
    public void TheSameSessionAndShapeAnsweredTheSameWayAgrees()
    {
        var a = Agreement(new[] { Watch(T0), Human(T0 + 20, "allow") });
        Assert.True(a.Agreed == 1 && a.Disagreed == 0 && a.Unwitnessed == 0);
        Assert.True(a.FirstAt == T0 && a.LastAt == T0);
    }

    [Fact]
    public void TheOtherWayDisagreesAndIsKept()
    {
        var no = Human(T0 + 20, "deny", display: "Bash: git status --porcelain");
        var a = Agreement(new[] { Watch(T0), no });
        Assert.True(a.Agreed == 0 && a.Disagreed == 1);
        Assert.Equal(no, a.LastDisagreement);
    }

    [Fact]
    public void AlwaysIsAnAllow()
    {
        Assert.Equal(1, Agreement(new[] { Watch(T0), Human(T0 + 5, "always", via: "cli") }).Agreed);
        // …and so it is the other way for a rule that would refuse.
        Assert.Equal(1, Agreement(new[] { Watch(T0, would: "deny"), Human(T0 + 5, "always") }).Disagreed);
    }

    [Fact]
    public void AnotherSessionOrShapeOrToolIsNotTheSamePrompt()
    {
        var rows = new[]
        {
            Watch(T0, "s1"), Human(T0 + 5, "allow", "s2"),
            Watch(T0 + 100, "s3"), Human(T0 + 105, "allow", "s3", shape: "bash:git diff"),
            Watch(T0 + 200, "s4"), Human(T0 + 205, "allow", "s4", tool: "Shell"),
        };
        var a = Agreement(rows);
        Assert.Equal(0, a.Witnessed);
        Assert.Equal(3, a.Unwitnessed);
    }

    [Fact]
    public void AnAnswerOutsideTheWindowIsAnotherPrompt()
    {
        var late = T0 + DecisionLedger.AgreementWindow + 1;
        Assert.Equal(1, Agreement(new[] { Watch(T0), Human(late, "allow") }).Unwitnessed);
        var inTime = T0 + DecisionLedger.AgreementWindow;
        Assert.Equal(1, Agreement(new[] { Watch(T0), Human(inTime, "allow") }).Agreed);
        // An answer from before the rule ever saw the prompt is not an answer to it.
        Assert.Equal(1, Agreement(new[] { Human(T0 - 5, "allow"), Watch(T0) }).Unwitnessed);
    }

    [Fact]
    public void ARuleIsNeverTheHuman()
    {
        var byRule = Human(T0 + 5, "allow", via: "rule");
        byRule.Rule = "r-2";
        Assert.Equal(1, Agreement(new[] { Watch(T0), byRule }).Unwitnessed);
    }

    [Fact]
    public void AHandOffIsNotAVerdict()
    {
        var rows = new[] { Watch(T0), Human(T0 + 5, "defer"), Human(T0 + 6, "answer") };
        Assert.Equal(1, Agreement(rows).Unwitnessed);
        // …and does not hide the verdict that follows it.
        Assert.Equal(1, Agreement(rows.Append(Human(T0 + 30, "allow"))).Agreed);
    }

    [Fact]
    public void NoSessionProvesNothing() =>
        Assert.Equal(1, Agreement(new[] { Watch(T0, ""), Human(T0 + 5, "allow", "") }).Unwitnessed);

    /// Two identical prompts pending at once each get their own answer; one answer
    /// is never counted for both.
    [Fact]
    public void OneAnswerWitnessesOnePrompt()
    {
        var both = Agreement(new[] { Watch(T0), Watch(T0 + 1), Human(T0 + 10, "allow"), Human(T0 + 12, "deny") });
        Assert.True(both.Agreed == 1 && both.Disagreed == 1);
        var once = Agreement(new[] { Watch(T0), Watch(T0 + 1), Human(T0 + 10, "allow") });
        Assert.True(once.Agreed == 1 && once.Unwitnessed == 1);
    }

    [Fact]
    public void OnlyThisRulesRowsAndOnlySinceItWasSaved()
    {
        var rows = new[]
        {
            Watch(T0 - 100), Human(T0 - 90, "deny"),
            Watch(T0, rule: "r-2"), Human(T0 + 5, "allow"),
            Watch(T0 + 50), Human(T0 + 55, "allow"),
        };
        var a = Agreement(rows, since: T0);
        Assert.True(a.Agreed == 1 && a.Disagreed == 0 && a.Unwitnessed == 0);
    }

    // MARK: - Letting it answer

    /// `n` agreements spread over `days` days, a day apart so no time zone can fold
    /// two of them together.
    private static List<DecisionLedger.Record> Evidence(int n, int days) =>
        Enumerable.Range(0, n).SelectMany(i =>
        {
            var ts = T0 + (i % days) * Day + (i / days) * 60.0;
            return new[] { Watch(ts, $"s{i}"), Human(ts + 5, "allow", $"s{i}") };
        }).ToList();

    [Fact]
    public void TenAgreementsOverThreeDaysEarnTheOffer()
    {
        var a = Agreement(Evidence(10, 3));
        Assert.True(a.Agreed == 10 && a.Days == 3);
        Assert.True(DecisionLedger.CanLetItAnswer(a));
    }

    [Fact]
    public void NineAreNotEnough() => Assert.False(DecisionLedger.CanLetItAnswer(Agreement(Evidence(9, 3))));

    [Fact]
    public void TwoDaysAreNotEnough()
    {
        var a = Agreement(Evidence(30, 2));
        Assert.Equal(2, a.Days);
        Assert.False(DecisionLedger.CanLetItAnswer(a));
    }

    [Fact]
    public void OneDisagreementBlocksIt()
    {
        var rows = Evidence(40, 5);
        rows.Add(Watch(T0 + 10 * Day, "x"));
        rows.Add(Human(T0 + 10 * Day + 5, "deny", "x"));
        var a = Agreement(rows);
        Assert.True(a.Agreed == 40 && a.Disagreed == 1);
        Assert.False(DecisionLedger.CanLetItAnswer(a));
        // Saved again after it, the old evidence is gone with it — and has to be
        // earned again rather than restored.
        Assert.False(DecisionLedger.CanLetItAnswer(Agreement(rows, since: T0 + 11 * Day)));
    }

    [Fact]
    public void UnwitnessedNeitherHelpsNorBlocks()
    {
        var rows = Evidence(10, 3).Concat(Enumerable.Range(0, 20).Select(i => Watch(T0 + i, $"t{i}")));
        var a = Agreement(rows);
        Assert.Equal(20, a.Unwitnessed);
        Assert.True(DecisionLedger.CanLetItAnswer(a));
        Assert.False(DecisionLedger.CanLetItAnswer(Agreement(Enumerable.Range(0, 20).Select(i => Watch(T0 + i * Day, $"t{i}")))));
    }

    [Fact]
    public void TheOfferIsOnlyEverForAWatchingRule()
    {
        var rows = Evidence(10, 3);
        Assert.True(RuleText.MayLetItAnswer(WatchingRule(), rows));
        Assert.False(RuleText.MayLetItAnswer(WatchingRule(RulesStore.Mode.On), rows));
        Assert.False(RuleText.MayLetItAnswer(WatchingRule(RulesStore.Mode.Off), rows));
    }

    // MARK: - What the row says

    [Fact]
    public void TheLineSaysWhetherYouAgreed()
    {
        var rows = new[]
        {
            Watch(T0), Human(T0 + 5, "allow"),
            Watch(T0 + 60, "s2"), Human(T0 + 65, "deny", "s2", display: "Bash: git status -uall"),
            Watch(T0 + 120, "s3"),
        };
        var line = RuleText.Trail(WatchingRule(), rows, Now);
        Assert.Equal("Would have allowed 3× · you did the same 1×, the other way 1× · last today", line.Text);
        Assert.StartsWith("Last time you went the other way: you denied “Bash: git status -uall” today at ", line.Tooltip);
        Assert.False(line.Empty);
    }

    [Fact]
    public void UnwitnessedIsSaidOnlyWhenItIsMostOfTheStory()
    {
        var rule = WatchingRule();
        var none = RuleText.Trail(rule, new[] { Watch(T0), Watch(T0 + 1, "s2") }, Now);
        Assert.Equal("Would have allowed 2× · none answered here yet · last today", none.Text);
        Assert.Null(none.Tooltip);
        var some = RuleText.Trail(rule, new[] { Watch(T0), Human(T0 + 2, "allow"), Watch(T0 + 5, "s2"), Watch(T0 + 6, "s3") }, Now);
        Assert.Equal("Would have allowed 3× · you did the same 1×, 2× not answered here · last today", some.Text);
        Assert.Equal("Nothing has matched it yet", RuleText.Trail(rule, Array.Empty<DecisionLedger.Record>(), Now).Text);
    }

    [Fact]
    public void AnAnsweringRulesLineIsUnchanged()
    {
        var rule = WatchingRule(RulesStore.Mode.On, T0 + 999);
        var fired = Human(T0, "allow", via: "rule");
        fired.Rule = "r-1";
        Assert.Equal("Allowed 1× · last today", RuleText.Trail(rule, new[] { fired }, Now).Text);
    }

    [Fact]
    public void TheConfirmationRestatesTheEvidence()
    {
        var a = new DecisionLedger.Agreement { Agreed = 12, Days = 4, Unwitnessed = 2 };
        var text = RuleText.LetItAnswerText(WatchingRule(), a);
        Assert.StartsWith("Allow git status in proj.", text);
        Assert.Contains("you answered 12 of its prompts here and allowed every one, across 4 days", text);
        Assert.Contains("2 more were answered somewhere AgentBar cannot see", text);
        Assert.Contains("The live command is still checked first", text);
    }

    /// The path "Let it answer" takes is the sheet's: validated, stamped, written.
    [Fact]
    public void LettingItAnswerTakesTheSheetsPath()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "rules.json");
        var watching = WatchingRule(created: 5);
        RulesStore.Save(new[] { watching }, path);
        var on = watching with { Mode = RulesStore.Mode.On };
        var (saved, refused) = RuleText.Finalised(on, T0);
        Assert.Null(refused);
        Assert.Equal(T0, saved!.Created);
        RulesStore.Put(saved, path);
        Assert.Equal(new[] { saved }, RulesStore.LoadFile(path).RuleList);
        // A rule the file would refuse is refused here too, and nothing is written.
        var (bad, why) = RuleText.Finalised(on with { Cwd = "" });
        Assert.Null(bad);
        Assert.StartsWith("This rule approves without naming a directory", why);
    }

    // MARK: - The fixture the CLI test reads too

    /// `Scripts/test/cli-test.sh` asserts the same numbers from the same two files,
    /// so the app and `agentbar rules` cannot quietly count differently.
    [Fact]
    public void TheSharedFixtureCountsTheSameEverywhere()
    {
        var rules = RulesStore.LoadFile(FixturePath("rule-agreement", "rules.json")).RuleList;
        var ledger = DecisionLedger.Read(FixturePath("rule-agreement", "decisions.jsonl"));
        Assert.True(rules.Count == 2 && ledger.Count == 38);
        var agree = rules.Single(r => r.Id == "r-agree");
        var a = DecisionLedger.AgreementOf(agree.Id, ledger, agree.Created);
        Assert.True(a.Agreed == 10 && a.Disagreed == 0 && a.Unwitnessed == 5 && a.Days == 3);
        Assert.True(RuleText.MayLetItAnswer(agree, ledger));
        var split = rules.Single(r => r.Id == "r-split");
        var b = DecisionLedger.AgreementOf(split.Id, ledger, split.Created);
        Assert.True(b.Agreed == 2 && b.Disagreed == 1 && b.Unwitnessed == 0 && b.Days == 1);
        Assert.Equal("Bash: curl https://example.com", b.LastDisagreement?.Display);
        Assert.False(RuleText.MayLetItAnswer(split, ledger));
    }
}
