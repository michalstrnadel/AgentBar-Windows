using AgentBar.Core.Ledger;
using AgentBar.Core.Rules;

namespace AgentBar.Core.Tests.Ledger;

/// A suggestion comes only from the person's own repeated, unanimous answers, in
/// one directory, and never for what a rule already speaks for. A suggestion is only
/// ever a prefill for the sheet: nothing here writes a rule.
public sealed class RuleSuggestionsTests
{
    private const double Now = 1_800_000_000;
    private const string Repo = "/Users/someone/Projects/AgentBar";

    private static DecisionLedger.Record Row(string shape, string decision = "allow", string via = "app",
                                             string cwd = Repo, double ago = 3_600) =>
        new() { Ts = Now - ago, Shape = shape, Decision = decision, Via = via, Cwd = cwd, Display = shape };

    private static List<DecisionLedger.Record> Many(int n, Func<DecisionLedger.Record> make) =>
        Enumerable.Range(0, n).Select(_ => make()).ToList();

    private static List<RuleSuggestions.Suggestion> Make(IEnumerable<DecisionLedger.Record> rows,
                                                         IReadOnlyList<RulesStore.Rule>? rules = null,
                                                         IReadOnlySet<string>? dismissed = null) =>
        RuleSuggestions.Make(rows.ToList(), rules ?? Array.Empty<RulesStore.Rule>(),
                             dismissed ?? new HashSet<string>(), Now);

    [Fact]
    public void AHabitBecomesASuggestion()
    {
        var s = Make(Many(6, () => Row("bash:npm test")));
        Assert.Equal(new[] { "bash:npm test" }, s.Select(x => x.Shape));
        Assert.Equal("allow", s[0].Decision);
        Assert.Equal(6, s[0].Count);
    }

    [Fact]
    public void OneRefusalAmongTheAllowsIsNoHabit()
    {
        var rows = Many(8, () => Row("bash:npm test"));
        rows.Add(Row("bash:npm test", "deny"));
        Assert.Empty(Make(rows));
    }

    [Fact]
    public void OnlyThePersonsOwnAnswersCount()
    {
        var rows = Many(9, () => Row("bash:git status", via: "rule")).Concat(Many(9, () => Row("bash:git status", via: "claude")));
        Assert.Empty(Make(rows));
    }

    [Fact]
    public void OldAnswersAreNotAHabitAnyMore() =>
        Assert.Empty(Make(Many(9, () => Row("bash:ls", ago: 40 * 86_400))));

    [Fact]
    public void ARuleAlreadySpeaksForIt()
    {
        var rows = Many(6, () => Row("bash:npm test"));
        var rule = new RulesStore.Rule("r", "allow", "bash:npm test", Repo, mode: RulesStore.Mode.Off);
        Assert.Empty(Make(rows, new[] { rule }));
        var denyServer = new RulesStore.Rule("s", "deny", "tool:mcp__slack__*", "");
        var mcp = Many(6, () => Row("tool:mcp__slack__post", "deny"));
        Assert.Empty(Make(mcp, new[] { denyServer }));
    }

    /// Windows: a rule written for `C:\Work\Repo` already speaks for answers given in
    /// `c:\work\repo\sub`, and is not offered again beside it.
    [Fact]
    public void ARuleCoversTheSameWindowsFolderWhateverItsCase()
    {
        var rows = Many(6, () => Row("bash:npm test", cwd: @"c:\work\repo\sub"));
        var rule = new RulesStore.Rule("r", "allow", "bash:npm test", @"C:\Work\Repo", mode: RulesStore.Mode.Watch);
        Assert.Empty(Make(rows, new[] { rule }));
        // …but not a sibling whose name merely starts the same way.
        var sibling = Many(6, () => Row("bash:npm test", cwd: @"C:\Work\Repository"));
        Assert.Single(Make(sibling, new[] { rule }));
    }

    [Fact]
    public void NoApprovalForAToolThatNamesNoFile()
    {
        Assert.Empty(Make(Many(9, () => Row("tool:mcp__github__get_issue"))));
        Assert.Equal("deny", Make(Many(9, () => Row("tool:mcp__github__get_issue", "deny"))).FirstOrDefault()?.Decision);
    }

    [Fact]
    public void DismissedStaysAway()
    {
        var rows = Many(6, () => Row("bash:npm test"));
        Assert.Empty(Make(rows, dismissed: new HashSet<string> { $"bash:npm test|{Repo}" }));
    }

    [Fact]
    public void EachDirectoryIsItsOwnHabit()
    {
        var rows = Many(5, () => Row("bash:make")).Concat(Many(5, () => Row("bash:make", "deny", cwd: "/elsewhere")));
        Assert.Equal(new HashSet<string> { "allow", "deny" }, Make(rows).Select(s => s.Decision).ToHashSet());
    }

    [Fact]
    public void ASuggestionOpensInWatching()
    {
        var s = Make(Many(6, () => Row("bash:npm test")))[0];
        Assert.Equal(RulesStore.Mode.Watch, RuleSuggestions.Prefill(s).Mode);
    }
}
