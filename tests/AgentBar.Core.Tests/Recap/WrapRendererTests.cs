using System.Globalization;
using AgentBar.Core.Recap;
using Xunit;
using Op = AgentBar.Core.Recap.RecordingCanvas.Op;

namespace AgentBar.Core.Tests.Recap;

/// What a card drew, as text: the same picture is the same list of operations.
internal static class Drawn
{
    private static string N(double x) => x.ToString("0.###", CultureInfo.InvariantCulture);

    public static string Line(Op op) => op switch
    {
        RecordingCanvas.FillOp f => $"{f.Shape} {N(f.Rect.X)},{N(f.Rect.Y)},{N(f.Rect.Width)},{N(f.Rect.Height)} {f.Color:X8}",
        RecordingCanvas.PolygonOp p => $"{(p.Stroke ? "stroke" : "poly")} {string.Join(" ", p.Points.Select(q => N(q.X) + "," + N(q.Y)))} {p.Color:X8}",
        RecordingCanvas.TextOp t => $"text '{t.Text}' {N(t.Font.Size)} {t.Font.Weight} {t.Color:X8} {N(t.X)},{N(t.Y)},{N(t.Width)} {t.Align}",
        RecordingCanvas.ImageOp i => $"image {i.Key} {N(i.Rect.X)},{N(i.Rect.Y)},{N(i.Rect.Width)},{N(i.Rect.Height)} {N(i.Alpha)}",
        _ => op.ToString() ?? "",
    };

    public static string Dump(RecordingCanvas c) => string.Join("\n", c.Ops.Select(Line));

    public static uint ColorOf(Op op) => op switch
    {
        RecordingCanvas.FillOp f => f.Color,
        RecordingCanvas.PolygonOp p => p.Color,
        RecordingCanvas.TextOp t => t.Color,
        _ => 0,
    };

    /// The colours on the card that can be seen: what a sample of its pixels would find.
    public static int Colours(RecordingCanvas c) =>
        c.Ops.Select(ColorOf).Where(x => (x >> 24) >= 0x80).Select(x => x & 0xFFFFFF).Distinct().Count();

    /// A canvas that knows every agent's mark is twice as wide as it is tall.
    public static RecordingCanvas Canvas() => new() { Aspects = k => k.StartsWith("mark:", StringComparison.Ordinal) ? 2 : null };
}

/// The recap's picture: one card that builds and then holds, the same moment
/// draws the same picture, and a fact with nothing behind it gets no tile.
/// The Mac's tests compared pixels; these compare what was drawn (`RecordingCanvas`).
/// The PNG and GIF encoders themselves are the WPF side's and are not tested here.
public sealed class WrapRendererTests
{
    private readonly DayWrap wrap = WrapDemo.Wrap(WrapRange.Today, reach: FakeReach.Of);

    private static RecordingCanvas Render(DayWrap w, double t, double width = 270, double height = 480, bool still = false)
    {
        var c = Drawn.Canvas();
        WrapRenderer.Draw(c, t, w, new SizeD(width, height), still);
        Assert.Equal(0, c.Depth);
        return c;
    }

    [Fact]
    public void TheSameMomentDrawsTheSamePicture()
    {
        foreach (var range in WrapRanges.All)
        {
            var w = WrapDemo.Wrap(range, reach: FakeReach.Of);
            foreach (var t in new[] { 0.3, 1.2, 2.0 })
                Assert.Equal(Drawn.Dump(Render(w, t)), Drawn.Dump(Render(w, t)));
        }
    }

    [Fact]
    public void TheBuildEndsOnTheStillCard()
    {
        var end = Render(wrap, WrapRenderer.BuildSeconds);
        var still = Render(wrap, 0, still: true);
        Assert.Equal(Drawn.Dump(still), Drawn.Dump(end));
        // And it is built up, not there from the first frame.
        var start = Render(wrap, 0.05);
        Assert.NotEqual(Drawn.Dump(still), Drawn.Dump(start));
        Assert.True(Drawn.Colours(still) > Drawn.Colours(start));
    }

    [Fact]
    public void TheCardRendersInBothShapes()
    {
        Assert.Equal((1080, 1920), WrapExportPlan.Pixels(WrapExportPlan.Shape.Story));
        Assert.Equal((1080, 1080), WrapExportPlan.Pixels(WrapExportPlan.Shape.Square));
        var (sw, sh) = WrapExportPlan.Pixels(WrapExportPlan.Shape.Story);
        var story = Render(wrap.ShareSafe(), 0, sw, sh, still: true);
        var (qw, qh) = WrapExportPlan.Pixels(WrapExportPlan.Shape.Square);
        var square = Render(wrap.ShareSafe(), 0, qw, qh, still: true);
        Assert.True(Drawn.Colours(story) >= 6);
        Assert.True(Drawn.Colours(square) >= 6);
        // The square has less room, not a second design: fewer rows, the same card.
        Assert.Contains("Top agent", story.Texts);
        Assert.Contains("Top agent", square.Texts);
        Assert.Contains("Through the day", story.Texts);
        Assert.DoesNotContain("Through the day", square.Texts);
    }

    [Fact]
    public void AnEmptyDayStillDrawsACard()
    {
        var empty = DayWrap.Make(WrapRange.Today, [], []);
        Assert.Empty(WrapRenderer.TileFacts(empty));
        var c = Render(empty, 0, 1080, 1920, still: true);
        Assert.True(Drawn.Colours(c) >= 3);
        Assert.Contains("A quiet day.", c.Texts);
        Assert.Contains("Nothing has finished yet today. Come back when your agents have worked.", c.Texts);
    }

    [Fact]
    public void APendingCardSaysItIsStillAddingUp()
    {
        var c = Render(DayWrap.Placeholder(WrapRange.Week), 0, still: true);
        Assert.Contains("Adding up your week…", c.Texts);
        Assert.DoesNotContain("A quiet week.", c.Texts);
    }

    [Fact]
    public void EveryCardIsSignedForWindows()
    {
        var all = Render(wrap, 0, still: true).AllText;
        Assert.Contains("free for Windows", all);
        Assert.Contains(WrapStyle.HomeUrl, all);
        Assert.DoesNotContain("macOS", all);
    }

    [Fact]
    public void TheHeaderSaysTheDateAndTheRange()
    {
        var w = DayWrap.Make(WrapRange.Today, [DayWrapTests.Record("claude", "A", DayWrapTests.At(9), DayWrapTests.At(10))], [],
                             now: DayWrapTests.At(18), zone: DayWrapTests.Prague);
        var c = Render(w, 0, still: true);
        Assert.Contains("Wednesday, 7 October", c.Texts);
        Assert.Contains("Your day", c.Texts);
        Assert.Contains("1h", c.Texts);
        Assert.Equal("1 Oct – 7 Oct", WrapRenderer.DateLine(w with { Range = WrapRange.Week, Start = DayWrapTests.At(0, day: 1) }));
        Assert.Equal("09:00–10:00", WrapRenderer.HourLabel(w, 9));
        Assert.Equal("23:00–00:00", WrapRenderer.HourLabel(w, 23));
    }

    [Fact]
    public void AnAgentsMarkSitsBesideItsName()
    {
        var c = Drawn.Canvas();
        var w = wrap.Copy();
        w.Agents = new[] { new DayWrap.AgentShare("codex", "Codex", 3_600, 1) };
        WrapRenderer.Draw(c, 0, w, new SizeD(1080, 1920), still: true);
        Assert.Contains(c.Ops.OfType<RecordingCanvas.ImageOp>(), i => i.Key == "mark:codex");
        // Claude has no image: he is drawn in his own pixels.
        Assert.Null(WrapStyle.MarkKey("claude"));
    }

    [Fact]
    public void TilesAreOnlyTheFactsThatExist()
    {
        var facts = WrapRenderer.TileFacts(wrap).Select(t => t.Caption).ToList();
        Assert.Equal(new[] { "Top agent", "Changed", "Trust", "Your prompts", "Crossed paths" }, facts.Take(5));
        var bare = wrap.Copy();
        bare.ChangeMeasured = 0;
        bare.Waits = new DayWrap.WaitStats();
        var left = WrapRenderer.TileFacts(bare).Select(t => t.Caption).ToList();
        Assert.DoesNotContain("Changed", left);
        Assert.DoesNotContain("Trust", left);
        Assert.Equal("Top agent", left[0]);
    }

    [Fact]
    public void KeptAwakeIsATileOnlyWhenItHappened()
    {
        Assert.True(!WrapRenderer.TileFacts(wrap).Select(t => t.Caption).Contains("PC kept awake") || wrap.KeptAwake >= 60);
        var w = wrap.Copy();
        w.KeptAwake = 3 * 3600 + 20 * 60;
        w.KeptAwakeForAgents = w.KeptAwake;
        Assert.Equal("for your agents", WrapRenderer.TileFacts(w).First(t => t.Caption == "PC kept awake").Detail);
        w.KeptAwakeForAgents = 0;
        Assert.Equal("by Keep PC Awake", WrapRenderer.TileFacts(w).First(t => t.Caption == "PC kept awake").Detail);
        w.KeptAwake = 30;
        Assert.DoesNotContain("PC kept awake", WrapRenderer.TileFacts(w).Select(t => t.Caption));
    }

    [Fact]
    public void ASharedCardNamesNoProject()
    {
        var project = WrapRenderer.TileFacts(wrap.ShareSafe()).First(t => t.Caption == "Top project");
        Assert.Equal("Project A", project.Value);
        Assert.DoesNotContain("AgentBar", project.Detail);
    }

    [Fact]
    public void AScreenReaderReadsTheCard()
    {
        var spoken = WrapExportPlan.Spoken(wrap);
        Assert.Contains(wrap.Persona.Title, spoken);
        Assert.Contains("Top agent: Claude", spoken);
        Assert.Equal("Your week with agents. Adding it up.", WrapExportPlan.Spoken(DayWrap.Placeholder(WrapRange.Week)));
    }

    /// Trust: what was answered, and beside it — never in it — what auto mode
    /// stopped without asking anybody.
    [Fact]
    public void TheTrustTileSaysWhatWasStopped()
    {
        var tile = WrapRenderer.TileFacts(wrap).First(t => t.Caption == "Trust");
        Assert.Equal("27 answered", tile.Value);
        Assert.StartsWith("3 stopped by auto mode", tile.Detail);
        var onlyStopped = wrap.Copy();
        onlyStopped.Waits = new DayWrap.WaitStats { AutoRefused = new AutoRefusals { Count = 2 } };
        Assert.Equal("2 stopped", WrapRenderer.TileFacts(onlyStopped).First(t => t.Caption == "Trust").Value);
    }

    /// A week and a month are a skyline: columns that rise as the card builds,
    /// in the agents' colours, the same at every frame.
    [Fact]
    public void AWeekAndAMonthAreASkyline()
    {
        foreach (var range in new[] { WrapRange.Week, WrapRange.Month })
        {
            var w = WrapDemo.Wrap(range, reach: FakeReach.Of);
            Assert.Equal(range.Days(), w.Stacks.Count);
            Assert.Contains(w.Stacks, s => s.Count >= 2);
            var still = Render(w, 0, 540, 960, still: true);
            var rising = Render(w, 0.9, 540, 960);
            Assert.NotEqual(Drawn.Dump(still), Drawn.Dump(rising));
            // Claude's colour is on the columns' fronts, with a side in a darker tone of it.
            var claude = WrapStyle.OnPaper("claude");
            Assert.Contains(still.Ops.OfType<RecordingCanvas.FillOp>(), f => f.Shape == "rect" && f.Color == claude && f.Rect.Height > 1);
            Assert.Contains(still.Ops.OfType<RecordingCanvas.PolygonOp>(), p => p.Color == WrapStyle.Mix(claude, WrapStyle.Ink, 0.3));
            Assert.Contains(range == WrapRange.Week ? "Through the week" : "Through the month", still.Texts);
        }
        // And the month's card is not the week's.
        var week = Render(WrapDemo.Wrap(WrapRange.Week, reach: FakeReach.Of), 0, 540, 960, still: true);
        var month = Render(WrapDemo.Wrap(WrapRange.Month, reach: FakeReach.Of), 0, 540, 960, still: true);
        Assert.NotEqual(Drawn.Dump(week), Drawn.Dump(month));
    }

    // MARK: - Exports (the plan; the encoders are WPF's)

    [Fact]
    public void TheGifBuildsThenHoldsOneFrame()
    {
        var frames = WrapExportPlan.CardGifFrames();
        Assert.Equal(40, frames.Count);                       // 2.6 s at 15 fps, and the still
        Assert.All(frames.Take(39), f => Assert.False(f.Still));
        Assert.True(frames[^1].Still);
        Assert.Equal(WrapExportPlan.MovingSeconds - WrapRenderer.BuildSeconds, frames[^1].Delay, 6);
        Assert.Equal(1 / 15.0, frames[0].Delay, 6);
        Assert.Equal((540, 960), WrapExportPlan.GifPixels(WrapExportPlan.Shape.Story));
        // Hundredths alternate so 15 fps runs true: 7, 6, 7…
        Assert.Equal(0.07, WrapExportPlan.HeldDelay(0, 1, 15), 6);
        Assert.Equal(0.06, WrapExportPlan.HeldDelay(1, 2, 15), 6);
        Assert.Equal(0.02, WrapExportPlan.HeldDelay(3, 3, 15), 6);
        Assert.Equal(180, WrapExportPlan.FrameTimes(6, 30).Count());
    }

    [Fact]
    public void DitherIsFixedAndSmall()
    {
        var a = Enumerable.Repeat((byte)128, 8 * 8 * 4).ToArray();
        var b = a.ToArray();
        WrapExportPlan.Dither(a, 8, 8, 32, 4);
        WrapExportPlan.Dither(b, 8, 8, 32, 4);
        Assert.Equal(a, b);
        Assert.All(a.Where((_, i) => i % 4 < 3), v => Assert.InRange(v, 125, 130));
        Assert.All(a.Where((_, i) => i % 4 == 3), v => Assert.Equal(128, v));   // alpha untouched
    }

    [Fact]
    public void AGif87HeaderIsMarked89a()
    {
        using var dir = new TempDir();
        var p = dir.File("a.gif", "GIF87a....");
        WrapExportPlan.MarkGif89a(p);
        Assert.StartsWith("GIF89a", File.ReadAllText(p));
    }

    [Fact]
    public void AFailedWriteLeavesTheOldFile()
    {
        using var dir = new TempDir();
        var p = dir.File("card.png", "old");
        Assert.Throws<InvalidOperationException>(() =>
            WrapExportPlan.WriteAtomically(p, tmp => { File.WriteAllText(tmp, "half"); throw new InvalidOperationException(); }));
        Assert.Equal("old", File.ReadAllText(p));
        WrapExportPlan.WriteAtomically(p, tmp => File.WriteAllText(tmp, "new"));
        Assert.Equal("new", File.ReadAllText(p));
        Assert.Single(Directory.GetFiles(dir.Path));
    }

    [Fact]
    public void FilesAreNamedForTheRecapsLastDay()
    {
        var w = DayWrap.Placeholder(WrapRange.Week, DayWrapTests.At(18), DayWrapTests.Prague);
        Assert.Equal("AgentBar week 2026-10-07.mp4", WrapExportPlan.FileName(w, "mp4"));
        Assert.Equal("AgentBar day 2026-10-07 receipt.png",
                     WrapExportPlan.FileName(w with { Range = WrapRange.Today }, "png", WrapExportPlan.ReceiptSuffix));
        Assert.Equal("AgentBar Wrapped 2026.gif", WrapExportPlan.WrappedFileName(2026, "gif"));
        Assert.Equal("card-square-shared.png", WrapExportPlan.CardName(WrapExportPlan.Shape.Square, true));
        Assert.Equal("build-0.9s.png", WrapExportPlan.BuildFrameName(0.9));
    }

    [Fact]
    public void NothingLeavesBeforeTheNumbersAreIn()
    {
        Assert.Null(WrapExportPlan.Exported(DayWrap.Placeholder(WrapRange.Today), includeNames: true));
        Assert.Equal("Project A", WrapExportPlan.Exported(wrap, includeNames: false)!.Projects[0].Name);
        Assert.Equal("AgentBar", WrapExportPlan.Exported(wrap, includeNames: true)!.Projects[0].Name);
    }

    [Fact]
    public void TheShareMenuKeepsItsOrder()
    {
        var day = WrapExportPlan.ShareMenu(year: false).Where(i => i.Action != WrapExportPlan.ShareAction.Separator)
            .Select(i => i.Title).ToList();
        Assert.Equal(new[] { "Share…", "Save Image…", "Save Square Image…", "Save Video…", "Save GIF…", "Save Receipt…",
                             "Copy Receipt", "Save Agent Arena…", "Include Project Names" }, day);
        Assert.Contains(WrapExportPlan.ShareMenu(year: true), i => i.Action == WrapExportPlan.ShareAction.SaveWrappedVideo);
        Assert.Contains(WrapExportPlan.ShareMenu(year: false, more: true), i => i.Action == WrapExportPlan.ShareAction.More);
        Assert.Null(WrapExportPlan.RangeOf(3));
        Assert.Equal(WrapRange.Month, WrapExportPlan.RangeOf(2));
        Assert.Equal(2, WrapExportPlan.Segment(WrapRange.Month));
    }

    [Fact]
    public void TheCardClockBuildsOnceAndHolds()
    {
        var clock = new WrapCardClock();
        Assert.True(clock.Finished);
        clock.Build(reduceMotion: false);
        Assert.Equal(0, clock.Seconds);
        Assert.True(clock.Advance(5));                // a hitch counts as a tenth
        Assert.Equal(0.1, clock.Seconds, 6);
        for (var i = 0; i < 200; i++) clock.Advance(1 / 60.0);
        Assert.True(clock.Finished);
        Assert.False(clock.Building);
        Assert.False(clock.Advance(1));
        clock.Build(reduceMotion: true);
        Assert.True(clock.Finished);
    }
}
