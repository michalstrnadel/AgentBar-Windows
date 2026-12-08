using AgentBar.Core.Recap;
using Xunit;
using Aspect = AgentBar.Core.Recap.ReplayExportPlan.Aspect;

namespace AgentBar.Core.Tests.Recap;

/// A replay leaving the app: both shapes at their sizes, laid out again rather than
/// letterboxed, a GIF plan that steps down to fit its budget, a video as long as the
/// clip — and an encoder that stops answering ends in an error, never a spin
/// (macOS 1.68.0/1.68.1). The bytes themselves are the WPF side's.
public sealed class ReplayExportTests
{
    private readonly Replay replay = ReplayDemo.Replay(named: false);

    [Theory]
    [InlineData(Aspect.Wide)]
    [InlineData(Aspect.Tall)]
    public void AFrameIsTheAspectsSize(Aspect aspect)
    {
        var (w, h) = ReplayExportPlan.Pixels(aspect);
        Assert.True(aspect == Aspect.Wide ? w * 9 == h * 16 : w * 16 == h * 9);
        Assert.Equal(aspect == Aspect.Wide ? (1920, 1080) : (1080, 1920), (w, h));
        Assert.Equal(aspect == Aspect.Wide ? "" : " 9x16", ReplayExportPlan.Suffix(aspect));
        Assert.StartsWith(aspect == Aspect.Wide ? "16:9" : "9:16", ReplayExportPlan.Title(aspect));
    }

    [Fact]
    public void GifPlansStepDownInSizeAndRate()
    {
        var plans = ReplayExportPlan.GifPlans;
        Assert.Equal((960, 540), plans[0].PixelsFor(Aspect.Wide));
        Assert.Equal((540, 960), plans[0].PixelsFor(Aspect.Tall));
        Assert.Equal((640, 360), plans[2].PixelsFor(Aspect.Wide));
        foreach (var (a, b) in plans.Zip(plans.Skip(1)))
            Assert.True(b.Scale < a.Scale && b.Fps <= a.Fps);
    }

    [Fact]
    public void AFittingEstimateKeepsTheFirstPlan()
    {
        var asked = 0;
        var plans = ReplayExportPlan.PlansToTry(_ => { asked++; return 1_000; });
        Assert.Equal(ReplayExportPlan.GifPlans, plans);
        Assert.Equal(1, asked);
    }

    /// Over budget, the GIF steps down — fewer pixels, fewer frames — until it fits.
    [Fact]
    public void ATightBudgetStepsTheGIFDown()
    {
        var plans = ReplayExportPlan.PlansToTry(p => p.Scale >= 0.4 ? 10_000_000 : 1_000, 8_000_000);
        Assert.Equal(ReplayExportPlan.GifPlans[2], plans[0]);
        Assert.Equal(2, plans.Count);
        // Nothing fits: the last plan is still tried, and the writer then says so.
        var none = ReplayExportPlan.PlansToTry(_ => double.MaxValue, 1);
        Assert.Equal(ReplayExportPlan.GifPlans[^1], Assert.Single(none));
        Assert.Equal("the GIF would be larger than 8 MB", ReplayExportPlan.TooLarge(8_000_000));
        Assert.Throws<OperationCanceledException>(() => ReplayExportPlan.PlansToTry(_ => double.MaxValue, 1, () => true));
    }

    [Fact]
    public void TheEstimateIsTheAverageSampleTimesTheFrames()
    {
        var plan = ReplayExportPlan.GifPlans[0];
        Assert.Equal(100.0 * 10 * 15, ReplayExportPlan.EstimatedGifBytes(new long[] { 50, 150 }, 10, plan));
        Assert.Equal(0, ReplayExportPlan.EstimatedGifBytes(Array.Empty<long>(), 10, plan));
        var samples = ReplayExportPlan.SampleTimes(12);
        Assert.Equal(new[] { 1.0, 3, 5, 7, 9, 11 }, samples);
    }

    [Fact]
    public void AVideoIsAsLongAsTheClip()
    {
        var frames = ReplayExportPlan.VideoFrameTimes(replay.Duration);
        Assert.Equal((int)(replay.Duration * ReplayExportPlan.VideoFps), frames.Count);
        Assert.Equal(0, frames[0]);
        Assert.True(frames[^1] < replay.Duration);
        var gif = ReplayExportPlan.GifFrameTimes(replay.Duration, 15);
        Assert.True(gif.Count > 10, "a moving clip, not a still");
        Assert.True(gif.Count <= (int)(replay.Duration * 15) + 1);
        Assert.Single(ReplayExportPlan.GifFrameTimes(0, 15));
    }

    [Fact]
    public void AFileIsNamedForWhenTheTurnBegan()
    {
        var t = new DateTimeOffset(2026, 10, 7, 10, 1, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        Assert.Equal("AgentBar replay 2026-10-07 10.01.png", ReplayExportPlan.FileName(t, "png", zone: TimeZoneInfo.Utc));
        Assert.Equal("AgentBar replay 2026-10-07 10.01 9x16.mp4",
                     ReplayExportPlan.FileName(t, "mp4", ReplayExportPlan.Suffix(Aspect.Tall), TimeZoneInfo.Utc));
        Assert.DoesNotContain(':', ReplayExportPlan.FileName(t, "gif"));
        Assert.Equal("replay-04.5s.png", ReplayExportPlan.MomentName("replay", 4.5));
        var moments = ReplayExportPlan.VerificationMoments(10);
        Assert.Equal(8, moments.Count);
        Assert.True(moments[^1] < 10);
    }

    [Fact]
    public void TheShareMenuEndsWithTheWayBack()
    {
        var menu = ReplayExportPlan.ShareMenu();
        Assert.Equal(ReplayExportPlan.ShareAction.Share, menu[0].Action);
        Assert.Equal("Back to Your Day", menu[^1].Title);
        Assert.Contains(menu, i => i.Title == "Save as Video…");
        Assert.Contains(menu, i => i.Title == ReplayExportPlan.NamesTitle);
        Assert.Equal("Reading the turn", ReplayExportPlan.Spoken(null));
        Assert.StartsWith("Replay of one turn: one turn — ", ReplayExportPlan.Spoken(replay));
    }

    [Fact]
    public void AGifRateTheEncoderCannotCountIsDrawnTwiceAsFast()
    {
        Assert.Equal((15, 1), ReplayExportPlan.EncoderRate(15));
        Assert.Equal((25, 2), ReplayExportPlan.EncoderRate(12.5));
        Assert.Equal((10, 1), ReplayExportPlan.EncoderRate(10));
        // Two encoder frames of one picture are held as one frame of the plan's delay.
        Assert.Equal(WrapExportPlan.HeldDelay(0, 1, 12.5), WrapExportPlan.HeldDelay(0, 2, 25));
    }
}

/// Replay opens only from a click on a menu row: which rows get one, and what it replays.
public sealed class ReplayMenuTests
{
    [Fact]
    public void OnlyAClaudeCodeSessionOnThisPCCanBeReplayed()
    {
        var claude = T.Row(new { agent = "claude", state = "done", cwd = "/w/p", project = "p" }, "abc");
        var item = Assert.Single(ReplayMenu.Items(claude));
        Assert.Equal("Replay Last Turn…", item.Title);
        Assert.True(item.Enabled);
        Assert.Equal(ReplayMenu.ReplayAction, item.Action);
        Assert.Equal(new ReplayTurn.Subject("abc", "/w/p", "p", "claude"), item.Subject);
        Assert.Null(item.Subject.By);

        Assert.Empty(ReplayMenu.Items(T.Row(new { agent = "codex", state = "done" }, "c")));
        Assert.Empty(ReplayMenu.Items(T.Row(new { agent = "claude", state = "done", entrypoint = "cloud" }, "x")));
        Assert.Null(ReplayMenu.ItemFor(claude with { Id = "" }));
    }

    [Fact]
    public void YourDayReplaysTheLongestRunFromWhenItBegan()
    {
        var w = DayWrap.Make(WrapRange.Today, [], []);
        Assert.Empty(ReplayMenu.Items(w));
        w.Longest = new DayWrap.LongestRun("claude", "agentbar", "fix it", 600) { SessionId = "s1", From = 1_000, Cwd = "/w" };
        var item = Assert.Single(ReplayMenu.Items(w));
        Assert.Equal("Replay the Longest Run…", item.Title);
        Assert.Equal(ReplayMenu.ReplayLongestAction, item.Action);
        Assert.Equal(new ReplayTurn.Subject("s1", "/w", "agentbar", "claude", 1_001), item.Subject);
        w.Longest = w.Longest with { Agent = "codex" };
        Assert.Empty(ReplayMenu.Items(w));
        w.Longest = new DayWrap.LongestRun("claude", "p", "t", 1) { SessionId = "" };
        Assert.Empty(ReplayMenu.Items(w));
    }
}
