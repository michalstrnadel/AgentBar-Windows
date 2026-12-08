using AgentBar.Core.Ledger;
using AgentBar.Core.Rules;
using AgentBar.Core.Wiring;

namespace AgentBar.Core.Tests.Ledger;

/// The Approvals card about what Claude Code decided without you, and the rules
/// list's note about it — as words, without a window.
public sealed class AnsweredWithoutYouTests
{
    private const double Now = 1_789_646_400;   // a noon

    private static DecisionLedger.Record Row(string decision = "allow", string by = "rule", string rule = "Bash(git:*)",
                                             string shape = "bash:git status", double ago = 60, string via = "claude",
                                             string cwd = "/repo") =>
        new()
        {
            Ts = Now - ago, Via = via, Decision = decision, By = by, Cwd = cwd,
            ClaudeRule = by == "rule" ? rule : "", Shape = shape,
        };

    private static AnsweredWithoutYou.Model Model(IEnumerable<DecisionLedger.Record> rows, bool installed = true,
                                                  bool ledgerOn = true) =>
        AnsweredWithoutYou.ModelOf(rows, installed, ledgerOn, Now, TimeZoneInfo.Utc);

    private static AnsweredWithoutYou.Tally Tally(int allowed, int denied) => new() { Allowed = allowed, Denied = denied };

    [Fact]
    public void TodayAndTheWeekAreCountedApart()
    {
        var m = Model(new[] { Row(), Row("deny"), Row(ago: 2 * 86_400), Row(ago: 8 * 86_400) });
        Assert.Equal(Tally(1, 1), m.Today);
        Assert.Equal(Tally(2, 1), m.Week);   // eight days ago is out
        Assert.Equal("Today 1 ran, 1 refused · last 7 days 2 ran, 1 refused", AnsweredWithoutYou.Lines(m).First());
    }

    [Fact]
    public void EachSourceIsNamed()
    {
        var m = Model(new[] { Row(), Row(), Row(rule: "Bash(npm test:*)"), Row(by: "mode"), Row("deny", by: "hook"), Row(by: "auto") });
        Assert.Equal(new[]
        {
            "Today 5 ran, 1 refused · last 7 days 5 ran, 1 refused",
            "Your Claude Code rule `Bash(git:*)` — 2 ran",
            "Your Claude Code rule `Bash(npm test:*)` — 1 ran",
            "Auto mode, instead of asking you — 1 ran",
            "Claude Code's permission mode — 1 ran",
            "A hook or another mod — 1 refused",
            "Most often: git status 5×",
            AnsweredWithoutYou.BlindSpotText,
        }, AnsweredWithoutYou.Lines(m));
    }

    /// The mod cannot see what auto mode settles after an `ask`, and the card says
    /// so every time it shows a number — never "everything that ran".
    [Fact]
    public void TheBlindSpotIsAlwaysSaid()
    {
        Assert.Equal(AnsweredWithoutYou.BlindSpotText, AnsweredWithoutYou.Lines(Model(new[] { Row() })).Last());
        Assert.DoesNotContain("everything", AnsweredWithoutYou.NothingText);
    }

    [Fact]
    public void AtMostFiveRulesThenTheRestTogether()
    {
        var rows = new List<DecisionLedger.Record>();
        for (var i = 0; i < 7; i++) rows.AddRange(Enumerable.Range(0, 10 - i).Select(_ => Row(rule: $"Bash(r{i}:*)")));
        var m = Model(rows);
        var titles = m.Sources.Select(s => s.Title).ToList();
        Assert.Equal(6, titles.Count);
        Assert.Equal("Your Claude Code rule `Bash(r0:*)`", titles.First());
        Assert.Equal("2 more of your rules", titles.Last());
        Assert.Equal(5 + 4, m.Sources.Last().Tally.Allowed);
    }

    [Fact]
    public void TheCommonestShapesComeFirstAndOnlyAllowsCount()
    {
        var m = Model(new[] { Row(shape: "bash:npm test"), Row(shape: "bash:npm test"), Row(), Row("deny", shape: "bash:rm"), Row(shape: "edit:src/*.swift") });
        Assert.Equal(new[] { "bash:npm test", "bash:git status", "edit:src/*.swift" }, m.Shapes.Select(s => s.Shape));
    }

    [Fact]
    public void YourOwnRowsAreNotOnThisCard()
    {
        var m = Model(new[] { Row(via: "app"), Row(via: "rule"), Row(via: "cli") });
        Assert.Equal(0, m.Week.Total);
        Assert.Equal(AnsweredWithoutYou.NothingText, m.Empty);
    }

    [Fact]
    public void EmptySaysWhy()
    {
        var none = Array.Empty<DecisionLedger.Record>();
        Assert.Equal(AnsweredWithoutYou.ModOffText, Model(none, installed: false).Empty);
        Assert.Equal(AnsweredWithoutYou.NothingText, Model(none, installed: true).Empty);
        Assert.Equal(AnsweredWithoutYou.LedgerOffText, Model(none, installed: true, ledgerOn: false).Empty);
        Assert.Equal(new[] { AnsweredWithoutYou.ModOffText }, AnsweredWithoutYou.Lines(Model(none, installed: false)));
        Assert.Contains("Settings ▸ Agents", AnsweredWithoutYou.ModOffText);
    }

    [Fact]
    public void TheModCountsAsOnBySwitchOrByWhatItWrote()
    {
        using var home = new TempDir("agentbar-awy");
        var root = Path.Combine(home.Path, ".agentbar");
        // The bundled copy every launch puts in mods/ is not the mod being on.
        Directory.CreateDirectory(Path.Combine(root, "mods", "claude"));
        Assert.False(AnsweredWithoutYou.ModInstalled(home.Path));
        var modsD = Path.Combine(root, "mods.d");
        Directory.CreateDirectory(modsD);
        File.WriteAllText(Path.Combine(modsD, ".ingested.json"), "{}");
        Assert.False(AnsweredWithoutYou.ModInstalled(home.Path));   // our own file is not the mod
        File.WriteAllText(Path.Combine(modsD, "s1.json"), "{}");
        Assert.True(AnsweredWithoutYou.ModInstalled(home.Path));
        File.Delete(Path.Combine(modsD, "s1.json"));
        File.WriteAllText(Path.Combine(root, WiringPrefs.EnabledFileName), "claude-mod\n");
        Assert.True(AnsweredWithoutYou.ModInstalled(home.Path));
    }

    // MARK: - The rules list's note

    private static RulesStore.Rule Rule(string decision = "allow", string shape = "bash:git status", string cwd = "/repo") =>
        new() { Id = "r-1", Decision = decision, Shape = shape, Cwd = cwd };

    [Fact]
    public void AnApprovingRuleHearsThatClaudeCodeAlreadyAllowsIt()
    {
        var rows = new[] { Row(rule: "Bash(git status:*)"), Row(rule: "Bash(git status:*)"), Row(rule: "Bash(git:*)"), Row(rule: "Bash(*)", cwd: "/elsewhere") };
        Assert.Equal("Bash(git status:*)", AnsweredWithoutYou.ClaudeAlreadyAllows(Rule(), rows, Now));
        Assert.Equal("Claude Code already allows this itself (`Bash(git status:*)`)", AnsweredWithoutYou.AlreadyAllowsNote("Bash(git status:*)"));
        // A subdirectory of the rule's directory is inside it.
        Assert.NotNull(AnsweredWithoutYou.ClaudeAlreadyAllows(Rule(), new[] { Row(cwd: "/repo/sub") }, Now));
    }

    /// Windows: the same folder in another case or with the other separator is the same
    /// folder, and a sibling that starts with its name is not.
    [Fact]
    public void TheNoteMatchesAWindowsFolderByComponent()
    {
        var rule = Rule(cwd: @"C:\Work\Repo");
        Assert.NotNull(AnsweredWithoutYou.ClaudeAlreadyAllows(rule, new[] { Row(cwd: @"c:\work\repo\sub") }, Now));
        Assert.Null(AnsweredWithoutYou.ClaudeAlreadyAllows(rule, new[] { Row(cwd: @"C:\Work\Repository") }, Now));
    }

    [Fact]
    public void TheNoteNeedsAnAllowByARuleThisWeekForTheSameShapeHere()
    {
        Assert.Null(AnsweredWithoutYou.ClaudeAlreadyAllows(Rule("deny"), new[] { Row() }, Now));
        Assert.Null(AnsweredWithoutYou.ClaudeAlreadyAllows(Rule(), new[] { Row(by: "mode") }, Now));
        Assert.Null(AnsweredWithoutYou.ClaudeAlreadyAllows(Rule(), new[] { Row("deny") }, Now));
        Assert.Null(AnsweredWithoutYou.ClaudeAlreadyAllows(Rule(), new[] { Row(ago: 8 * 86_400) }, Now));
        Assert.Null(AnsweredWithoutYou.ClaudeAlreadyAllows(Rule(), new[] { Row(shape: "bash:git push") }, Now));
        Assert.Null(AnsweredWithoutYou.ClaudeAlreadyAllows(Rule(), new[] { Row(cwd: "/repository") }, Now));
        Assert.Null(AnsweredWithoutYou.ClaudeAlreadyAllows(Rule(), new[] { Row(via: "app") }, Now));
    }

    [Fact]
    public void TheRulesTrailCarriesTheNote()
    {
        var r = Rule() with { Mode = RulesStore.Mode.On };
        var trail = RuleText.Trail(r, new[] { Row(rule: "Bash(git status:*)") }, Now);
        Assert.EndsWith("· Claude Code already allows this itself (`Bash(git status:*)`)", trail.Text);
        Assert.Contains("Claude Code already allows", trail.Tooltip);
    }
}
