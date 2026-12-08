using AgentBar.Core.Recap;
using Xunit;

namespace AgentBar.Core.Tests.Recap;

/// AgentBar Wrapped (ported from `WrappedTests.swift`; its day-line half is in
/// `DayLogTests`, its arena half in `AgentArenaTests`): the sums, the honesty about
/// how much of the year there is, the slides and their timing, and what the cards say.
public sealed class WrappedTests
{
    internal static readonly TimeZoneInfo Prague = DayWrapTests.Prague;

    internal static double At(int h, int m = 0, int day = 7, int month = 10, TimeZoneInfo? zone = null) =>
        RecapTime.At(new DateTime(2026, month, 1).AddDays(day - 1).AddHours(h).AddMinutes(m), zone ?? Prague);

    /// A day line with `agents` id → (turns, seconds), each agent one session.
    internal static DayLog.Day Day(int d, int month, (string Id, int Turns, double Secs)[] agents, int answered = 0,
                                   int denied = 0, int peak = 1, TimeZoneInfo? zone = null)
    {
        var x = new DayLog.Day($"2026-{month:00}-{d:00}", At(0, day: d, month: month, zone: zone));
        foreach (var (id, n, secs) in agents)
        {
            x.Agents[id] = new DayLog.AgentDay
            {
                Sessions = 1, Seconds = secs,
                Turns = Enumerable.Repeat((int)secs / Math.Max(1, n), n).ToList(),
            };
            x.Sessions += 1;
            x.Timed += 1;
            x.AgentSeconds += secs;
            x.Projects["p"] = x.Projects.GetValueOrDefault("p") + secs;
        }
        x.Answered = answered;
        x.Denied = denied;
        x.Allowed = answered - denied;
        x.Peak = peak;
        x.PeakAt = x.Start + 14 * 3_600;
        return x;
    }

    // MARK: - The year

    [Fact]
    public void AYearAddsUpAndSaysWhereItStarts()
    {
        var now = At(12, day: 2, month: 12);
        var days = new[]
        {
            Day(14, 10, new[] { ("claude", 12, 3_600.0) }, answered: 5, denied: 1),
            Day(15, 10, new[] { ("claude", 4, 1_800.0), ("codex", 6, 7_200.0) }, answered: 3, peak: 2),
            Day(1, 11, new[] { ("gemini", 2, 600.0) }),
            // Last year's line is not this year's.
            new DayLog.Day("2025-12-31", At(0, day: 31, month: 12) - 365 * 86_400),
        };
        var w = Wrapped.Make(days, now, Prague);
        Assert.Equal(2026, w.Year);
        Assert.Equal(4, w.Sessions);
        Assert.Equal(3_600 + 1_800 + 7_200 + 600, w.AgentSeconds);
        Assert.True(w.Answered == 8 && w.Denied == 1 && w.Allowed == 7);
        Assert.Equal(new[] { "codex", "claude", "gemini" }, w.Agents.Select(a => a.Id));
        Assert.Equal(7_200, w.Agents[0].Seconds);
        Assert.Equal(9_000, w.BestDaySeconds);
        Assert.Equal(At(0, day: 15), w.BestDay);
        Assert.Equal(2, w.Peak);
        Assert.Equal(3, w.ActiveDays);
        // Honest about the span: the record starts on 14 October.
        Assert.True(w.Partial);
        Assert.Equal("2026 · since 14 Oct", w.SpanLine);
        Assert.Null(w.Months[8]);   // September has no record, which is not the same as nothing
        Assert.Equal(3_600 + 1_800 + 7_200, w.Months[9]);
        Assert.Equal(0, w.Months[11]);
    }

    /// macOS 90fcb6f: CI in UTC printed "since 13 Oct" for a line that starts at
    /// midnight 14 Oct in Prague. The year keeps the zone it was added up in, and
    /// every "since" on its cards names the day in that zone, whatever this PC's is.
    [Theory]
    [InlineData("Pacific/Honolulu")]
    [InlineData("UTC")]
    [InlineData("Asia/Tokyo")]
    public void TheSpanNamesTheDayInTheYearsZone(string drawnIn)
    {
        var now = At(12, day: 2, month: 12);
        var w = Wrapped.Make(new[] { Day(14, 10, new[] { ("claude", 12, 3_600.0) }) }, now, Prague);
        Assert.Equal(Prague.Id, w.Zone.Id);
        Assert.Equal("2026 · since 14 Oct", w.SpanLine);
        Assert.Equal("On this PC, since 14 Oct.", WrappedRenderer.ArenaSpan(w));
        // Named in another zone, midnight in Prague is another day — which is the bug.
        var other = TimeZoneInfo.FindSystemTimeZoneById(drawnIn);
        Assert.Equal(drawnIn == "Asia/Tokyo" ? "14 Oct" : "13 Oct", Wrapped.ShortDate(w.Since!.Value, other));
        // The intro slide's "Measured since" row says the same day.
        var c = new RecordingCanvas();
        WrappedRenderer.DrawStill(c, WrappedRenderer.Slide.Intro, w, new SizeD(1080, 1920));
        Assert.Contains("Measured since 14 Oct", c.Texts);
        Assert.Contains("2026 · since 14 Oct", c.Texts);
        Assert.Equal(Prague.Id, Wrapped.Placeholder(now, Prague).Zone.Id);
    }

    [Fact]
    public void AWholeYearSaysOnlyTheYear()
    {
        var now = At(12, day: 2, month: 12);
        var w = Wrapped.Make(new[] { Day(1, 1, new[] { ("claude", 3, 600.0) }) }, now, Prague);
        Assert.False(w.Partial);
        Assert.Equal("2026", w.SpanLine);
        Assert.All(w.Months, m => Assert.NotNull(m));
        Assert.Equal("On this PC, in 2026.", WrappedRenderer.ArenaSpan(w));
    }

    [Fact]
    public void SharingTakesTheProjectNamesOut()
    {
        var w = Wrapped.Make(new[] { Day(3, 3, new[] { ("claude", 3, 600.0) }) }, At(12, day: 2, month: 12), Prague);
        w.Projects = new[] { new DayWrap.ProjectShare("secret-client", 600, 1) };
        var safe = w.ShareSafe();
        Assert.Equal(new[] { "Project A" }, safe.Projects.Select(p => p.Name));
        Assert.Equal("secret-client", w.Projects[0].Name);   // the original is untouched
    }

    [Fact]
    public void YearStartIsLocalMidnightOnFirstJanuary()
    {
        var (y, s) = Wrapped.YearStart(At(12, day: 2, month: 12), Prague);
        Assert.Equal(2026, y);
        Assert.Equal(RecapTime.At(new DateTime(2026, 1, 1), Prague), s);
        var p = Wrapped.Placeholder(At(12), Prague);
        Assert.True(p.Pending);
        Assert.Equal(new[] { WrappedRenderer.Slide.Pending }, WrappedRenderer.Slides(p));
    }

    [Fact]
    public void HoursSwitchesToWholeHoursPastAHundred()
    {
        Assert.Equal("1,284h", Wrapped.Hours(1_284 * 3_600));
        Assert.Equal(HistoryDigest.Duration(5 * 3_600 + 42 * 60), Wrapped.Hours(5 * 3_600 + 42 * 60));
    }

    [Fact]
    public void ThePersonaIsReadWithTheYearsSums()
    {
        var days = new[]
        {
            Day(14, 10, new[] { ("claude", 12, 3_600.0), ("codex", 3, 600.0), ("gemini", 3, 600.0) }, peak: 3),
        };
        var w = Wrapped.Make(days, At(12, day: 2, month: 12), Prague);
        Assert.Equal("The Orchestrator", w.Persona.Title);
        // Named with the day, in the year's zone: 14:00 on 14 Oct.
        Assert.Equal("3 agents working at once at 14:00 on Wed 14 Oct.", w.Persona.Reason);
    }

    // MARK: - The slides

    [Fact]
    public void SlidesWithNothingBehindThemAreLeftOut()
    {
        var quiet = Wrapped.Make(new[] { Day(3, 3, new[] { ("claude", 3, 600.0) }) }, At(12, day: 2, month: 12), Prague);
        var slides = WrappedRenderer.Slides(quiet);
        Assert.DoesNotContain(WrappedRenderer.Slide.Approvals, slides);
        Assert.Equal(WrappedRenderer.Slide.Intro, slides[0]);
        Assert.Equal(WrappedRenderer.Slide.Summary, slides[^1]);
        Assert.Contains(WrappedRenderer.Slide.Arena, slides);
        Assert.Contains(WrappedRenderer.Slide.Persona, slides);
        Assert.Equal(new[] { WrappedRenderer.Slide.Empty }, WrappedRenderer.Slides(Wrapped.Make(Array.Empty<DayLog.Day>(), At(12), Prague)));
        Assert.Equal(new[] { WrappedRenderer.Slide.Pending }, WrappedRenderer.Slides(Wrapped.Placeholder()));
        var demo = WrapDemo.Year(zone: Prague);
        Assert.Equal(8, WrappedRenderer.Slides(demo).Count);
    }

    [Fact]
    public void TheTimelineMovesOneSlideAtATime()
    {
        const int n = 5;
        Assert.Equal(0, WrappedRenderer.Index(0, n));
        Assert.Equal(0, WrappedRenderer.Index(WrappedRenderer.SlideSeconds - 0.01, n));
        Assert.Equal(1, WrappedRenderer.Index(WrappedRenderer.SlideSeconds, n));
        Assert.Equal(n - 1, WrappedRenderer.Index(999, n));
        Assert.Equal(n - 1, WrappedRenderer.Index(double.MaxValue, n));
        Assert.Equal(0, WrappedRenderer.Index(-3, n));
        Assert.Equal(WrappedRenderer.SlideSeconds - WrappedRenderer.Transition, WrappedRenderer.Enters(1));
        var demo = WrapDemo.Year(zone: Prague);
        Assert.Equal(8 * WrappedRenderer.SlideSeconds + WrappedRenderer.FinalHold, WrappedRenderer.Duration(demo));
    }

    [Fact]
    public void ExportSizesAreNineBySixteen()
    {
        Assert.Equal((1080, 1920), WrappedRenderer.Pixels);
        Assert.Equal((540, 960), WrappedRenderer.GifPixels);
        Assert.Equal(12, WrappedRenderer.GifFps);
        Assert.Equal("AgentBar Wrapped 2026.mp4", WrapExportPlan.WrappedFileName(2026, "mp4"));
        Assert.Equal("slide-6-persona.png", WrappedRenderer.SlideFileName(5, WrappedRenderer.Slide.Persona));
    }

    // MARK: - Drawing

    [Fact]
    public void EverySlideOfTheDemoYearDrawsBalancedAndOnPaper()
    {
        var demo = WrapDemo.Year(zone: Prague);
        var size = new SizeD(1080, 1920);
        foreach (var slide in WrappedRenderer.Slides(demo))
        {
            var c = new RecordingCanvas();
            WrappedRenderer.DrawStill(c, slide, demo, size);
            Assert.Equal(0, c.Depth);
            var first = Assert.IsType<RecordingCanvas.FillOp>(c.Ops[0]);
            Assert.Equal(WrapStyle.Paper, first.Color);
            Assert.Contains("AgentBar Wrapped", c.Texts);
            Assert.Contains(c.Texts, t => t.Contains("free for Windows"));
        }
        // Mid-transition, two slides are drawn and the canvas still balances.
        var mid = new RecordingCanvas();
        WrappedRenderer.Draw(mid, WrappedRenderer.Enters(1) + 0.2, demo, size);
        Assert.Equal(0, mid.Depth);
        Assert.Contains($"{demo.Year}, with your agents", mid.Texts);
        Assert.Contains("Your approvals", mid.Texts);
    }

    [Fact]
    public void TheSummarySaysWhatTheYearCameTo()
    {
        var demo = WrapDemo.Year(zone: Prague);
        var c = new RecordingCanvas();
        WrappedRenderer.DrawStill(c, WrappedRenderer.Slide.Summary, demo, new SizeD(1080, 1920));
        Assert.Contains($"{demo.Year} in AgentBar", c.Texts);
        Assert.Contains("Agent time", c.Texts);
        Assert.Contains(Wrapped.Hours(demo.AgentSeconds), c.Texts);
        Assert.Contains($"You were {demo.Persona.Title}. ", c.Texts);
        var cells = WrappedRenderer.SummaryCells(demo);
        Assert.True(cells.Count % 2 == 0);
        Assert.Equal("Top agent", cells.First(x => x.Label == "Top agent").Label);
    }

    [Fact]
    public void TheMonthsChartDotsTheMonthsBeforeTheRecord()
    {
        var w = Wrapped.Make(new[] { Day(14, 10, new[] { ("claude", 12, 3_600.0) }) }, At(12, day: 2, month: 12), Prague);
        var c = new RecordingCanvas();
        WrappedRenderer.DrawStill(c, WrappedRenderer.Slide.Intro, w, new SizeD(1080, 1920));
        Assert.Contains("Through the year", c.Texts);
        // January to September: three dots each.
        Assert.Equal(9 * 3, c.Ops.OfType<RecordingCanvas.FillOp>().Count(o => o.Shape == "ellipse"));
    }

    [Fact]
    public void TheEmptyAndPendingSlidesSaySo()
    {
        var empty = Wrapped.Make(Array.Empty<DayLog.Day>(), At(12), Prague);
        var c = new RecordingCanvas();
        WrappedRenderer.Draw(c, 30, empty, new SizeD(1080, 1920));
        Assert.Contains("A quiet year.", c.Texts);
        var p = new RecordingCanvas();
        WrappedRenderer.Draw(p, 0, Wrapped.Placeholder(At(12), Prague), new SizeD(405, 720));
        Assert.Contains("Adding up the year…", p.Texts);
    }

    [Fact]
    public void ClipCutsWithAnEllipsis()
    {
        var c = new RecordingCanvas();
        var font = WrapStyle.Font(10);
        Assert.Equal("short", WrappedRenderer.Clip(c, "short", font, 1000));
        var cut = WrappedRenderer.Clip(c, "a rather long project name", font, 60);
        Assert.EndsWith("…", cut);
        Assert.True(c.Measure(cut, font).Width <= 60);
    }

    [Fact]
    public void SpokenNamesTheSpanAndTheArena()
    {
        var demo = WrapDemo.Year(zone: Prague);
        var s = WrappedRenderer.Spoken(demo);
        Assert.StartsWith($"AgentBar Wrapped, {demo.SpanLine}.", s);
        Assert.Contains($"You were {demo.Persona.Title}.", s);
        Assert.Contains(AgentArena.Spoken(demo.Arena.Ranked[0]), s);
        Assert.Equal("AgentBar Wrapped. Adding up the year.", WrappedRenderer.Spoken(Wrapped.Placeholder()));
    }

    [Fact]
    public void LoadAddsUpTheDayLinesOnDisk()
    {
        using var dir = new TempDir();
        var now = At(12, day: 2, month: 12);
        DayLog.Write(new[] { Day(14, 10, new[] { ("claude", 12, 3_600.0) }) }, DayLog.FilePath(dir.Path));
        var w = Wrapped.Load(now, Prague, () => Array.Empty<LedgerEntry>(), dir.Path);
        Assert.Equal(1, w.Sessions);
        Assert.Equal("2026 · since 14 Oct", w.SpanLine);
    }
}
