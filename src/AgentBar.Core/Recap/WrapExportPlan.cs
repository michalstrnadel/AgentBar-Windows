using System.Globalization;
using System.Text;

namespace AgentBar.Core.Recap;

/// The pure half of `WrapExport` and `WrapWindow`: sizes, timing, file names, the
/// window's words and the Share menu's rows, so the WPF window and its exports only
/// draw (`RecapBitmap` over `WrapRenderer.Draw`) and save.
///
/// The card leaving the app: a PNG (portrait or square), or the card building
/// itself as a short MP4 or a looping GIF. Every frame comes from `WrapRenderer`,
/// so what is shared is exactly what was on screen.
public static class WrapExportPlan
{
    public enum Shape { Story, Square }

    /// The export's pixels: 1080 × 1920 portrait, 1080 × 1080 square.
    public static (int Width, int Height) Pixels(Shape shape) =>
        shape == Shape.Story ? (1080, 1920) : (1080, 1080);

    /// How long a moving export runs: the build, then the finished card held long
    /// enough to read before it loops.
    public const double MovingSeconds = 6;

    /// The MP4's frame rate and its frames: `Frames(seconds, fps)` → each frame's time.
    public const int VideoFps = 30;

    public static IEnumerable<double> FrameTimes(double seconds, int fps)
    {
        var total = (int)(seconds * fps);
        for (var n = 0; n < total; n++) yield return (double)n / fps;
    }

    /// How long one frame may wait for the encoder, and the file for its last
    /// write. An encoder that failed never becomes ready again, and one that is
    /// wedged never answers: either way the export ends in an error instead of a
    /// spinner that runs forever.
    public const double FrameTimeout = 20;
    public const double FinishTimeout = 60;
    public const double FinishPerFrame = 1;

    /// The wait for the encoder to finish a clip of `frames` frames: it grows with it.
    public static double FinishLimit(int frames) => FinishTimeout + frames * FinishPerFrame;

    // MARK: - The card's GIF

    public const double GifFps = 15;

    /// The card building, as a looping GIF: half the shape's pixels (540 × 960) — a
    /// size a post will take.
    public static (int Width, int Height) GifPixels(Shape shape)
    {
        var (w, h) = Pixels(shape);
        return (w / 2, h / 2);
    }

    /// One GIF frame: when in the build, whether it is the still card, and how long it
    /// stays up (seconds). Past the build every frame is the same, so the hold is one
    /// frame shown for as long, not dozens of copies.
    public readonly record struct GifFrame(double At, bool Still, double Delay);

    public static List<GifFrame> CardGifFrames()
    {
        var building = (int)(WrapRenderer.BuildSeconds * GifFps);
        var out_ = new List<GifFrame>();
        for (var n = 0; n <= building; n++)
        {
            var last = n == building;
            out_.Add(new GifFrame(n / GifFps, last, last ? MovingSeconds - WrapRenderer.BuildSeconds : 1 / GifFps));
        }
        return out_;
    }

    /// A GIF counts delays in hundredths: each frame's is its end minus its start,
    /// both rounded, so 15 fps alternates 7s and 6s and the clip runs its true length
    /// instead of drifting 5 % long. A frame held from `from` until `end` (frame
    /// numbers) stays this many seconds, never under 0.02.
    public static double HeldDelay(int from, int end, double fps)
    {
        int Hundredths(int frame) => (int)Math.Round(frame * 100 / fps, MidpointRounding.AwayFromZero);
        return Math.Max(2, Hundredths(end) - Hundredths(from)) / 100.0;
    }

    /// A GIF has 256 colours, and a fading element passes through more than that:
    /// quantised as they are, its edges come out as steps. A fixed 4 × 4 ordered
    /// pattern of ±3 levels breaks the steps up into a grain the eye reads as a
    /// fade — and, being fixed, it does not crawl from frame to frame as noise would.
    /// `pixels` is 8 bits a sample, `bytesPerPixel` samples a pixel (3 or 4), and the
    /// first three samples of each pixel are dithered (BGR or RGB alike).
    public static void Dither(byte[] pixels, int width, int height, int stride, int bytesPerPixel)
    {
        if (bytesPerPixel < 3) return;
        int[] bayer = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                // Swift's `/` truncates toward zero, as C#'s does.
                var d = (bayer[(y & 3) * 4 + (x & 3)] - 8) * 3 / 8;
                var p = y * stride + x * bytesPerPixel;
                for (var c = 0; c < 3; c++) pixels[p + c] = (byte)Math.Clamp(pixels[p + c] + d, 0, 255);
            }
        }
    }

    /// Encoders head their GIFs "GIF87a" while writing the frame delays and the loop,
    /// which only 89a defines. Browsers forgive it; a strict decoder plays such a file
    /// once, or as a still. Three bytes say what the file already is.
    public static void MarkGif89a(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.ReadWrite);
        var head = new byte[6];
        if (f.Read(head, 0, 6) != 6 || Encoding.ASCII.GetString(head) != "GIF87a") return;
        f.Seek(3, SeekOrigin.Begin);
        f.Write(Encoding.ASCII.GetBytes("89a"));
    }

    // MARK: - GIF bytes (the WPF encoder writes frames; these stitch them into a loop)

    /// The head of a looping GIF89a `width` × `height`: the logical screen with no
    /// global colour table (every frame brings its own), then the NETSCAPE2.0 extension
    /// that says loop forever. 89a, because only 89a defines the delays and the loop.
    public static byte[] GifHead(int width, int height)
    {
        if (width is <= 0 or > ushort.MaxValue || height is <= 0 or > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(width), "a GIF is 1…65535 pixels a side");
        var b = new List<byte>(32);
        b.AddRange(Encoding.ASCII.GetBytes("GIF89a"));
        b.Add((byte)width); b.Add((byte)(width >> 8));
        b.Add((byte)height); b.Add((byte)(height >> 8));
        b.Add(0x70); // no global table, 8-bit colour resolution
        b.Add(0);    // background colour index
        b.Add(0);    // square pixels
        b.AddRange(new byte[] { 0x21, 0xFF, 0x0B });
        b.AddRange(Encoding.ASCII.GetBytes("NETSCAPE2.0"));
        b.AddRange(new byte[] { 0x03, 0x01, 0x00, 0x00, 0x00 }); // loop count 0: forever
        return b.ToArray();
    }

    /// A Graphic Control Extension: the next frame stays up `seconds` (in hundredths,
    /// never under 0.02 s, which is what browsers honour), is left in place when the next
    /// comes, and has no transparent colour.
    public static byte[] GifFrameControl(double seconds)
    {
        var h = Math.Clamp((int)Math.Round(seconds * 100, MidpointRounding.AwayFromZero), 2, ushort.MaxValue);
        return new byte[] { 0x21, 0xF9, 0x04, 0x04, (byte)h, (byte)(h >> 8), 0x00, 0x00 };
    }

    /// The GIF's trailer.
    public const byte GifTrailer = 0x3B;

    /// The first image in a whole GIF file (as an encoder wrote it for one frame), as a
    /// block that can follow a `GifFrameControl` in a file of many: its descriptor, a
    /// local colour table — the file's global one moved in when the image had none — and
    /// its LZW data. Extensions the encoder wrote (its own control, comments) are dropped.
    public static byte[] GifImageBlock(byte[] gif)
    {
        if (gif.Length < 13 || gif[0] != (byte)'G' || gif[1] != (byte)'I' || gif[2] != (byte)'F')
            throw new InvalidDataException("not a GIF");
        var lsd = gif[10];
        var globalBits = lsd & 0x07;
        byte[]? global = null;
        var pos = 13;
        if ((lsd & 0x80) != 0)
        {
            var len = 3 * (1 << (globalBits + 1));
            if (pos + len > gif.Length) throw new InvalidDataException("the GIF's colour table is cut short");
            global = gif.AsSpan(pos, len).ToArray();
            pos += len;
        }
        while (pos < gif.Length)
        {
            switch (gif[pos])
            {
                case 0x21: // an extension: its label, then sub-blocks
                    pos = SkipSubBlocks(gif, pos + 2);
                    break;
                case 0x2C:
                {
                    if (pos + 10 > gif.Length) throw new InvalidDataException("the GIF's image is cut short");
                    var start = pos;
                    var packed = gif[pos + 9];
                    pos += 10;
                    if ((packed & 0x80) != 0) pos += 3 * (1 << ((packed & 0x07) + 1));
                    pos++; // LZW minimum code size
                    pos = SkipSubBlocks(gif, pos);
                    if (pos > gif.Length) throw new InvalidDataException("the GIF's image is cut short");
                    var image = gif.AsSpan(start, pos - start);
                    if ((packed & 0x80) != 0 || global is null) return image.ToArray();
                    // The palette came as the file's global table: make it this frame's own
                    // (keeping the interlace bit; the table is not sorted).
                    var out_ = new byte[image.Length + global.Length];
                    image[..10].CopyTo(out_);
                    out_[9] = (byte)((packed & 0x40) | 0x80 | globalBits);
                    global.CopyTo(out_, 10);
                    image[10..].CopyTo(out_.AsSpan(10 + global.Length));
                    return out_;
                }
                default:
                    throw new InvalidDataException("the GIF has no image");
            }
        }
        throw new InvalidDataException("the GIF has no image");
    }

    private static int SkipSubBlocks(byte[] gif, int pos)
    {
        while (pos < gif.Length && gif[pos] != 0) pos += gif[pos] + 1;
        return pos + 1;
    }

    /// Writes through `body` into a private file beside `path`, then moves the finished
    /// file onto `path` in one step. Whatever `body` throws — a cancel included —
    /// `path` is left as it was: never a half-written file.
    public static void WriteAtomically(string path, Action<string> body)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".";
        var tmp = Path.Combine(dir, $".agentbar-export-{Guid.NewGuid():N}{Path.GetExtension(path)}");
        try
        {
            body(tmp);
            if (!File.Exists(tmp)) throw new IOException("nothing was written");
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    // MARK: - Verification renders

    /// The moments of the build the offscreen check draws, at 540 × 960.
    public static readonly IReadOnlyList<double> VerificationMoments = new[] { 0.2, 0.5, 0.9, 1.3, 1.8, 2.4 };

    /// "build-0.9s.png".
    public static string BuildFrameName(double t) =>
        "build-" + t.ToString("0.0", CultureInfo.InvariantCulture) + "s.png";

    /// "card-story.png", "card-square-shared.png".
    public static string CardName(Shape shape, bool shared) =>
        $"card-{(shape == Shape.Story ? "story" : "square")}{(shared ? "-shared" : "")}.png";

    // MARK: - The window (WrapWindow)

    /// The card's view, in device-independent units, and the bar under it.
    public const double CardWidth = 405, CardHeight = 720, BarHeight = 60;

    /// The range control's segments, in order; the last is Wrapped (the year).
    public static readonly IReadOnlyList<string> Segments = new[] { "Today", "Week", "Month", "Year" };

    public static readonly IReadOnlyDictionary<int, string> SegmentTips = new Dictionary<int, string>
    {
        [2] = "The last 30 days",
        [3] = "AgentBar Wrapped: this year, from where AgentBar's record begins",
    };

    /// Which segment shows a range; `WrapRanges.All.Count` (3) is the year.
    public static int Segment(WrapRange r) => r switch { WrapRange.Today => 0, WrapRange.Week => 1, _ => 2 };

    /// The range a segment selects; null for the year (and the year only).
    public static WrapRange? RangeOf(int segment) =>
        segment == Segments.Count - 1 ? null : segment >= 0 && segment < WrapRanges.All.Count ? WrapRanges.All[segment] : WrapRange.Today;

    public const string CopyTip = "Copy the card as an image (Ctrl+C)";
    public const string ShareTip = "Save the card or a video of it, or send it somewhere";
    public const string NamesTip = "Off by default: a card you post should not name your private repositories.";

    /// What the Share menu's rows do. `Share` is the system share sheet; `More` is where
    /// rows another feature hangs on (a Replay of the longest run) go.
    public enum ShareAction
    {
        Share, SaveImage, SaveSquareImage, SaveVideo, SaveGif, SaveReceipt, CopyReceipt, SaveArena,
        SaveWrappedCard, SaveWrappedVideo, More, IncludeNames, Separator,
    }

    public readonly record struct ShareItem(ShareAction Action, string Title);

    /// The Share menu, top to bottom: everything that takes the card somewhere. `year`
    /// is Wrapped on screen; `more` says whether another feature has rows to add.
    public static List<ShareItem> ShareMenu(bool year, bool more = false)
    {
        var sep = new ShareItem(ShareAction.Separator, "");
        var out_ = new List<ShareItem> { new(ShareAction.Share, "Share…"), sep };
        if (year)
        {
            out_.Add(new(ShareAction.SaveWrappedCard, "Save Card…"));
            out_.Add(new(ShareAction.SaveWrappedVideo, "Save Wrapped as Video…"));
            out_.Add(new(ShareAction.SaveArena, "Save Agent Arena…"));
            out_.Add(sep);
            out_.Add(new(ShareAction.IncludeNames, "Include Project Names"));
            return out_;
        }
        out_.Add(new(ShareAction.SaveImage, "Save Image…"));
        out_.Add(new(ShareAction.SaveSquareImage, "Save Square Image…"));
        out_.Add(new(ShareAction.SaveVideo, "Save Video…"));
        out_.Add(new(ShareAction.SaveGif, "Save GIF…"));
        out_.Add(sep);
        // The Trust Receipt: the same recap as a till slip — what the agents did,
        // what was decided, what was stopped.
        out_.Add(new(ShareAction.SaveReceipt, "Save Receipt…"));
        out_.Add(new(ShareAction.CopyReceipt, "Copy Receipt"));
        out_.Add(new(ShareAction.SaveArena, "Save Agent Arena…"));
        if (more) { out_.Add(sep); out_.Add(new(ShareAction.More, "")); }
        out_.Add(sep);
        out_.Add(new(ShareAction.IncludeNames, "Include Project Names"));
        return out_;
    }

    /// The recap as it leaves the PC: without project names and tasks unless the box
    /// says otherwise. Nothing leaves before the numbers are in: null while pending
    /// (the window then says `StillAddingUp`).
    public static DayWrap? Exported(DayWrap w, bool includeNames) =>
        w.Pending ? null : includeNames ? w : w.ShareSafe();

    public const string StillAddingUp = "Still adding up — one moment.";
    public const string CardCopied = "Card copied — paste it anywhere.";
    public const string ReceiptCopied = "Receipt copied — paste it anywhere.";
    public const string Rendering = "Rendering…";

    /// "Rendering video… 40 %", "Rendering GIF… 7 %", "Rendering video and GIF… 3 %".
    public static string Progress(string what, double p) => $"Rendering {what}… {(int)(p * 100)} %";

    public static string NotSaved(string error) => $"Not saved: {error}";

    /// "Saved X.mp4 and X.gif" when Wrapped's video wrote its GIF beside it.
    public static string Saved(string fileName, string? alsoGif = null) =>
        alsoGif is null ? $"Saved {fileName}" : $"Saved {fileName} and {alsoGif}";

    /// "AgentBar day 2026-10-07.png", "AgentBar week 2026-10-07 receipt.png" — named for
    /// the recap's last day, in its own zone; Wrapped's "AgentBar Wrapped 2026.mp4".
    public static string FileName(DayWrap w, string ext, string suffix = "") =>
        $"AgentBar {(w.Range == WrapRange.Today ? "day" : w.Range.RawValue())} "
        + $"{RecapTime.Format(w.End, "yyyy-MM-dd", w.Zone)}{suffix}.{ext}";

    public static string WrappedFileName(int year, string ext, string suffix = "") =>
        $"AgentBar Wrapped {year}{suffix}.{ext}";

    /// The file-name suffixes the Share rows use.
    public const string SquareSuffix = "-square", ReceiptSuffix = " receipt", ArenaSuffix = " arena";

    /// The Agent Arena's title and span line for a day, a week or a month.
    public static (string Title, string Span) ArenaWords(WrapRange r) =>
        ("Agent Arena · " + (r == WrapRange.Today ? "Today" : r == WrapRange.Week ? "Week" : "Month"),
         r == WrapRange.Today ? "On this PC, today." : $"On this PC, the last {r.Days()} days.");

    /// What a screen reader reads: the card's facts as a sentence each.
    public static string Spoken(DayWrap w)
    {
        if (w.Pending) return $"{w.Range.Title()} with agents. Adding it up.";
        if (w.IsEmpty) return $"{w.Range.Title()} with agents. Nothing has finished yet.";
        var parts = new List<string> { $"{w.Range.Title()} with agents. You were {w.Persona.Title}. {w.Persona.Reason}" };
        if (w.Timed > 0) parts.Add($"{HistoryDigest.Duration(w.AgentSeconds)} of agent time.");
        foreach (var t in WrapRenderer.TileFacts(w).Take(4))
            parts.Add($"{t.Caption}: {t.Value}{(t.Second is { } s ? " " + s.Text : "")}, {t.Detail}.");
        return string.Join(" ", parts);
    }
}

/// The card's clock: it builds when the window opens and then holds. A click — or
/// Space — builds it again; reduced motion shows it finished. The WPF view calls
/// `Advance` from its render tick and draws `WrapRenderer.Draw(c, Seconds, wrap, size,
/// Finished)`; nothing here runs on its own.
public sealed class WrapCardClock
{
    public double Seconds { get; private set; } = WrapRenderer.BuildSeconds;
    public bool Building { get; private set; }
    public bool Finished => Seconds >= WrapRenderer.BuildSeconds;

    /// Builds the card from nothing — or, under reduced motion, shows it finished.
    public void Build(bool reduceMotion)
    {
        if (reduceMotion) { Finish(); return; }
        Seconds = 0;
        Building = true;
    }

    /// The finished card, at once.
    public void Finish()
    {
        Building = false;
        Seconds = WrapRenderer.BuildSeconds;
    }

    public void Stop() => Building = false;

    /// One tick, `elapsed` seconds after the last: a hitch of more than a tenth of a
    /// second is taken as a tenth, so the build never jumps. Returns whether to redraw.
    public bool Advance(double elapsed)
    {
        if (!Building) return false;
        Seconds += Math.Min(0.1, Math.Max(0, elapsed));
        if (Seconds >= WrapRenderer.BuildSeconds) Finish();
        return true;
    }
}
