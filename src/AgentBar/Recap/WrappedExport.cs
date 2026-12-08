using System.IO;
using System.Windows.Media.Imaging;
using AgentBar.Core.Recap;

namespace AgentBar.Recap;

/// Wrapped leaving the app: the sequence as an MP4 and a looping GIF, the summary
/// slide as a PNG, and the Agent Arena as a card of its own. Every frame comes from
/// `WrappedRenderer`, through the same writer Your Day uses (`RecapEncoder`). The
/// sizes are Core's (`WrappedRenderer.Pixels`, `GifPixels`, `GifFps`), so they are tested.
public static class WrappedExport
{
    /// One moment of the sequence at `width` × `height` pixels.
    public static BitmapSource Frame(Wrapped w, int width, int height, double t) =>
        RecapBitmap.Render(width, height, c => WrappedRenderer.Draw(c, t, w, new SizeD(width, height)),
                           RecapImages.Resolver);

    /// One slide, finished.
    public static BitmapSource Still(Wrapped w, WrappedRenderer.Slide slide, int width = 1080, int height = 1920) =>
        RecapBitmap.Render(width, height, c => WrappedRenderer.DrawStill(c, slide, w, new SizeD(width, height)),
                           RecapImages.Resolver);

    /// The Save Card PNG: the last slide (the summary, or the empty / pending one), still.
    public static BitmapSource SummaryCard(Wrapped w)
    {
        var slides = WrappedRenderer.Slides(w);
        var (pw, ph) = WrappedRenderer.Pixels;
        return Still(w, slides.Count > 0 ? slides[^1] : WrappedRenderer.Slide.Summary, pw, ph);
    }

    /// "Save Agent Arena…": the arena as its own card.
    public static BitmapSource ArenaCard(AgentArena a, string title, string span)
    {
        var (pw, ph) = WrappedRenderer.Pixels;
        return RecapBitmap.Render(pw, ph, c => WrappedRenderer.DrawArenaCard(c, a, title, span, new SizeD(pw, ph)),
                                  RecapImages.Resolver);
    }

    /// The whole sequence as an H.264 MP4, 1080 × 1920. Throws `RecapEncoderException`
    /// where this Windows has no H.264 encoder (`RecapEncoder.Mp4Available`). UI thread.
    public static Task WriteMp4Async(Wrapped w, string path, int fps = WrappedRenderer.VideoFps,
                                     IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var (pw, ph) = WrappedRenderer.Pixels;
        var frames = (int)(WrappedRenderer.Duration(w) * fps);
        return RecapEncoder.EncodeAsync(path, RecapFormat.Mp4, pw, ph, fps, frames,
                                        n => Frame(w, pw, ph, (double)n / fps), progress, ct);
    }

    /// Flat paper and ink: no dither, so a held slide is one frame shown for as
    /// long, and the file stays small. UI thread.
    public static Task WriteGifAsync(Wrapped w, string path, IProgress<double>? progress = null,
                                     CancellationToken ct = default)
    {
        var (gw, gh) = WrappedRenderer.GifPixels;
        var fps = (int)WrappedRenderer.GifFps;
        var frames = (int)Math.Round(WrappedRenderer.Duration(w) * fps);
        return RecapEncoder.EncodeAsync(path, RecapFormat.Gif, gw, gh, fps, frames,
                                        n => Frame(w, gw, gh, (double)n / fps), progress, ct, dither: false);
    }

    /// "Save Wrapped as Video…": the MP4 at `path`, and the GIF beside it under the
    /// same name. Returns what was written. Each lands whole or not at all
    /// (`RecapEncoder` writes beside and moves), so a cancel or a failure never leaves
    /// half a file. Where Windows has no H.264 encoder (N editions without the Media
    /// Feature Pack) only the GIF is written, and the caller is told so by the list.
    public static async Task<IReadOnlyList<string>> WriteVideoAsync(Wrapped w, string path,
                                                                    IProgress<double>? progress = null,
                                                                    CancellationToken ct = default)
    {
        var mp4 = string.Equals(Path.GetExtension(path), ".mp4", StringComparison.OrdinalIgnoreCase) ? path : path + ".mp4";
        var gif = Path.ChangeExtension(mp4, ".gif");
        var written = new List<string>();
        if (await RecapEncoder.ProbeMp4Async())
        {
            await WriteMp4Async(w, mp4, progress: new Progress<double>(p => progress?.Report(p * 0.6)), ct: ct);
            written.Add(mp4);
            await WriteGifAsync(w, gif, new Progress<double>(p => progress?.Report(0.6 + p * 0.4)), ct);
        }
        else
        {
            await WriteGifAsync(w, gif, progress, ct);
        }
        written.Add(gif);
        return written;
    }

    // MARK: - Verification and the README

    /// The made-up year (`WrapDemo.Year`) — or this PC's, without names — as every
    /// slide, the summary card, the arena card, and with `video` a GIF and an MP4,
    /// into `dir`. Offscreen: nothing opens. With `demo` false it reads (and brings up
    /// to date) `days.jsonl`; `ledger` is the decision ledger's rows. UI thread.
    public static async Task<bool> RenderForVerificationAsync(string dir, bool demo, bool video,
                                                              Func<IReadOnlyList<LedgerEntry>>? ledger = null)
    {
        Directory.CreateDirectory(dir);
        var w = demo ? WrapDemo.Year() : (await Task.Run(() => Wrapped.Load(ledger: ledger))).ShareSafe();
        var ok = true;
        void Write(Func<BitmapSource> draw, string name)
        {
            try { RecapBitmap.SavePng(draw(), Path.Combine(dir, name)); }
            catch (Exception) { ok = false; }
        }
        var slides = WrappedRenderer.Slides(w);
        for (var i = 0; i < slides.Count; i++)
        {
            var slide = slides[i];
            Write(() => Still(w, slide), WrappedRenderer.SlideFileName(i, slide));
        }
        Write(() => SummaryCard(w), "wrapped-card.png");
        Write(() => ArenaCard(w.Arena, $"{w.Year}", $"On this PC, in {w.Year}."), "arena.png");
        if (video)
        {
            try
            {
                if (RecapEncoder.Mp4Available) await WriteMp4Async(w, Path.Combine(dir, $"wrapped-{w.Year}.mp4"));
                await WriteGifAsync(w, Path.Combine(dir, $"wrapped-{w.Year}.gif"));
            }
            catch (Exception e) when (e is RecapEncoderException or IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"video: {e.Message}");
                ok = false;
            }
        }
        return ok;
    }
}
