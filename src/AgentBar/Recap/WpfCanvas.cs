using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AgentBar.Core.Recap;

namespace AgentBar.Recap;

/// `ICanvas` over a WPF `DrawingContext`: the recap renderers in Core lay a card out, and
/// this puts it on screen or into a bitmap. The macOS card draws with SF Pro; Windows
/// draws Segoe UI at the same weights (and has no rounded face, so `Rounded` falls back
/// to the regular one).
///
/// Flat on purpose, like the card it draws: solid fills, no effects, no shadows.
public sealed class WpfCanvas : ICanvas
{
    private readonly DrawingContext dc;
    private readonly Func<string, ImageSource?> images;
    private readonly double pixelsPerDip;
    private readonly Stack<int> saves = new();
    private int pushed;

    private static readonly FontFamily Ui = new("Segoe UI Variable Display, Segoe UI");
    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas");
    private static readonly Dictionary<uint, SolidColorBrush> Brushes = new();

    /// `images` answers `Image(key, …)` (agent marks and the like); null draws nothing.
    public WpfCanvas(DrawingContext dc, Func<string, ImageSource?>? images = null, double pixelsPerDip = 1)
    {
        this.dc = dc;
        this.images = images ?? (_ => null);
        this.pixelsPerDip = pixelsPerDip;
    }

    public static SolidColorBrush Brush(uint argb)
    {
        lock (Brushes)
        {
            if (Brushes.TryGetValue(argb, out var b)) return b;
            b = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
            b.Freeze();
            if (Brushes.Count < 4096) Brushes[argb] = b;
            return b;
        }
    }

    private static Rect R(RectD r) => new(r.X, r.Y, Math.Max(0, r.Width), Math.Max(0, r.Height));

    // MARK: - State

    public void Save() => saves.Push(pushed);

    public void Restore()
    {
        var to = saves.Count > 0 ? saves.Pop() : 0;
        while (pushed > to) { dc.Pop(); pushed--; }
    }

    public void ClipRect(RectD rect) { dc.PushClip(new RectangleGeometry(R(rect))); pushed++; }
    public void Translate(double dx, double dy) { dc.PushTransform(new TranslateTransform(dx, dy)); pushed++; }
    public void Scale(double sx, double sy) { dc.PushTransform(new ScaleTransform(sx, sy)); pushed++; }
    public void SetAlpha(double alpha) { dc.PushOpacity(Math.Clamp(alpha, 0, 1)); pushed++; }

    /// Pops whatever a renderer left pushed (a renderer that throws mid-card).
    public void Finish()
    {
        while (pushed > 0) { dc.Pop(); pushed--; }
        saves.Clear();
    }

    // MARK: - Shapes

    public void FillRect(RectD rect, uint color) => dc.DrawRectangle(Brush(color), null, R(rect));
    public void FillEllipse(RectD rect, uint color) =>
        dc.DrawEllipse(Brush(color), null, new Point(rect.MidX, rect.MidY), rect.Width / 2, rect.Height / 2);
    public void FillRoundedRect(RectD rect, double radiusX, double radiusY, uint color) =>
        dc.DrawRoundedRectangle(Brush(color), null, R(rect), radiusX, radiusY);

    public void StrokeRoundedRect(RectD rect, double radiusX, double radiusY, uint color, double lineWidth)
    {
        var pen = new Pen(Brush(color), lineWidth);
        pen.Freeze();
        dc.DrawRoundedRectangle(null, pen, R(rect), radiusX, radiusY);
    }

    private static StreamGeometry Path(IReadOnlyList<PointD> points, bool closed)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            if (points.Count > 0)
            {
                c.BeginFigure(new Point(points[0].X, points[0].Y), isFilled: closed, isClosed: closed);
                for (int i = 1; i < points.Count; i++) c.LineTo(new Point(points[i].X, points[i].Y), true, false);
            }
        }
        g.Freeze();
        return g;
    }

    public void FillPolygon(IReadOnlyList<PointD> points, uint color)
    {
        if (points.Count < 3) return;
        dc.DrawGeometry(Brush(color), null, Path(points, closed: true));
    }

    public void StrokePolyline(IReadOnlyList<PointD> points, uint color, double lineWidth, double[]? dash = null)
    {
        if (points.Count < 2) return;
        var pen = new Pen(Brush(color), lineWidth) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat };
        // WPF dashes are in multiples of the pen width; CoreGraphics' are absolute.
        if (dash is { Length: > 0 }) pen.DashStyle = new DashStyle(dash.Select(d => d / Math.Max(0.0001, lineWidth)), 0);
        pen.Freeze();
        dc.DrawGeometry(null, pen, Path(points, closed: false));
    }

    // MARK: - Type

    public static Typeface Face(FontSpec f) => new(f.Mono ? Mono : Ui, FontStyles.Normal, Weight(f.Weight), FontStretches.Normal);

    public static System.Windows.FontWeight Weight(Core.Recap.FontWeight w) => w switch
    {
        Core.Recap.FontWeight.Regular => FontWeights.Regular,
        Core.Recap.FontWeight.Medium => FontWeights.Medium,
        Core.Recap.FontWeight.Semibold => FontWeights.SemiBold,
        Core.Recap.FontWeight.Bold => FontWeights.Bold,
        Core.Recap.FontWeight.Heavy => FontWeights.ExtraBold,
        _ => FontWeights.Black,
    };

    private FormattedText Formatted(string s, FontSpec font, uint color) =>
        new(s, CultureInfo.GetCultureInfo("en-US"), FlowDirection.LeftToRight, Face(font),
            Math.Max(0.5, font.Size), Brush(color), pixelsPerDip);

    /// One line's advance with `tracking` (thousandths of an em) added after every
    /// character, the way AppKit's `.kern` does.
    private double LineWidth(string s, FontSpec font, double tracking)
    {
        if (s.Length == 0) return 0;
        var w = Formatted(s, font, 0xFF000000).WidthIncludingTrailingWhitespace;
        return w + s.EnumerateRunes().Count() * font.Size * tracking / 1000;
    }

    public SizeD Measure(string s, FontSpec font, double tracking = 0)
    {
        var ft = Formatted(s, font, 0xFF000000);
        return new SizeD(LineWidth(s, font, tracking), ft.Height);
    }

    /// Greedy word wrap with `measure` — the line breaks AppKit's `.byWordWrapping` makes
    /// for one paragraph; a word longer than the line is broken by character.
    private List<string> Wrap(string s, FontSpec font, double width, double tracking)
    {
        var lines = new List<string>();
        foreach (var para in s.Replace("\r\n", "\n").Split('\n'))
        {
            var words = para.Split(' ');
            var line = "";
            foreach (var word in words)
            {
                var candidate = line.Length == 0 ? word : line + " " + word;
                if (LineWidth(candidate, font, tracking) <= width + 0.5 || line.Length == 0 && LineWidth(word, font, tracking) <= width + 0.5)
                {
                    line = candidate;
                    continue;
                }
                if (line.Length > 0) lines.Add(line);
                line = word;
                while (line.Length > 1 && LineWidth(line, font, tracking) > width + 0.5)
                {
                    int cut = line.Length - 1;
                    while (cut > 1 && LineWidth(line[..cut], font, tracking) > width + 0.5) cut--;
                    lines.Add(line[..cut]);
                    line = line[cut..];
                }
            }
            lines.Add(line);
        }
        return lines;
    }

    public double Text(string s, FontSpec font, uint color, double x, double y, double width,
                       TextAlign align = TextAlign.Left, double tracking = 0, double lineHeight = 1.0, double alpha = 1)
    {
        var c = Core.Recap.Argb.Fade(color, alpha);
        var step = font.Size * lineHeight;
        var lines = Wrap(s, font, width, tracking);
        double top = y;
        foreach (var line in lines)
        {
            var w = LineWidth(line, font, tracking);
            var lx = align switch
            {
                TextAlign.Center => x + (width - w) / 2,
                TextAlign.Right => x + width - w,
                _ => x,
            };
            var ft = Formatted(line, font, c);
            // AppKit centres the glyphs in a fixed line height: same here.
            var dy = (step - ft.Height) / 2;
            if (tracking == 0 || !DrawTracked(line, font, c, lx, top + dy, ft.Baseline, tracking))
                dc.DrawText(ft, new Point(lx, top + dy));
            top += step;
        }
        return Math.Ceiling(lines.Count * step);
    }

    /// Draws `s` glyph by glyph with `tracking` added to each advance. False when the face
    /// cannot map every character (emoji, a script Segoe lacks) — the caller then draws it
    /// untracked through font fallback, which is the honest choice over tofu.
    private bool DrawTracked(string s, FontSpec font, uint color, double x, double y, double baseline, double tracking)
    {
        if (!Face(font).TryGetGlyphTypeface(out var gt)) return false;
        var glyphs = new List<ushort>(s.Length);
        var advances = new List<double>(s.Length);
        foreach (var r in s.EnumerateRunes())
        {
            if (!gt.CharacterToGlyphMap.TryGetValue(r.Value, out var g)) return false;
            glyphs.Add(g);
            advances.Add(gt.AdvanceWidths[g] * font.Size + font.Size * tracking / 1000);
        }
        if (glyphs.Count == 0) return true;
        var run = new GlyphRun(gt, 0, false, font.Size, (float)pixelsPerDip, glyphs, new Point(x, y + baseline),
                               advances, null, null, null, null, null, null);
        dc.DrawGlyphRun(Brush(color), run);
        return true;
    }

    public double Rich(IReadOnlyList<TextRun> runs, double x, double y, double width, double lineHeight = 1.2)
    {
        if (runs.Count == 0) return 0;
        var text = string.Concat(runs.Select(r => r.Text));
        if (text.Length == 0) return 0;
        var first = runs[0];
        var ft = Formatted(text, first.Font, first.Color);
        ft.MaxTextWidth = Math.Max(1, width);
        ft.LineHeight = first.Font.Size * lineHeight;
        int at = 0;
        foreach (var r in runs)
        {
            if (r.Text.Length == 0) continue;
            ft.SetFontFamily(r.Font.Mono ? Mono : Ui, at, r.Text.Length);
            ft.SetFontWeight(Weight(r.Font.Weight), at, r.Text.Length);
            ft.SetFontSize(Math.Max(0.5, r.Font.Size), at, r.Text.Length);
            ft.SetForegroundBrush(Brush(r.Color), at, r.Text.Length);
            at += r.Text.Length;
        }
        dc.DrawText(ft, new Point(x, y));
        return Math.Ceiling(ft.Height);
    }

    // MARK: - Images

    public void Image(string key, RectD rect, double alpha = 1)
    {
        if (images(key) is not { } img) return;
        var a = Math.Clamp(alpha, 0, 1);
        if (a < 1) dc.PushOpacity(a);
        dc.DrawImage(img, R(rect));
        if (a < 1) dc.Pop();
    }

    public double? ImageAspect(string key) =>
        images(key) is { Width: > 0, Height: > 0 } img ? img.Width / img.Height : null;
}

/// Renders a card into pixels and writes PNGs — the export half of `WrapRenderer`'s
/// `bitmap(pixels:)`, shared by every card.
public static class RecapBitmap
{
    /// `draw` is called with a canvas `pixelW`×`pixelH` units big (1 unit = 1 pixel).
    /// `images` answers image keys (agent marks). Must run on an STA thread (WPF).
    public static BitmapSource Render(int pixelW, int pixelH, Action<ICanvas> draw, Func<string, ImageSource?>? images = null)
    {
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var dc = visual.RenderOpen())
        {
            var canvas = new WpfCanvas(dc, images);
            try { draw(canvas); }
            finally { canvas.Finish(); }
        }
        var bmp = new RenderTargetBitmap(Math.Max(1, pixelW), Math.Max(1, pixelH), 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }

    public static byte[] Png(BitmapSource bmp)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    /// Writes atomically: a half-written PNG is never left under the real name.
    public static void SavePng(BitmapSource bmp, string path)
    {
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, Png(bmp));
        File.Move(tmp, path, overwrite: true);
    }
}
