using System.IO;
using System.Windows.Media.Imaging;
using AgentBar.Core.Recap;
using Aspect = AgentBar.Core.Recap.ReplayExportPlan.Aspect;
using Shape = AgentBar.Core.Recap.WrapExportPlan.Shape;

namespace AgentBar.Recap;

/// A replay leaving the app: a frame as a PNG, or the clip as an MP4 or a GIF, every
/// frame from `ReplayRenderer` through `RecapEncoder` — the one drawing the window
/// shows, at another size. Sizes, frame times, GIF plans and names are Core's
/// (`ReplayExportPlan`).
///
/// Everything that draws runs on the UI thread (WPF's `RenderTargetBitmap`); the
/// encoder works on its own thread, and an encoder that stops answering ends in a
/// `RecapEncoderException`, never a spin (`RecapEncoder`, macOS b09f399 / 90fcb6f).
public static class ReplayExport
{
    /// A moment of the clip at `width` × `height` pixels.
    public static BitmapSource Frame(Replay r, double t, int width, int height) =>
        RecapBitmap.Render(width, height, c => ReplayRenderer.Draw(c, t, r, new SizeD(width, height)), RecapImages.Resolver);

    /// A moment as a still in one of the card's shapes (1080 × 1920 or 1080 × 1080).
    public static BitmapSource Frame(Replay r, double t, Shape shape)
    {
        var (w, h) = WrapExportPlan.Pixels(shape);
        return Frame(r, t, w, h);
    }

    /// A moment in one of the clip's shapes (1920 × 1080 or 1080 × 1920).
    public static BitmapSource Frame(Replay r, double t, Aspect aspect)
    {
        var (w, h) = ReplayExportPlan.Pixels(aspect);
        return Frame(r, t, w, h);
    }

    /// The clip as H.264 at 30 fps, full size. `path` gets the finished file or, on a
    /// cancel or a failure, nothing at all. Throws `RecapEncoderException` where this
    /// Windows has no H.264 encoder (`RecapEncoder.Mp4Available`; offer the GIF).
    public static Task WriteMp4Async(Replay r, string path, Aspect aspect = Aspect.Wide,
                                     IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var (w, h) = ReplayExportPlan.Pixels(aspect);
        var fps = ReplayExportPlan.VideoFps;
        var times = ReplayExportPlan.VideoFrameTimes(r.Duration, fps);
        return RecapEncoder.EncodeAsync(path, RecapFormat.Mp4, w, h, fps, times.Count,
                                        n => Frame(r, times[n], w, h), progress, ct);
    }

    /// The clip as a looping GIF under `budget` bytes: the first of `GifPlans` whose
    /// sampled frames say it will fit, and if the whole clip still comes out over, the
    /// next one. No dither: flat pixels compress well and dither would only add grain
    /// to them. Like the video, all or nothing at `path`: a cancel keeps what was there.
    public static async Task<ReplayExportPlan.GifPlan> WriteGifAsync(Replay r, string path, Aspect aspect = Aspect.Wide,
                                                                     int budget = ReplayExportPlan.GifBudget,
                                                                     IProgress<double>? progress = null,
                                                                     CancellationToken ct = default)
    {
        var plans = ReplayExportPlan.PlansToTry(p => EstimatedGifBytes(r, aspect, p), budget,
                                                () => ct.IsCancellationRequested);
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full) ?? ".";
        foreach (var plan in plans)
        {
            ct.ThrowIfCancellationRequested();
            var (w, h) = plan.PixelsFor(aspect);
            var (fps, repeat) = ReplayExportPlan.EncoderRate(plan.Fps);
            var times = ReplayExportPlan.GifFrameTimes(r.Duration, plan.Fps);
            // A picture drawn once is handed over `repeat` times: the encoder holds it.
            BitmapSource? held = null;
            var heldIndex = -1;
            BitmapSource Picture(int n)
            {
                var i = Math.Min(n / repeat, times.Count - 1);
                if (i != heldIndex) { held = Frame(r, times[i], w, h); heldIndex = i; }
                return held!;
            }
            var tmp = Path.Combine(dir, $".agentbar-replay-{Guid.NewGuid():N}.gif");
            try
            {
                await RecapEncoder.EncodeAsync(tmp, RecapFormat.Gif, w, h, fps, times.Count * repeat, Picture,
                                               progress, ct, dither: false);
                if (new FileInfo(tmp).Length <= budget)
                {
                    File.Move(tmp, full, overwrite: true);
                    return plan;
                }
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        throw new RecapEncoderException(ReplayExportPlan.TooLarge(budget));
    }

    /// A GIF's size from a handful of its frames, each encoded alone (see
    /// `ReplayExportPlan.EstimatedGifBytes`).
    public static double EstimatedGifBytes(Replay r, Aspect aspect, ReplayExportPlan.GifPlan plan, int samples = 6)
    {
        var (w, h) = plan.PixelsFor(aspect);
        var sizes = new List<long>();
        foreach (var t in ReplayExportPlan.SampleTimes(r.Duration, samples))
        {
            try
            {
                var encoder = new GifBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(Frame(r, t, w, h)));
                using var ms = new MemoryStream();
                encoder.Save(ms);
                sizes.Add(ms.Length);
            }
            catch (Exception e) when (e is NotSupportedException or InvalidOperationException or IOException)
            {
                // A frame that will not encode alone says nothing about the clip.
            }
        }
        return ReplayExportPlan.EstimatedGifBytes(sizes, r.Duration, plan);
    }

    // MARK: - Verification

    /// Frames across the clip in both shapes, the share-safe twin, the clip as a GIF
    /// (and an MP4 with `video`), and the window, into `dir`. Offscreen. UI thread.
    public static async Task<bool> RenderForVerificationAsync(string dir, bool video)
    {
        Directory.CreateDirectory(dir);
        var replay = ReplayDemo.Replay(named: true);
        var ok = true;
        void Write(Func<BitmapSource> draw, string name)
        {
            try { RecapBitmap.SavePng(draw(), Path.Combine(dir, name)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { ok = false; }
        }
        foreach (var t in ReplayExportPlan.VerificationMoments(replay.Duration))
            Write(() => Frame(replay, t, 540, 960), ReplayExportPlan.MomentName("replay", t));
        foreach (var b in replay.Level.Beats)
        {
            var t = (b.Arrive + b.Leave) / 2;
            Write(() => Frame(replay, t, 540, 960), ReplayExportPlan.MomentName("beat", t));
        }
        if (replay.Level.Bubbles.Count > 0)
        {
            var b = replay.Level.Bubbles[0];
            Write(() => Frame(replay, (b.From + b.To) / 2, Shape.Story), "replay-story-bubble.png");
            Write(() => Frame(replay, (b.From + b.To) / 2, Aspect.Wide), "replay-wide-bubble.png");
        }
        Write(() => Frame(replay, replay.Duration * 0.55, Shape.Square), "replay-square.png");
        Write(() => Frame(replay.ShareSafe(), replay.Duration * 0.55, Shape.Story), "replay-shared.png");
        foreach (var t in ReplayExportPlan.VerificationMoments(replay.Duration))
            Write(() => Frame(replay, t, Aspect.Wide), ReplayExportPlan.MomentName("wide", t));
        try
        {
            foreach (var a in ReplayExportPlan.Aspects)
            {
                var name = "replay-" + ReplayExportPlan.RawValue(a);
                await WriteGifAsync(replay, Path.Combine(dir, name + ".gif"), a);
                if (video) await WriteMp4Async(replay, Path.Combine(dir, name + ".mp4"), a);
            }
        }
        catch (Exception e) when (e is RecapEncoderException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"replay video: {e.Message}");
            ok = false;
        }
        ok = WrapWindow.Shared.RenderReplayForVerification(replay, replay.Duration * 0.4,
                                                           Path.Combine(dir, "replay-window.png")) && ok;
        return ok;
    }
}
