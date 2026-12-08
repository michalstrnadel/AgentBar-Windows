using System.Globalization;

namespace AgentBar.Core.Recap;

/// The pure half of macOS's `ReplayExport`: a replay leaving the app as a frame
/// (PNG), or the clip as an MP4 or a GIF — the shapes, sizes, frame times, GIF plans
/// and file names. Every frame comes from `ReplayRenderer`, the one drawing the window
/// shows, at another size; the WPF `ReplayExport` only renders and encodes.
public static class ReplayExportPlan
{
    /// The clip's shape. Not a crop or a letterbox: `ReplayRenderer` lays the
    /// moment out again for each.
    public enum Aspect
    {
        /// 16:9 — a post, a README, a slide.
        Wide,
        /// 9:16 — stories and shorts.
        Tall,
    }

    public static readonly IReadOnlyList<Aspect> Aspects = new[] { Aspect.Wide, Aspect.Tall };

    public static (int Width, int Height) Pixels(Aspect a) => a == Aspect.Wide ? (1920, 1080) : (1080, 1920);

    public static string Title(Aspect a) => a == Aspect.Wide ? "16:9 — 1920 × 1080" : "9:16 — 1080 × 1920, for stories";

    /// What a saved file's name ends in.
    public static string Suffix(Aspect a) => a == Aspect.Wide ? "" : " 9x16";

    /// "wide", "tall" (Swift's raw values, for verification file names).
    public static string RawValue(Aspect a) => a == Aspect.Wide ? "wide" : "tall";

    /// A still frame in one of the card's shapes (`WrapExport.Shape`).
    public static (int Width, int Height) Pixels(WrapExportPlan.Shape s) => WrapExportPlan.Pixels(s);

    public const int VideoFps = 30;

    /// A GIF a post will take: "typical" is a whole clip, and a clip is at most
    /// `ReplayLevel.MaxSeconds`.
    public const int GifBudget = 8_000_000;

    /// How a GIF is drawn: a fraction of the clip's pixels and a frame rate.
    public readonly record struct GifPlan(double Scale, double Fps)
    {
        public (int Width, int Height) PixelsFor(Aspect a)
        {
            var (w, h) = Pixels(a);
            return ((int)Math.Round(w * Scale, MidpointRounding.AwayFromZero),
                    (int)Math.Round(h * Scale, MidpointRounding.AwayFromZero));
        }
    }

    /// Tried in order until one fits the budget: half size at 15 fps first, then
    /// smaller and slower. A GIF's delays are in hundredths, so every rate here
    /// is a whole number of them.
    public static readonly IReadOnlyList<GifPlan> GifPlans = new[]
    {
        new GifPlan(0.5, 15),
        new GifPlan(0.4, 12.5),
        new GifPlan(1.0 / 3, 10),
        new GifPlan(0.25, 10),
    };

    /// The MP4's frames: `(int)(seconds × fps)` of them, frame n at n / fps.
    public static IReadOnlyList<double> VideoFrameTimes(double seconds, int fps = VideoFps) =>
        WrapExportPlan.FrameTimes(seconds, fps).ToList();

    /// The GIF's frames: at least one, frame n at n / fps.
    public static IReadOnlyList<double> GifFrameTimes(double seconds, double fps)
    {
        var count = Math.Max(1, (int)(seconds * fps));
        return Enumerable.Range(0, count).Select(n => n / fps).ToList();
    }

    /// Where the GIF estimate samples the clip: the middles of `samples` equal parts.
    public static IReadOnlyList<double> SampleTimes(double duration, int samples = 6) =>
        Enumerable.Range(0, samples).Select(i => duration * (i + 0.5) / samples).ToList();

    /// A GIF's size from a handful of its frames, each encoded alone: every frame of
    /// a replay moves (the camera follows Clawd), so the clip is about its frame
    /// count times the average. A little over, if anything — a frame alone carries
    /// its own palette. `sampleBytes` are the encoded sizes of the samples drawn.
    public static double EstimatedGifBytes(IReadOnlyList<long> sampleBytes, double duration, GifPlan plan) =>
        sampleBytes.Count == 0 ? 0 : sampleBytes.Average() * duration * plan.Fps;

    /// The plans to try, in order: the first is the first whose estimate fits under
    /// 90 % of the budget (the last plan is always kept). `estimate` is asked lazily,
    /// so a fitting first plan costs one estimate.
    public static IReadOnlyList<GifPlan> PlansToTry(Func<GifPlan, double> estimate, int budget = GifBudget,
                                                     Func<bool>? isCancelled = null)
    {
        var start = 0;
        while (start < GifPlans.Count - 1 && estimate(GifPlans[start]) > budget * 0.9)
        {
            if (isCancelled?.Invoke() == true) throw new OperationCanceledException();
            start++;
        }
        return GifPlans.Skip(start).ToList();
    }

    /// "the GIF would be larger than 8 MB".
    public static string TooLarge(int budget) => $"the GIF would be larger than {budget / 1_000_000} MB";

    /// "AgentBar replay 2026-10-07 10.01.png", "… 9x16.mp4": named for when the turn
    /// began, in the PC's zone. Windows file names may not hold ':', hence the dot.
    public static string FileName(double realStart, string ext, string suffix = "", TimeZoneInfo? zone = null) =>
        $"AgentBar replay {RecapTime.Format(realStart, "yyyy-MM-dd HH.mm", zone ?? TimeZoneInfo.Local)}{suffix}.{ext}";

    // MARK: - The window's words

    public const string StillReading = "Still reading the turn — one moment.";
    public const string Copied = "This moment copied — paste it anywhere.";
    public const string Cancelled = "Cancelled — nothing saved.";
    public const string ReadingTurn = "Reading the turn…";
    public const string NamesTitle = "Include Project Names and Words";
    public const string NamesTip = "Off by default: a replay you post should not name your repositories or quote your agent.";
    public const string PlayTip = "Play or pause (Space)";
    public const string ShareTip = "Save this moment or the whole replay, or send it somewhere";
    public const string CancelTip = "Stop rendering; nothing is saved";

    /// What a screen reader hears for the canvas.
    public static string Spoken(Replay? r) =>
        r is null ? "Reading the turn" : "Replay of one turn: " + ReplayRenderer.Sentence(r.Level);

    /// The Share menu's rows, top to bottom.
    public enum ShareAction { Share, SaveImage, SaveSquareImage, SaveGif, SaveVideo, IncludeNames, BackToDay, Separator }

    public readonly record struct ShareItem(ShareAction Action, string Title);

    public static IReadOnlyList<ShareItem> ShareMenu()
    {
        var sep = new ShareItem(ShareAction.Separator, "");
        return new[]
        {
            new ShareItem(ShareAction.Share, "Share…"), sep,
            new ShareItem(ShareAction.SaveImage, "Save Image…"),
            new ShareItem(ShareAction.SaveSquareImage, "Save Square Image…"),
            new ShareItem(ShareAction.SaveGif, "Save as GIF…"),
            new ShareItem(ShareAction.SaveVideo, "Save as Video…"), sep,
            new ShareItem(ShareAction.IncludeNames, NamesTitle), sep,
            new ShareItem(ShareAction.BackToDay, "Back to Your Day"),
        };
    }

    // An encoder that stops answering ends in an error, never a spin (macOS b09f399,
    // 90fcb6f): that is `RecapEncoder`'s, on the limits `WrapExportPlan.FrameTimeout`
    // and `WrapExportPlan.FinishLimit(frames)` — the replay's video and GIF go through it.

    /// The GIF encoder counts whole frames a second; 12.5 fps is drawn at 25 with each
    /// picture handed over twice, which the encoder holds as one frame of the true delay.
    /// Returns the encoder's rate and how many of its frames one picture spans.
    public static (int Fps, int Repeat) EncoderRate(double fps)
    {
        for (var k = 1; k <= 100; k++)
        {
            var whole = fps * k;
            if (Math.Abs(whole - Math.Round(whole)) < 1e-9) return ((int)Math.Round(whole), k);
        }
        return ((int)Math.Round(fps), 1);
    }

    // MARK: - Verification

    /// "replay-04.5s.png" (Swift's `%04.1f`).
    public static string MomentName(string prefix, double t) =>
        $"{prefix}-{t.ToString("00.0", CultureInfo.InvariantCulture)}s.png";

    /// The moments the offscreen check draws: `n` across the clip, the last just short of its end.
    public static IReadOnlyList<double> VerificationMoments(double duration, int n = 8) =>
        Enumerable.Range(0, n).Select(i => duration * i / (n - 1) * 0.999).ToList();
}

/// A made-up turn for the verification render and the tests: a bug found, a
/// test that fails, a wait on you, a fix, a pass.
public static class ReplayDemo
{
    public static ReplayTurn Turn(double start = 1_790_000_000)
    {
        TimelinePeek.Entry Tool(double dt, string name, string arg) => new(start + dt, new LiveFeed.Item.Tool(name, arg));
        TimelinePeek.Entry Said(double dt, string text) => new(start + dt, new LiveFeed.Item.Said(text));
        return new ReplayTurn
        {
            Entries = new[]
            {
                Said(3, "Let me look at how the hook handles a timeout."),
                Tool(4, "Read", "permission.js"),
                Tool(9, "Grep", "timeoutMs"),
                Tool(14, "Read", "HookWiring.cs"),
                Tool(16, "Read", "Session.cs"),
                Said(40, "Found it: the prompt fires before the timer is cleared."),
                Tool(42, "Edit", "permission.js"),
                Tool(70, "Bash", "dotnet test --filter Permission"),
                Said(98, "One test still fails; the fixture expects the old order."),
                Tool(102, "Edit", "PermissionTests.cs"),
                Tool(480, "Bash", "dotnet test"),
                Tool(530, "WebFetch", "learn.microsoft.com"),
                Said(560, "All tests pass. The hook now times out quietly."),
            },
            Failures = new[] { new ReplayLevel.Failure(start + 92, Tests: true) },
            Prompted = start,
        };
    }

    public static IReadOnlyList<SessionTimeline.Segment> Segments(double start = 1_790_000_000) => new[]
    {
        new SessionTimeline.Segment(SessionTimeline.Phase.Working, start, start + 300),
        new SessionTimeline.Segment(SessionTimeline.Phase.Waiting, start + 300, start + 430),
        new SessionTimeline.Segment(SessionTimeline.Phase.Working, start + 430, start + 565),
    };

    public static Replay Replay(bool named, TimeZoneInfo? zone = null) =>
        new(Turn(), Segments(), project: "agentbar", named: named, zone: zone);
}
