using AgentBar.Core.Usage;

namespace AgentBar.Core.Mascot;

/// A bitmap as plain bytes: `Width` × `Height` pixels, BGRA, 8 bits each, straight
/// (not premultiplied) alpha, rows top to bottom with no padding. The shape WPF's
/// `Bgra32` hands over, and the one every pixel operation of the mascot works on —
/// so all of it is drawing-API-neutral and testable without a screen.
public sealed class PixelImage
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Bgra { get; }

    public PixelImage(int width, int height, byte[]? bgra = null)
    {
        if (width < 0 || height < 0) throw new ArgumentOutOfRangeException(nameof(width));
        Width = width;
        Height = height;
        Bgra = bgra ?? new byte[width * height * 4];
        if (Bgra.Length != width * height * 4) throw new ArgumentException("buffer size does not match", nameof(bgra));
    }

    public PixelImage Copy() => new(Width, Height, (byte[])Bgra.Clone());

    private int At(int x, int y) => (y * Width + x) * 4;
    public bool Inside(int x, int y) => x >= 0 && y >= 0 && x < Width && y < Height;

    public byte Alpha(int x, int y) => Bgra[At(x, y) + 3];

    /// sRGB luminance 0…1, or null for a pixel at most half covered.
    public double? Luminance(int x, int y)
    {
        var i = At(x, y);
        if (Bgra[i + 3] <= 127) return null;
        return (0.299 * Bgra[i + 2] + 0.587 * Bgra[i + 1] + 0.114 * Bgra[i]) / 255.0;
    }

    public uint Pixel(int x, int y)
    {
        var i = At(x, y);
        return (uint)(Bgra[i + 3] << 24 | Bgra[i + 2] << 16 | Bgra[i + 1] << 8 | Bgra[i]);
    }

    /// Writes one pixel (ARGB); anything outside the canvas is dropped, as a copy
    /// operation clips.
    public void Set(int x, int y, uint argb)
    {
        if (!Inside(x, y)) return;
        var i = At(x, y);
        Bgra[i] = (byte)argb;
        Bgra[i + 1] = (byte)(argb >> 8);
        Bgra[i + 2] = (byte)(argb >> 16);
        Bgra[i + 3] = (byte)(argb >> 24);
    }

    public bool SamePixels(PixelImage other) =>
        Width == other.Width && Height == other.Height && Bgra.AsSpan().SequenceEqual(other.Bgra);
}

/// Finds a sprite's eyes and redraws the sprite with them moved or shut — what lets
/// Clawd glance at the pointer without a second set of hand-drawn frames.
///
/// The eyes are read off the artwork rather than written down as coordinates: two
/// small dark islands fully inside the body. Coordinates would be right for exactly
/// the frame they were measured on and silently wrong the day the sprite is
/// regenerated; a search that finds nothing simply turns the gaze off. Only Clawd
/// is asked. The other marks either have no eyes (the Codex knot, the Antigravity
/// arch, every logo) or, like Copilot's goggles, have eyes that are a face's worth
/// of shading rather than two pixels — moving those would smear the art, not
/// animate it.
///
/// Windows works in bitmap pixels throughout (macOS works in points over a bitmap of
/// twice as many pixels): a pupil step is `StepFor`'s whole pixels, so pixel art
/// stays pixel art.
public static class MascotEyes
{
    /// A rectangle in bitmap pixels, inclusive, y down.
    public readonly record struct PixelBox(int MinX, int MinY, int MaxX, int MaxY)
    {
        public int Width => MaxX - MinX + 1;
        public int Height => MaxY - MinY + 1;
    }

    /// `Cover`: what has to be painted over to make the drawn eyes disappear — a
    /// pixel wider than the eyes, so the antialiased rim goes with them. `Ink`: the
    /// eyes themselves, rim and all, to be drawn back at an offset.
    public sealed record Eyes(IReadOnlyList<PixelBox> Cover, IReadOnlyList<PixelBox> Ink);

    /// The 4-connected islands of `isDark` in a `width` × `height` grid. Pure, so
    /// the search can be tested on a grid drawn in the test itself.
    public static List<PixelBox> Islands(int width, int height, Func<int, int, bool> isDark)
    {
        var seen = new bool[width * height];
        var output = new List<PixelBox>();
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            if (seen[y * width + x] || !isDark(x, y)) continue;
            int minX = x, minY = y, maxX = x, maxY = y;
            var stack = new Stack<(int, int)>();
            stack.Push((x, y));
            seen[y * width + x] = true;
            while (stack.Count > 0)
            {
                var (cx, cy) = stack.Pop();
                minX = Math.Min(minX, cx); maxX = Math.Max(maxX, cx);
                minY = Math.Min(minY, cy); maxY = Math.Max(maxY, cy);
                foreach (var (nx, ny) in new[] { (cx + 1, cy), (cx - 1, cy), (cx, cy + 1), (cx, cy - 1) })
                {
                    if (nx < 0 || ny < 0 || nx >= width || ny >= height) continue;
                    if (seen[ny * width + nx] || !isDark(nx, ny)) continue;
                    seen[ny * width + nx] = true;
                    stack.Push((nx, ny));
                }
            }
            output.Add(new PixelBox(minX, minY, maxX, maxY));
        }
        return output;
    }

    /// Exactly two islands, each small, neither touching the canvas edge: a pair of
    /// eyes. Anything else — one blob, a dark outline, a dozen specks — is art this
    /// was never meant for, and the answer is no eyes rather than a guess.
    public static bool LooksLikeEyes(IReadOnlyList<PixelBox> boxes, int width, int height) =>
        boxes.Count == 2 && boxes.All(b =>
            b.MinX > 0 && b.MinY > 0 && b.MaxX < width - 1 && b.MaxY < height - 1
            && b.Width * 5 <= width && b.Height * 3 <= height);

    /// Clawd's eyes in a full-colour frame. Run once per frame and cached by the
    /// caller; it reads every pixel.
    public static Eyes? Find(PixelImage image)
    {
        int pw = image.Width, ph = image.Height;
        if (pw <= 2 || ph <= 2) return null;
        // Loose, so the antialiased rim counts as eye: Clawd's body sits near
        // 0.56, his eyes near 0, and the rim anywhere between.
        var loose = Islands(pw, ph, (x, y) => (image.Luminance(x, y) ?? 1) < 0.45);
        if (!LooksLikeEyes(loose, pw, ph)) return null;
        // Painting out takes one pixel more each way — what is left of a rim that
        // blended past the threshold reads as a ghost of the old eye beside the new
        // one. The eyes are well inside the body, so the margin only ever covers body.
        var cover = loose.Select(b => new PixelBox(b.MinX - 1, b.MinY - 1, b.MaxX + 1, b.MaxY + 1)).ToList();
        return new Eyes(cover, loose);
    }

    /// How many bitmap pixels one pupil step is: one macOS point on a mark drawn 18
    /// points tall, never less than a pixel.
    public static int StepFor(PixelImage image) => Math.Max(1, (int)Math.Round(image.Height / 18.0));

    /// `image` with its eyes painted out and drawn back `pupil` steps over (`dx`
    /// right, `dy` up) — closed to their bottom third when `closed`.
    ///
    /// Nothing is painted in a colour of its own. Over each eye goes a patch of the
    /// body from just below it, and the eye goes back as the eye's own pixels:
    /// pixels copied from the same image cannot disagree with it.
    public static PixelImage Redraw(PixelImage image, Eyes eyes, MascotPersonality.Pupil pupil, bool closed, int step = 1)
    {
        // Ahead and open is the frame as drawn — painting out and back would trade
        // the eyes' antialiased rim for body.
        if (pupil == MascotPersonality.Pupil.Ahead && !closed) return image;
        var output = image.Copy();
        foreach (var r in eyes.Cover)
            Blit(image, output, r, 0, r.Height);
        foreach (var r in eyes.Ink)
        {
            var from = r;
            // Pixel art closes an eye by keeping its bottom row.
            if (closed) from = r with { MinY = r.MaxY - Math.Max(r.Height / 3, 1) + 1 };
            Blit(image, output, from, 0, 0, pupil.Dx * step, -pupil.Dy * step);
        }
        return output;
    }

    /// Copies `box` of `source`, read `readDy` rows lower, into `dest` moved by
    /// (`dx`, `dy`), replacing what was there (alpha included).
    private static void Blit(PixelImage source, PixelImage dest, PixelBox box, int readDx, int readDy, int dx = 0, int dy = 0)
    {
        for (var y = box.MinY; y <= box.MaxY; y++)
        for (var x = box.MinX; x <= box.MaxX; x++)
        {
            int sx = x + readDx, sy = y + readDy;
            var px = source.Inside(sx, sy) ? source.Pixel(sx, sy) : 0u;
            dest.Set(x + dx, y + dy, px);
        }
    }

    // MARK: - Wave

    /// Clawd's right claw: `Stub` to the right of the body (bitmap pixels, y down),
    /// `Shoulder` the last column of the body — the shoulder the claw turns about.
    public sealed record Claw(PixelBox Stub, int Shoulder, int PixelsWide, int PixelsHigh)
    {
        /// How far the tip goes up at the top of the wave, in pixels: the stub's
        /// own height, so it reads as the arm turned up rather than nudged, and
        /// never past the top of the canvas.
        public int Lift => Math.Min(Stub.MinY, Math.Max(2, Stub.Height));
    }

    /// The right claw in a grid. Pure, so the search can be tested on a grid drawn
    /// in the test itself. `isInk` should count faint pixels too: whatever is left
    /// behind when the stub moves reads as a ghost of the old arm, and the body's
    /// antialiased rim, faint top to bottom, is what keeps that rim with the body.
    ///
    /// The body is the run of columns that are mostly ink top to bottom; the claw is
    /// whatever ink sits to the right of it. Anything else — no ink out there, ink
    /// reaching half the height (that is body, not an arm), nothing above it to lift
    /// into — and there is no wave.
    public static (int Shoulder, PixelBox Stub)? ClawStub(int width, int height, Func<int, int, bool> isInk)
    {
        if (width <= 2 || height <= 2) return null;
        var tall = new bool[width];
        for (var x = 0; x < width; x++)
        {
            var n = 0;
            for (var y = 0; y < height; y++) if (isInk(x, y)) n++;
            tall[x] = n * 2 >= height;
        }
        (int Lo, int Hi)? best = null;
        int? start = null;
        for (var x = 0; x <= width; x++)
        {
            if (x < width && tall[x]) { start ??= x; continue; }
            if (start is { } s)
            {
                if (x - s > (best is { } b ? b.Hi - b.Lo + 1 : 0)) best = (s, x - 1);
                start = null;
            }
        }
        if (best is not { } body || body.Hi >= width - 2) return null;
        PixelBox? box = null;
        for (var x = body.Hi + 1; x < width; x++)
        for (var y = 0; y < height; y++)
        {
            if (!isInk(x, y)) continue;
            box = box is { } bb
                ? new PixelBox(Math.Min(bb.MinX, x), Math.Min(bb.MinY, y), Math.Max(bb.MaxX, x), Math.Max(bb.MaxY, y))
                : new PixelBox(x, y, x, y);
        }
        if (box is not { } stub || stub.MinX != body.Hi + 1 || stub.Width < 2
            || stub.Height * 2 >= height || stub.MinY < 2) return null;
        return (body.Hi, stub);
    }

    /// The right claw of `image`, or null when there is no claw to wave.
    public static Claw? FindClaw(PixelImage image)
    {
        if (ClawStub(image.Width, image.Height, (x, y) => image.Alpha(x, y) > 5) is not { } found) return null;
        return new Claw(found.Stub, found.Shoulder, image.Width, image.Height);
    }

    /// `image` with the claw turned up by `fraction` of `claw.Lift`: each column of
    /// the stub goes up by its share of the lift, nothing at the shoulder and all of
    /// it at the tip, so the arm angles up from the body instead of sliding up its
    /// side. Like `Redraw`, nothing is painted in a colour of its own — the stub is
    /// cleared and its own pixels go back higher up.
    public static PixelImage Raise(PixelImage image, Claw claw, double fraction)
    {
        var output = image.Copy();
        var s = claw.Stub;
        for (var y = s.MinY; y <= s.MaxY; y++)
        for (var x = s.MinX; x <= s.MaxX; x++)
            output.Set(x, y, 0);
        for (var i = 0; i < s.Width; i++)
        {
            var share = (double)(i + 1) / s.Width;
            var up = (int)Math.Round(claw.Lift * fraction * share, MidpointRounding.AwayFromZero);
            var column = new PixelBox(s.MinX + i, s.MinY, s.MinX + i, s.MaxY);
            Blit(image, output, column, 0, 0, 0, -up);
        }
        return output;
    }

    /// Half up, up, half, up, half, and back to `image` itself: two waves in six
    /// frames. Null when the art has no claw to wave.
    public static IReadOnlyList<PixelImage>? WaveFrames(PixelImage image, Claw? claw = null)
    {
        if ((claw ?? FindClaw(image)) is not { } c) return null;
        var half = Raise(image, c, 0.5);
        var up = Raise(image, c, 1);
        return new[] { half, up, half, up, half, image };
    }

    // MARK: - Backpack

    public const uint PackFlap = 0xFF8E6234;
    public const uint PackCloth = 0xFFC8955C;

    /// Clawd's pack: three art pixels wide, on his back (the left — he faces right),
    /// a flap over three rows that fill from the bottom as the context does — one at
    /// notice, two when high, all three when critical — in the colours the context
    /// chip uses. Flat, like the rest of him. `frame` is where Clawd's frame sits in
    /// `image` (in pixels, the whole image for a bare frame); `ink` is the one
    /// colour of a monochrome mark, in which the rows not yet filled are cut out.
    public static PixelImage Backpack(PixelImage image, ContextGauge.Level level,
                                      (double X, double Y, double W, double H) frame, uint? ink = null)
    {
        var filled = level switch
        {
            ContextGauge.Level.Notice => 1,
            ContextGauge.Level.High => 2,
            ContextGauge.Level.Critical => 3,
            _ => 0,
        };
        if (filled == 0) return image;
        var output = image.Copy();
        var p = frame.H / ClawdSceneArt.Rows;
        void Row(int r, uint argb)
        {
            int x0 = (int)Math.Round(frame.X), x1 = (int)Math.Round(frame.X + 3 * p);
            int y0 = (int)Math.Round(frame.Y + r * p), y1 = (int)Math.Round(frame.Y + (r + 1) * p);
            for (var y = y0; y < y1; y++)
            for (var x = x0; x < x1; x++)
                output.Set(x, y, argb);
        }
        Row(4, ink ?? PackFlap);
        for (var i = 0; i < 3; i++)
        {
            var tint = ContextGauge.IslandTint(level) | 0xFF000000;
            Row(7 - i, i < filled ? ink ?? tint : ink is null ? PackCloth : 0);
        }
        return output;
    }
}
