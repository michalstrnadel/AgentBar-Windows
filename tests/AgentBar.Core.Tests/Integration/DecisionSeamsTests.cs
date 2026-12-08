using AgentBar.Core.Blast;
using AgentBar.Core.Integration;
using AgentBar.Core.Ledger;
using AgentBar.Core.Surfaces;
using AgentBar.Core.Tests.Rules;

namespace AgentBar.Core.Tests.Integration;

/// The decisions area behind the surfaces' seams: adapters, so the tests are about
/// what crosses the boundary unchanged and what is translated on the way.
public class DecisionSeamsTests
{
    [Fact]
    public void KindsTravelAsTheMacOSRawValues()
    {
        Assert.Equal("pipesToShell", BlastRadiusSeam.RawKind(BlastRadius.Kind.PipesToShell));
        Assert.Equal("outsideRepo", BlastRadiusSeam.RawKind(BlastRadius.Kind.OutsideRepo));
        var chip = BlastRadiusSeam.Convert(new BlastRadius.Chip(BlastRadius.Kind.Deletes, "deletes files", BlastRadius.Severity.High));
        Assert.Equal(new BlastChip("deletes", "deletes files", BlastSeverity.High), chip);
        // Every severity maps to the seam's one of the same rank.
        foreach (var s in Enum.GetValues<BlastRadius.Severity>())
            Assert.Equal(s.ToString(), ((BlastSeverity)(int)s).ToString());
    }

    [Fact]
    public void DurationsReadTheWayTheTodayLineSaysThem()
    {
        Assert.Equal("<1m", DecisionLedgerSeam.Duration(59));
        Assert.Equal("<1m", DecisionLedgerSeam.Duration(-5));
        Assert.Equal("34m", DecisionLedgerSeam.Duration(34 * 60 + 10));
        Assert.Equal("2h", DecisionLedgerSeam.Duration(7200));
        Assert.Equal("2h 10m", DecisionLedgerSeam.Duration(7800));
    }

    /// Answers and rules counted apart, the wait only when it is a minute or more, and
    /// nothing at all on a day with none.
    [Fact]
    public void TheWaitingLineKeepsTheTwoCountsApart()
    {
        var utc = TimeZoneInfo.Utc;
        var now = DateTimeOffset.FromUnixTimeSeconds(1_790_000_000 - 1_790_000_000 % 86_400 + 12 * 3600);
        var noon = now.ToUnixTimeSeconds();
        var records = new List<DecisionLedger.Record>
        {
            new() { Ts = noon - 60, Decision = "allow", Via = "click", Waited = 1200 },
            new() { Ts = noon - 30, Decision = "deny", Via = "island", Waited = 840 },
            new() { Ts = noon - 20, Decision = "allow", Via = "rule" },
            new() { Ts = noon - 10, Decision = "watch", Via = "rule" },
            new() { Ts = noon - 2 * 86_400, Decision = "allow", Via = "click", Waited = 9999 },
        };
        Assert.Equal("2 answered · 1 by your rules · they waited 34m on you",
            DecisionLedgerSeam.WaitingLine(records, now, utc));
        Assert.Equal("1 by your rules", DecisionLedgerSeam.WaitingLine(records.Skip(2).Take(2).ToList(), now, utc));
        Assert.Null(DecisionLedgerSeam.WaitingLine(Array.Empty<DecisionLedger.Record>(), now, utc));
    }

    /// No history, no hint: a first prompt says nothing about the past.
    [Fact]
    public void ThePastOfAPromptNeverSeenIsEmpty()
    {
        using var dir = new TempDir("agentbar-seam");
        var seam = new DecisionLedgerSeam(new DecisionLedger(Path.Combine(dir.Path, "d.jsonl"), () => true),
                                          () => Array.Empty<DecisionLedger.Record>());
        var past = seam.Past(R.Request(), R.Repo, hasRule: false);
        Assert.Null(past.Hint);
        Assert.False(past.PromoteAlways);
        Assert.Null(past.RuleOffer);
    }

    [Fact]
    public void ThePastCountsYourAnswersToThisShapeHere()
    {
        var shape = DecisionLedger.Shape(R.Request());
        var records = Enumerable.Range(0, 5).Select(i => new DecisionLedger.Record
        {
            Ts = 1_790_000_000 + i, Decision = "allow", Via = "click", Shape = shape, Cwd = R.Repo,
        }).ToList();
        using var dir = new TempDir("agentbar-seam");
        var seam = new DecisionLedgerSeam(new DecisionLedger(Path.Combine(dir.Path, "d.jsonl"), () => true), () => records);
        var past = seam.Past(R.Request(), R.Repo, hasRule: false);
        Assert.NotNull(past.Hint);
        Assert.Contains("5", past.Hint);
    }

    /// A demo answer is finished, never written: the seam hands it to the demo.
    [Fact]
    public void TheDemoSeamFinishesTheDemo()
    {
        var demo = new DemoApproval((_, _) => new Dummy());
        string? finished = null;
        demo.OnFinish = how => finished = how;
        demo.Start();
        var seam = new DemoApprovalSeam(demo);
        Assert.True(seam.IsDemo(demo.Request!));
        Assert.True(seam.IsDemo(demo.Session!));
        Assert.False(seam.IsDemo(R.Request()));
        seam.Finish("deny");
        Assert.Equal("deny", finished);
        Assert.False(demo.IsActive);
    }

    private sealed class Dummy : IDisposable { public void Dispose() { } }
}
