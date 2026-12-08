using AgentBar.Core.Recap;
using Xunit;
using Line = AgentBar.Core.Recap.ReceiptRenderer.Line;

namespace AgentBar.Core.Tests.Recap;

/// The Trust Receipt: a till slip of the recap, the same every time it is drawn,
/// and with no name on it that the shared card would not carry.
public sealed class ReceiptRendererTests
{
    private readonly DayWrap wrap = WrapDemo.Wrap(WrapRange.Today, reach: FakeReach.Of);

    private static string Text(IEnumerable<Line> lines) => string.Join("\n", lines.Select(l => l.Text));

    [Fact]
    public void TheSameRecapPrintsTheSameSlip()
    {
        var lines = ReceiptRenderer.Lines(wrap);
        var (w, h) = ReceiptRenderer.PixelSize(lines);
        Assert.Equal(576, w);
        Assert.Equal((1152, 2 * h), ReceiptRenderer.PixelSize(lines, 2));
        var a = new RecordingCanvas();
        var b = new RecordingCanvas();
        ReceiptRenderer.Draw(a, wrap);
        ReceiptRenderer.Draw(b, wrap);
        Assert.Equal(Drawn.Dump(a), Drawn.Dump(b));
        // Paper first, the height the slip says it is.
        var paper = Assert.IsType<RecordingCanvas.FillOp>(a.Ops[0]);
        Assert.Equal(h, paper.Rect.Height);
        Assert.Equal(WrapStyle.Paper, paper.Color);
        // The rules are dashed lines, the TOTAL is ruled twice above and below.
        Assert.Contains(a.Ops.OfType<RecordingCanvas.PolygonOp>(), p => p.Stroke);
    }

    [Fact]
    public void ItIsAsLongAsWhatItSays()
    {
        var empty = DayWrap.Make(WrapRange.Today, [], []);
        var shortSlip = ReceiptRenderer.Height(ReceiptRenderer.Lines(empty));
        var longSlip = ReceiptRenderer.Height(ReceiptRenderer.Lines(wrap));
        Assert.True(longSlip > shortSlip + 300);
        Assert.Contains("Nothing finished today.", Text(ReceiptRenderer.Lines(empty)));
        Assert.Contains("Still adding up.", Text(ReceiptRenderer.Lines(DayWrap.Placeholder(WrapRange.Today))));
    }

    [Fact]
    public void ItSaysWhatWasDecidedAndWhatWasStopped()
    {
        var lines = ReceiptRenderer.Lines(wrap);
        var all = Text(lines);
        Assert.Contains(lines, l => l.Kind == ReceiptRenderer.LineKind.Total && l.A == "TOTAL DECISIONS");
        Assert.Contains(Line.Item("stopped by auto mode", "3"), lines);
        Assert.Contains(Line.Item("denied by you", "2"), lines);
        Assert.Contains("TOOL CALLS", all);
        Assert.Contains("RISKIEST STOPPED", all);
        Assert.Contains("$ curl", all);
        Assert.Contains("COST, API PRICES", all);
        Assert.Contains("measured on 2 of", all);
        Assert.Equal(new[] { Line.Center("AgentBar · free and open source"), Line.Center("github.com/michalstrnadel/AgentBar") },
                     lines.TakeLast(2));
    }

    /// Shared, it names no project, no command line and no file — the reach and
    /// the counts are the point of posting it.
    [Fact]
    public void ASharedSlipNamesNothing()
    {
        var shared = Text(ReceiptRenderer.Lines(wrap.ShareSafe()));
        foreach (var name in new[] { "AgentBar\n", "landing-site", "api", "ml-notebooks", "curl", "get.example.dev", "Auth.swift" })
            Assert.DoesNotContain(name, shared);
        Assert.Contains("Project A", shared);
        Assert.Contains("(command not shown)", shared);
        Assert.Contains("pipes into a shell", shared);
        Assert.Contains("the same file", shared);
    }

    /// Everything the slip says was stopped is in its total: Claude Code's own
    /// refusals too, beside auto mode's and never as yours.
    [Fact]
    public void TheTotalCountsWhatClaudeCodeStopped()
    {
        var r = new LedgerEntry
        {
            Ts = wrap.Start + 60, Via = "claude", By = "rule", Decision = "deny", Tool = "Bash",
            Display = "Bash: sudo rm -r /opt/x", Shape = "bash:sudo",
        };
        var s = (long)wrap.Start;
        var one = HistoryStore.Record.FromJsonLine(
            $"{{\"agent\":\"claude\",\"sessionId\":\"x\",\"startedAt\":{s + 10},\"endedAt\":{s + 600},\"state\":\"done\"}}")!;
        var w = DayWrap.Make(WrapRange.Today, [one], [r], now: wrap.Start + 3_600);
        var lines = ReceiptRenderer.Lines(w);
        Assert.Equal(1, w.Receipt.ClaudeStopped);
        Assert.Contains(Line.Item("stopped by Claude Code", "1"), lines);
        Assert.Contains(Line.Total("TOTAL DECISIONS", "1"), lines);
        Assert.Equal("github · create_issue", ReceiptRenderer.ToolName("mcp__github__create_issue"));
        Assert.Equal("docket (MCP)", ReceiptRenderer.ToolName("mcp__docket__docket"));
        Assert.Equal("Bash", ReceiptRenderer.ToolName("Bash"));
    }

    [Fact]
    public void LongWordsWrapAtTheColumn()
    {
        Assert.Equal(new[] { "stopped by", "auto mode" }, ReceiptRenderer.Wrap("stopped by auto mode", 10));
        Assert.Equal(new[] { "abcde", "fghij", "kl" }, ReceiptRenderer.Wrap("abcdefghijkl", 5));
        Assert.Equal(41, ReceiptRenderer.Columns);
    }

    [Fact]
    public void TheRecordSaysHowItVerifies()
    {
        var w = wrap.Copy();
        w.Ledger = new LedgerStamp(LedgerStatus.Broken, "abcdef012345", 10, 8, 0);
        var all = Text(ReceiptRenderer.Lines(w));
        Assert.Contains("RECORD BROKEN", all);
        Assert.Contains("chain head abcdef012345", all);
        Assert.Contains("sealed 8 of 10", all);
        Assert.Contains("cut short or replaced", all);
        w.Ledger = new LedgerStamp(LedgerStatus.Empty, "", 0, 0, null);
        Assert.DoesNotContain("RECORD", Text(ReceiptRenderer.Lines(w)));
    }
}
