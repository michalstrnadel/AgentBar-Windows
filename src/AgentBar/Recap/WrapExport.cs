using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using AgentBar.Core.Recap;
using Microsoft.Win32;
using Shape = AgentBar.Core.Recap.WrapExportPlan.Shape;

namespace AgentBar.Recap;

/// The card leaving the app: a PNG (portrait or square), or the card building itself
/// as a short MP4 or a looping GIF. Every frame comes from `WrapRenderer`, so what is
/// shared is exactly what was on screen. The sizes, timing and words are Core's
/// (`WrapExportPlan`); this draws (`RecapBitmap`) and writes (`RecapEncoder`).
///
/// Everything that draws runs on the UI thread (WPF's `RenderTargetBitmap`).
public static class WrapExport
{
    // MARK: - Still

    /// The finished card at a shape's pixels (1080 × 1920 or 1080 × 1080).
    public static BitmapSource Card(DayWrap wrap, Shape shape)
    {
        var (w, h) = WrapExportPlan.Pixels(shape);
        return Frame(wrap, w, h, 0, still: true);
    }

    /// The card `seconds` into its build, at `width` × `height` pixels.
    public static BitmapSource Frame(DayWrap wrap, int width, int height, double seconds, bool still = false) =>
        RecapBitmap.Render(width, height, c => WrapRenderer.Draw(c, seconds, wrap, new SizeD(width, height), still),
                           RecapImages.Resolver);

    public static byte[] Png(BitmapSource bmp) => RecapBitmap.Png(bmp);

    /// The Trust Receipt: the same recap as a till slip, as tall as its lines. `scale` 2
    /// draws it for a high-DPI screen.
    public static BitmapSource Receipt(DayWrap wrap, double scale = 1)
    {
        var lines = ReceiptRenderer.Lines(wrap);
        var (w, h) = ReceiptRenderer.PixelSize(lines, scale);
        return RecapBitmap.Render(w, h, c =>
        {
            c.Scale(scale, scale);
            ReceiptRenderer.Draw(c, lines);
        }, RecapImages.Resolver);
    }

    /// Writes `bmp` as a PNG at `path`, atomically.
    public static void SavePng(BitmapSource bmp, string path)
    {
        var bytes = Png(bmp);
        WrapExportPlan.WriteAtomically(path, tmp => File.WriteAllBytes(tmp, bytes));
    }

    // MARK: - Moving

    /// The card building, as an H.264 MP4 at 30 fps: the build, then the finished card
    /// held long enough to read. Throws `RecapEncoderException` where this Windows has no
    /// H.264 encoder (check `RecapEncoder.Mp4Available` first and offer the GIF).
    public static Task WriteMp4Async(DayWrap wrap, string path, Shape shape = Shape.Story,
                                     IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var (w, h) = WrapExportPlan.Pixels(shape);
        var fps = WrapExportPlan.VideoFps;
        var frames = (int)(WrapExportPlan.MovingSeconds * fps);
        return RecapEncoder.EncodeAsync(path, RecapFormat.Mp4, w, h, fps, frames,
                                        n => Frame(wrap, w, h, (double)n / fps), progress, ct);
    }

    /// The card building, as a looping GIF: 540 × 960 at 15 fps — a size a post will
    /// take — dithered so the fades do not band. Past the build every frame is the same,
    /// so the hold is one frame shown for as long (`RecapEncoder` merges them), not dozens
    /// of copies.
    public static Task WriteGifAsync(DayWrap wrap, string path, Shape shape = Shape.Story,
                                     IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var (w, h) = WrapExportPlan.GifPixels(shape);
        var fps = (int)WrapExportPlan.GifFps;
        var frames = (int)Math.Round(WrapExportPlan.MovingSeconds * fps);
        return RecapEncoder.EncodeAsync(path, RecapFormat.Gif, w, h, fps, frames, n =>
        {
            var t = (double)n / fps;
            return Frame(wrap, w, h, t, still: t >= WrapRenderer.BuildSeconds);
        }, progress, ct, dither: true);
    }

    // MARK: - Clipboard

    /// The words that go with a copied card: its facts as a sentence each, from the
    /// recap as it leaves the PC (pass the share-safe one).
    public static string Text(DayWrap exported) => WrapExportPlan.Spoken(exported);

    /// Puts `bmp` on the clipboard as a bitmap and a PNG (which keeps its colours exact
    /// in apps that read it), with `text` beside it for apps that take only words.
    /// False when another app holds the clipboard and will not let go.
    public static bool Copy(BitmapSource bmp, string? text = null)
    {
        var data = new DataObject();
        data.SetImage(bmp);
        data.SetData("PNG", new MemoryStream(Png(bmp)), false);
        if (!string.IsNullOrEmpty(text)) data.SetText(text, TextDataFormat.UnicodeText);
        // The clipboard is one window's at a time: a busy one is asked again, briefly.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(data, copy: true);
                return true;
            }
            catch (ExternalException) // COMException: CLIPBRD_E_CANT_OPEN
            {
                Thread.Sleep(40);
            }
        }
        return false;
    }

    // MARK: - Where it goes

    /// Where the save dialog opens: the Desktop, as on the Mac (Pictures when there is
    /// no Desktop folder, as on some managed PCs).
    public static string DefaultFolder()
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (!string.IsNullOrEmpty(desktop) && Directory.Exists(desktop)) return desktop;
        var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        return !string.IsNullOrEmpty(pictures) ? pictures : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    /// The "Save as type" line for an extension.
    public static string Filter(string ext) => ext.ToLowerInvariant() switch
    {
        "png" => "PNG image (*.png)|*.png",
        "mp4" => "MPEG-4 video (*.mp4)|*.mp4",
        "gif" => "GIF animation (*.gif)|*.gif",
        _ => $"{ext.ToUpperInvariant()} file (*.{ext})|*.{ext}",
    };

    /// The save dialog, opened on `owner`: the chosen path, or null when cancelled.
    public static string? AskWhere(Window? owner, string fileName)
    {
        var ext = Path.GetExtension(fileName).TrimStart('.');
        var dialog = new SaveFileDialog
        {
            FileName = fileName,
            DefaultExt = "." + ext,
            AddExtension = true,
            Filter = Filter(ext),
            OverwritePrompt = true,
            InitialDirectory = DefaultFolder(),
        };
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }

    /// Shows the saved file in Explorer, selected — what the Mac does in the Finder.
    public static void Reveal(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false });
        }
        catch (Exception) { /* the file is saved; not seeing it is not an error */ }
    }

    // MARK: - Verification

    /// The card in both shapes, its share-safe twin, a strip of moments from the build,
    /// and the window, into `dir`. Offscreen: nothing opens. UI thread.
    public static async Task<bool> RenderForVerificationAsync(string dir, WrapRange range, bool demo, bool frames,
                                                              bool video = false, bool receipt = false)
    {
        Directory.CreateDirectory(dir);
        var wrap = demo ? WrapDemo.Wrap(range) : await Task.Run(() => DayWrap.Load(range, WrapWindow.LedgerSource(), WrapWindow.StampSource));
        var ok = true;
        void Write(Func<BitmapSource> draw, string name)
        {
            try { SavePng(draw(), Path.Combine(dir, name)); }
            catch (Exception) { ok = false; }
        }
        foreach (var shape in new[] { Shape.Story, Shape.Square })
        {
            Write(() => Card(wrap, shape), WrapExportPlan.CardName(shape, shared: false));
            Write(() => Card(wrap.ShareSafe(), shape), WrapExportPlan.CardName(shape, shared: true));
        }
        if (receipt)
        {
            Write(() => Receipt(wrap), "receipt.png");
            Write(() => Receipt(wrap.ShareSafe()), "receipt-shared.png");
        }
        if (frames)
        {
            foreach (var t in WrapExportPlan.VerificationMoments)
                Write(() => Frame(wrap, 540, 960, t), WrapExportPlan.BuildFrameName(t));
        }
        if (video)
        {
            // The made-up day's names are nobody's; a real day's leave as they would.
            var moving = demo ? wrap : wrap.ShareSafe();
            try
            {
                if (await RecapEncoder.ProbeMp4Async()) await WriteMp4Async(moving, Path.Combine(dir, "card.mp4"));
                await WriteGifAsync(moving, Path.Combine(dir, "card.gif"));
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"video: {e.Message}");
                ok = false;
            }
        }
        ok = WrapWindow.Shared.RenderForVerification(wrap, Path.Combine(dir, "window.png")) && ok;
        return ok;
    }
}
