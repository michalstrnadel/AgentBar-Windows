using AgentBar.Core.Awake;
using AgentBar.Core.Sessions;
using AgentBar.Core.Usage;

namespace AgentBar.Core.Tests.Usage;

/// The per-session budget: off until a positive amount is set, flags a session
/// at or over it, and reads anything it does not understand as off.
[Collection(UsagePrefsCollection.Name)]
public sealed class CostBudgetTests : IDisposable
{
    private readonly TempDir dir = new("agentbar-budget");
    private readonly AwakePrefsStore saved = UsagePrefs.Store;
    private string PrefsFile => Path.Combine(dir.Path, "usage-prefs.json");

    public CostBudgetTests() => UsagePrefs.Store = new AwakePrefsStore(PrefsFile);

    public void Dispose()
    {
        UsagePrefs.Store = saved;
        dir.Dispose();
    }

    [Fact]
    public void OffByDefault()
    {
        Assert.Null(CostBudget.Limit);
        Assert.False(CostBudget.IsOver(1_000));
        Assert.Null(CostBudget.Note(1_000));
    }

    [Fact]
    public void RoundTripAndClearing()
    {
        CostBudget.Limit = 5;
        Assert.Equal(5, CostBudget.Limit);
        // Written to the file, and read back by a fresh store.
        Assert.Equal(5, new AwakePrefsStore(PrefsFile).Double(CostBudget.Key));
        Assert.True(CostBudget.IsOver(5));
        Assert.Equal("over your $5 budget", CostBudget.Note(6));
        CostBudget.Limit = 0;
        Assert.Null(CostBudget.Limit);
        Assert.False(new AwakePrefsStore(PrefsFile).Has(CostBudget.Key));
    }

    /// A value somebody typed into the file by hand is read the way a typed one is,
    /// and one that is not a budget is off.
    [Fact]
    public void AHandWrittenValueIsParsed()
    {
        File.WriteAllText(PrefsFile, """{"sessionCostBudget":"$2,50"}""");
        UsagePrefs.Store = new AwakePrefsStore(PrefsFile);
        Assert.Equal(2.5, CostBudget.Limit);
        File.WriteAllText(PrefsFile, """{"sessionCostBudget":true}""");
        UsagePrefs.Store = new AwakePrefsStore(PrefsFile);
        Assert.Null(CostBudget.Limit);
    }

    /// The seam `SessionStore.IsOverBudget` takes.
    [Fact]
    public void TheSeamReadsTheStoredBudget()
    {
        Func<double?, bool> seam = CostBudget.IsOver;
        Assert.False(seam(10));
        CostBudget.Limit = 5;
        Assert.True(seam(10));
        Assert.False(seam(null));
    }

    [Fact]
    public void ThresholdEdge()
    {
        Assert.False(CostBudget.IsOver(4.99, 5));
        Assert.True(CostBudget.IsOver(5, 5));
        Assert.True(CostBudget.IsOver(5.01, 5));
    }

    [Fact]
    public void NoCostIsNeverOver()
    {
        Assert.False(CostBudget.IsOver(null, 5));
        Assert.False(CostBudget.IsOver(double.NaN, 5));
        Assert.Null(CostBudget.Note(null, 5));
    }

    [Fact]
    public void BadPrefValuesAreOff()
    {
        object?[] bad = { null, "", "  ", "abc", "0", 0, -5, "-1", double.NaN, double.PositiveInfinity,
                          1_000_000, true, new[] { "5" }, Array.Empty<byte>() };
        foreach (var raw in bad) Assert.Null(CostBudget.Parse(raw));
    }

    [Fact]
    public void GoodPrefValues()
    {
        Assert.Equal(5, CostBudget.Parse(5));
        Assert.Equal(2.5, CostBudget.Parse(2.5));
        Assert.Equal(5, CostBudget.Parse("5"));
        Assert.Equal(5, CostBudget.Parse(" $5 "));
        Assert.Equal(2.5, CostBudget.Parse("2,50"));
        Assert.Equal(5, CostBudget.Parse(T.El("5")));
        Assert.Null(CostBudget.Parse(T.El("true")));
    }

    [Fact]
    public void TheWords()
    {
        Assert.Equal("$5", CostBudget.Amount(5));
        Assert.Equal("$2.50", CostBudget.Amount(2.5));
        Assert.Equal("over your $5 budget", CostBudget.Note(6.2, 5));
        Assert.Null(CostBudget.Note(4, 5));
    }
}

/// What a session cost, and its subagents, in a line (from `ModAgentsTests` and
/// `LiveFeedTests` on macOS).
public sealed class CostTextTests
{
    [Fact]
    public void CostReadsShort()
    {
        Assert.Null(CostText.Short(null));
        Assert.Null(CostText.Short(0));
        Assert.Equal("<$0.01", CostText.Short(0.004));
        Assert.Equal("$0.42", CostText.Short(0.4213));
        Assert.Equal("$13", CostText.Short(12.6));
    }

    [Fact]
    public void ASubagentInALine()
    {
        var a = new ModReport.Subagent { Type = "Explore", What = "list files", Model = "claude-haiku-5-5", Background = true, Since = 1_000 };
        Assert.Equal("Explore · list files · haiku · 2m · background", SubagentLine.Text(a, 1_150));
        Assert.Equal("fork", SubagentLine.Text(new ModReport.Subagent { Type = "fork" }, 0));
        Assert.Equal("Explore · <1m", SubagentLine.Text(new ModReport.Subagent { Type = "Explore", Since = 100 }, 130));
        Assert.Equal("some-model-x", SubagentLine.ShortModel("some-model-x"));
    }

    [Fact]
    public void SubagentsShareOneLine()
    {
        var a = new ModReport.Subagent { Type = "Explore", What = "find it" };
        var b = new ModReport.Subagent { Type = "code-reviewer", What = "review" };
        Assert.Null(SubagentLine.Summary(Array.Empty<ModReport.Subagent>(), 0));
        Assert.Equal("find it", SubagentLine.Summary(new[] { a }, 0));
        Assert.Equal("find it  +2", SubagentLine.Summary(new[] { a, b, a }, 0));
        Assert.Equal("Explore", SubagentLine.Summary(new[] { new ModReport.Subagent { Type = "Explore" } }, 0));
    }
}
