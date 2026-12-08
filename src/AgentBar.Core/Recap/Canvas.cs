namespace AgentBar.Core.Recap;

// The drawing surface every recap card is drawn on (Your Day, the receipt, Wrapped,
// a replay). On macOS the renderers draw straight into a flipped AppKit context; here
// they draw into `ICanvas`, so the layout — every rectangle, string and colour — lives
// in Core with tests, and the WPF app only replays it onto a `DrawingContext`
// (`AgentBar.Recap.WpfCanvas`). The live window and every export call the same
// renderer, so a shared card is exactly what was on screen.
//
// Coordinates are flipped like the Swift: y grows downward, origin top-left.

public readonly record struct PointD(double X, double Y);

public readonly record struct SizeD(double Width, double Height);

public readonly record struct RectD(double X, double Y, double Width, double Height)
{
    public double MinX => X;
    public double MinY => Y;
    public double MaxX => X + Width;
    public double MaxY => Y + Height;
    public double MidX => X + Width / 2;
    public double MidY => Y + Height / 2;
    public RectD Inset(double dx, double dy) => new(X + dx, Y + dy, Width - 2 * dx, Height - 2 * dy);
    public RectD Offset(double dx, double dy) => new(X + dx, Y + dy, Width, Height);
}

/// Colours are 0xAARRGGBB, sRGB, straight (not premultiplied) alpha.
public static class Argb
{
    /// `WrapStyle.hex`: an opaque 0xRRGGBB with alpha `a` (0…1).
    public static uint Hex(uint rgb, double a = 1) => ((uint)Math.Round(Math.Clamp(a, 0, 1) * 255) << 24) | (rgb & 0xFFFFFF);
    public static double Alpha(uint c) => (c >> 24) / 255.0;
    public static double R(uint c) => ((c >> 16) & 0xFF) / 255.0;
    public static double G(uint c) => ((c >> 8) & 0xFF) / 255.0;
    public static double B(uint c) => (c & 0xFF) / 255.0;

    /// `color.withAlphaComponent(a)`.
    public static uint WithAlpha(uint c, double a) => Hex(c & 0xFFFFFF, a);

    /// `color.withAlphaComponent(color.alphaComponent * a)`.
    public static uint Fade(uint c, double a) => Hex(c & 0xFFFFFF, Alpha(c) * a);

    /// `a` moved `t` of the way to `b`, in sRGB; keeps `a`'s alpha.
    public static uint Mix(uint a, uint b, double t)
    {
        static uint Ch(double x, double y, double t) => (uint)Math.Round(Math.Clamp(x + (y - x) * t, 0, 1) * 255);
        return ((uint)Math.Round(Alpha(a) * 255) << 24) | (Ch(R(a), R(b), t) << 16) | (Ch(G(a), G(b), t) << 8) | Ch(B(a), B(b), t);
    }

    /// Relative luminance (Rec. 709 weights over the sRGB components, as the Swift does).
    public static double Luminance(uint c) => 0.2126 * R(c) + 0.7152 * G(c) + 0.0722 * B(c);
}

/// `NSFont.Weight`, the ones the cards use.
public enum FontWeight { Regular, Medium, Semibold, Bold, Heavy, Black }

/// A font request. `Rounded` is SF Rounded on macOS; Windows has no rounded system face,
/// so the WPF canvas draws the regular UI face (a platform gap, recorded in the port).
/// `Mono` asks for the monospaced UI face.
public readonly record struct FontSpec(double Size, FontWeight Weight = FontWeight.Black, bool Rounded = false, bool Mono = false)
{
    public double PointSize => Size;
}

public enum TextAlign { Left, Center, Right }

/// One run of an attributed string.
public readonly record struct TextRun(string Text, FontSpec Font, uint Color, double Tracking = 0);

/// The operations the renderers use. Every `Save` is matched by a `Restore`; clip,
/// translate, scale and alpha last until the `Restore` of the `Save` before them.
public interface ICanvas
{
    void Save();
    void Restore();
    void ClipRect(RectD rect);
    void Translate(double dx, double dy);
    void Scale(double sx, double sy);
    /// Multiplies the opacity of everything drawn until the matching `Restore`.
    void SetAlpha(double alpha);

    void FillRect(RectD rect, uint color);
    void FillEllipse(RectD rect, uint color);
    void FillRoundedRect(RectD rect, double radiusX, double radiusY, uint color);
    void StrokeRoundedRect(RectD rect, double radiusX, double radiusY, uint color, double lineWidth);
    void FillPolygon(IReadOnlyList<PointD> points, uint color);
    /// An open polyline; `dash` is on/off lengths (null = solid).
    void StrokePolyline(IReadOnlyList<PointD> points, uint color, double lineWidth, double[]? dash = null);

    /// Word-wrapped text with its top at `y` inside `width`; returns its height (ceiled).
    /// `tracking` is in thousandths of an em; `lineHeight` multiplies the point size.
    double Text(string s, FontSpec font, uint color, double x, double y, double width,
                TextAlign align = TextAlign.Left, double tracking = 0, double lineHeight = 1.0, double alpha = 1);
    /// Attributed text (left aligned, word-wrapped), top at `y`; returns its height.
    /// `lineHeight` multiplies the first run's point size.
    double Rich(IReadOnlyList<TextRun> runs, double x, double y, double width, double lineHeight = 1.2);
    /// One line's size.
    SizeD Measure(string s, FontSpec font, double tracking = 0);

    /// An image by key, scaled into `rect` (e.g. `"mark:<agentId>"` for an agent's mark).
    /// A key the canvas does not know draws nothing.
    void Image(string key, RectD rect, double alpha = 1);
    /// Whether `Image(key, …)` would draw something, and its natural aspect (w/h).
    double? ImageAspect(string key);
}

/// A canvas that records what was drawn and measures text by a fixed advance per
/// character — for tests, which assert *what* a card says and *where*, not glyph metrics.
public sealed class RecordingCanvas : ICanvas
{
    public abstract record Op;
    public sealed record FillOp(RectD Rect, uint Color, string Shape) : Op;
    public sealed record PolygonOp(IReadOnlyList<PointD> Points, uint Color, bool Stroke) : Op;
    public sealed record TextOp(string Text, FontSpec Font, uint Color, double X, double Y, double Width, TextAlign Align) : Op;
    public sealed record ImageOp(string Key, RectD Rect, double Alpha) : Op;

    public List<Op> Ops { get; } = new();
    /// Advance per character, as a fraction of the point size.
    public double Advance { get; init; } = 0.55;
    public Func<string, double?> Aspects { get; init; } = _ => null;
    public int Depth { get; private set; }

    public IEnumerable<string> Texts => Ops.OfType<TextOp>().Select(t => t.Text);
    public string AllText => string.Join("\n", Texts);

    public void Save() => Depth++;
    public void Restore() { if (Depth == 0) throw new InvalidOperationException("Restore without Save"); Depth--; }
    public void ClipRect(RectD rect) { }
    public void Translate(double dx, double dy) { }
    public void Scale(double sx, double sy) { }
    public void SetAlpha(double alpha) { }
    public void FillRect(RectD rect, uint color) => Ops.Add(new FillOp(rect, color, "rect"));
    public void FillEllipse(RectD rect, uint color) => Ops.Add(new FillOp(rect, color, "ellipse"));
    public void FillRoundedRect(RectD rect, double rx, double ry, uint color) => Ops.Add(new FillOp(rect, color, "rounded"));
    public void StrokeRoundedRect(RectD rect, double rx, double ry, uint color, double lineWidth) => Ops.Add(new FillOp(rect, color, "stroke"));
    public void FillPolygon(IReadOnlyList<PointD> points, uint color) => Ops.Add(new PolygonOp(points.ToList(), color, false));
    public void StrokePolyline(IReadOnlyList<PointD> points, uint color, double lineWidth, double[]? dash = null) =>
        Ops.Add(new PolygonOp(points.ToList(), color, true));

    public SizeD Measure(string s, FontSpec font, double tracking = 0)
    {
        var n = s.EnumerateRunes().Count();
        return new SizeD(n * font.Size * (Advance + tracking / 1000), font.Size * 1.2);
    }

    private int Lines(string s, FontSpec font, double width, double tracking)
    {
        int lines = 0;
        foreach (var para in s.Split('\n'))
        {
            var w = Measure(para, font, tracking).Width;
            lines += Math.Max(1, (int)Math.Ceiling(w / Math.Max(1, width)));
        }
        return lines;
    }

    public double Text(string s, FontSpec font, uint color, double x, double y, double width,
                       TextAlign align = TextAlign.Left, double tracking = 0, double lineHeight = 1.0, double alpha = 1)
    {
        Ops.Add(new TextOp(s, font, Argb.Fade(color, alpha), x, y, width, align));
        return Math.Ceiling(Lines(s, font, width, tracking) * font.Size * lineHeight);
    }

    public double Rich(IReadOnlyList<TextRun> runs, double x, double y, double width, double lineHeight = 1.2)
    {
        if (runs.Count == 0) return 0;
        foreach (var r in runs) Ops.Add(new TextOp(r.Text, r.Font, r.Color, x, y, width, TextAlign.Left));
        var all = string.Concat(runs.Select(r => r.Text));
        return Math.Ceiling(Lines(all, runs[0].Font, width, 0) * runs[0].Font.Size * lineHeight);
    }

    public void Image(string key, RectD rect, double alpha = 1) => Ops.Add(new ImageOp(key, rect, alpha));
    public double? ImageAspect(string key) => Aspects(key);
}
