using AgentBar.Core.Ledger;
using AgentBar.Core.Rules;

namespace AgentBar.Core.Tests.Ledger;

/// Settings ▸ Approvals' "Your week of decisions". What it must never do is count
/// something as you that was not you, or offer to write a rule it could not stand by.
public sealed class DecisionWeekTests
{
    private const double Now = 1_789_646_400;
    private const string Repo = "/work/proj";

    private static DecisionLedger.Record Row(string shape, string decision, double ago = 3_600, double waited = 60,
                                             string via = "app", string cwd = Repo, string session = "s1",
                                             string rule = "", string would = "") =>
        new()
        {
            Ts = Now - ago, Shape = shape, Decision = decision, Waited = waited, Via = via, Cwd = cwd,
            SessionId = session, Rule = rule, Would = would, Agent = "claude",
            Tool = shape.StartsWith("bash:") ? "Bash" : "Edit", Display = "Bash: " + shape,
        };

    private static DecisionWeek.Week Make(IEnumerable<DecisionLedger.Record> rows, IReadOnlyList<RulesStore.Rule>? rules = null)
    {
        // An old row first, so the week is not "since" the newest fixture.
        var anchor = Row("bash:old", "allow", ago: 20 * 86_400);
        return DecisionWeek.Make(new[] { anchor }.Concat(rows).ToList(), rules ?? Array.Empty<RulesStore.Rule>(), Now);
    }

    private static IEnumerable<DecisionLedger.Record> Times(int n, Func<DecisionLedger.Record> make) =>
        Enumerable.Range(0, n).Select(_ => make()).ToList();

    // MARK: - What is counted

    [Fact]
    public void GroupsByShapeAndSortsByTimeWaited()
    {
        var w = Make(new[] { Row("bash:ls", "allow", waited: 10), Row("bash:ls", "allow", waited: 10), Row("bash:git push", "allow", waited: 100) });
        Assert.Equal(new[] { "bash:git push", "bash:ls" }, w.Items.Select(i => i.Shape));
        Assert.Equal(2, w.Items[1].Asked);
        Assert.Equal(20, w.Items[1].Waited);
        Assert.Equal(3, w.Asked);
        Assert.False(w.StartedLate);
    }

    [Fact]
    public void OnlyYourOwnAnswersAreCounted()
    {
        var w = Make(new[]
        {
            Row("bash:ls", "allow"),
            Row("bash:ls", "allow", via: "rule", rule: "r-1"),
            Row("bash:ls", "allow", via: "claude"),
            Row("bash:ls", "watch", via: "rule", rule: "r-1", would: "allow"),
            Row("tool:AskUserQuestion", "answer"),
            Row("bash:ls", "allow", ago: 8 * 86_400),
        });
        Assert.Single(w.Items);
        Assert.Equal(1, w.Items[0].Asked);
        Assert.Equal(1, w.ByRules);
    }

    [Fact]
    public void ShowsFiveAndSaysHowManyMore()
    {
        var w = Make(new[] { "bash:a", "bash:b", "bash:c", "bash:d", "bash:e", "bash:f", "bash:g" }.Select(s => Row(s, "allow")));
        Assert.Equal(DecisionWeek.Shown, w.Items.Count);
        Assert.Equal(2, w.More);
    }

    [Fact]
    public void ARecordYoungerThanAWeekSaysWhereItStarts()
    {
        var w = DecisionWeek.Make(new[] { Row("bash:ls", "allow", ago: 2 * 86_400) }, Array.Empty<RulesStore.Rule>(), Now);
        Assert.True(w.StartedLate);
        Assert.StartsWith("Since ", DecisionWeek.SpanText(w, Now));
    }

    [Fact]
    public void NothingAskedIsEmpty()
    {
        Assert.True(Make(Array.Empty<DecisionLedger.Record>()).IsEmpty);
        Assert.Contains("off", DecisionWeek.EmptyText(ledgerOn: false));
    }

    // MARK: - Honest figures

    [Fact]
    public void AMissingWaitMakesTheTotalAFloor()
    {
        var some = Make(new[] { Row("bash:ls", "allow", waited: 120), Row("bash:ls", "allow", waited: 0) });
        Assert.Equal("2× · at least 2m waited", DecisionWeek.Figure(some.Items[0]));
        var none = Make(new[] { Row("bash:ls", "allow", waited: 0) });
        Assert.Equal("1× · wait not recorded", DecisionWeek.Figure(none.Items[0]));
        var all = Make(new[] { Row("bash:ls", "allow", waited: 400) });
        Assert.Equal("1× · 6m waited", DecisionWeek.Figure(all.Items[0]));
    }

    [Fact]
    public void TheMixSaysHowYouAnswered()
    {
        var w = Make(new[] { Row("bash:rm", "deny"), Row("bash:rm", "always"), Row("bash:rm", "defer") });
        var text = DecisionWeek.Detail(w.Items[0], Now);
        Assert.StartsWith("Allowed 1, denied 1, sent 1 to the terminal", text);
        Assert.EndsWith("no rule", text);
    }

    // MARK: - The rules you wrote

    [Fact]
    public void AWatchingRuleSaysWhatItWouldHaveDone()
    {
        var rule = new RulesStore.Rule("r-1", "allow", "bash:npm test", Repo, mode: RulesStore.Mode.Watch, created: Now - 30 * 86_400);
        var rows = new List<DecisionLedger.Record>();
        for (var i = 0; i < 3; i++)
        {
            var s = $"s{i}";
            double ago = 3_600 * (i + 1);
            rows.Add(Row("bash:npm test", "watch", ago: ago + 5, waited: 0, via: "rule", session: s, rule: "r-1", would: "allow"));
            rows.Add(Row("bash:npm test", i == 2 ? "deny" : "allow", ago: ago, waited: 90, session: s));
        }
        rows.Add(Row("bash:npm test", "allow", waited: 90, session: "unseen"));
        var w = Make(rows, new[] { rule });
        var note = w.Items[0].Rule;
        Assert.NotNull(note);
        Assert.Equal(4, note!.Reachable);
        Assert.Equal(2, note.Agreement.Agreed);
        Assert.Equal(180, note.Agreement.AgreedWaited);
        Assert.Null(w.Items[0].Offer);
        Assert.Equal("watching allow rule in proj would have answered 3 of 4, about 3m · you went the other way 1×",
                     DecisionWeek.RuleClause(note, Now));
    }

    [Fact]
    public void AWatchingRuleCountsOnlyWhereItReaches()
    {
        var rule = new RulesStore.Rule("r-1", "allow", "bash:ls", Repo, mode: RulesStore.Mode.Watch, created: 0);
        var w = Make(new[] { Row("bash:ls", "allow"), Row("bash:ls", "allow", cwd: "/elsewhere") }, new[] { rule });
        Assert.Equal(1, w.Items[0].Rule?.Reachable);
    }

    /// Windows: a rule written for one folder reaches the answers given inside it
    /// whatever the case and the separators, and not a sibling that merely starts with
    /// its name.
    [Fact]
    public void AWatchingRuleReachesAWindowsFolderWhateverItsCase()
    {
        var rule = new RulesStore.Rule("r-1", "allow", "bash:ls", @"C:\Work\Proj", mode: RulesStore.Mode.Watch, created: 0);
        var w = Make(new[]
        {
            Row("bash:ls", "allow", cwd: @"c:\work\proj"), Row("bash:ls", "allow", cwd: "C:/Work/Proj/src"),
            Row("bash:ls", "allow", cwd: @"C:\Work\Project"),
        }, new[] { rule });
        Assert.Equal(2, w.Items[0].Rule?.Reachable);
    }

    [Fact]
    public void AnAnsweringRuleSaysWhatItDid()
    {
        var rule = new RulesStore.Rule("r-2", "deny", "bash:curl", mode: RulesStore.Mode.On);
        var w = Make(new[]
        {
            Row("bash:curl", "deny"), Row("bash:curl", "deny", via: "rule", rule: "r-2"),
            Row("bash:curl", "deny", via: "rule", rule: "r-2"),
        }, new[] { rule });
        Assert.Equal("answering deny rule everywhere took 2 itself", DecisionWeek.RuleClause(w.Items[0].Rule!, Now));
    }

    [Fact]
    public void AnOffRuleIsNamedAndNotOfferedAgain()
    {
        var rule = new RulesStore.Rule("r-3", "deny", "bash:rm", mode: RulesStore.Mode.Off);
        var w = Make(Times(6, () => Row("bash:rm", "deny")), new[] { rule });
        Assert.Null(w.Items[0].Offer);
        Assert.Equal("deny rule everywhere is off", DecisionWeek.RuleClause(w.Items[0].Rule!));
    }

    // MARK: - Write a rule…

    [Fact]
    public void TheSameAnswerFiveTimesOffersARuleThatStartsWatching()
    {
        var w = Make(Times(5, () => Row("bash:git push", "allow")));
        Assert.Equal("allow", w.Items[0].Offer);
        var p = DecisionWeek.Prefill(w.Items[0]);
        Assert.NotNull(p);
        Assert.Equal("allow", p!.Decision);
        Assert.Equal("bash:git push", p.Shape);
        Assert.Equal(Repo, p.Cwd);
        Assert.Equal(RulesStore.Mode.Watch, p.Mode);
        Assert.Empty(p.Id);
    }

    [Fact]
    public void AMixedOrShortRecordOffersNothing()
    {
        var mixed = Times(5, () => Row("bash:ls", "allow")).Append(Row("bash:ls", "deny"));
        Assert.Null(Make(mixed).Items[0].Offer);
        Assert.Null(Make(Times(4, () => Row("bash:ls", "allow"))).Items[0].Offer);
    }

    [Fact]
    public void AnApprovalThatCouldNeverAnswerIsNotOffered()
    {
        Assert.Null(Make(Times(5, () => Row("tool:WebFetch", "allow"))).Items[0].Offer);
        Assert.Null(Make(Times(5, () => Row("bash:ls", "allow", cwd: ""))).Items[0].Offer);
        // A refusal may apply anywhere, so it is still offered.
        Assert.Equal("deny", Make(Times(5, () => Row("tool:WebFetch", "deny"))).Items[0].Offer);
    }
}
