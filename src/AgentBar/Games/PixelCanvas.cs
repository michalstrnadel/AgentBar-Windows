using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using AgentBar.Core.Games;

namespace AgentBar.Games;

/// A `DrawingContext` seen the way the macOS views see their CGContext: origin
/// bottom-left, y up. The games' and the office's coordinates (`BreakGame`,
/// `HuntGame`, `Office`) are all y-up, so the drawing code ports line for line and
/// the flip lives here, once.
public sealed class PixelCanvas
{
    public DrawingContext Dc { get; }
    public double Height { get; }

    public PixelCanvas(DrawingContext dc, double height)
    {
        Dc = dc;
        Height = height;
    }

    /// A y-up rect as WPF's y-down one.
    public Rect R(double x, double y, double w, double h) => new(x, Height - y - h, Math.Max(0, w), Math.Max(0, h));

    public void Fill(double x, double y, double w, double h, Brush brush) => Dc.DrawRectangle(brush, null, R(x, y, w, h));
    public void Fill(double x, double y, double w, double h, uint rgb) => Fill(x, y, w, h, Paint.Rgb(rgb));

    public void FillRounded(double x, double y, double w, double h, double radius, Brush brush)
        => Dc.DrawRoundedRectangle(brush, null, R(x, y, w, h), radius, radius);

    public void StrokeRounded(double x, double y, double w, double h, double radius, Brush brush, double width)
        => Dc.DrawRoundedRectangle(null, new Pen(brush, width), R(x, y, w, h), radius, radius);

    public void StrokeEllipse(double x, double y, double w, double h, Brush brush, double width)
    {
        var r = R(x, y, w, h);
        Dc.DrawEllipse(null, new Pen(brush, width), new Point(r.X + r.Width / 2, r.Y + r.Height / 2), r.Width / 2, r.Height / 2);
    }

    /// `img` filling the y-up rect.
    public void Image(ImageSource? img, double x, double y, double w, double h)
    {
        if (img is null) return;
        Dc.DrawImage(img, R(x, y, w, h));
    }

    /// Clip everything until the matching `Pop` to a rounded y-up rect.
    public void PushClipRounded(double x, double y, double w, double h, double radius)
        => Dc.PushClip(new RectangleGeometry(R(x, y, w, h), radius, radius));

    /// Mirror side to side about the vertical line x = `axisX` until `Pop`.
    public void PushMirror(double axisX) => Dc.PushTransform(new ScaleTransform(-1, 1, axisX, 0));

    public void PushOpacity(double opacity) => Dc.PushOpacity(opacity);

    public void Pop() => Dc.Pop();
}

/// Frozen brushes by colour, so a 60 Hz redraw allocates nothing new.
public static class Paint
{
    private static readonly Dictionary<(uint, double), SolidColorBrush> Cache = new();

    /// 0xRRGGBB at `alpha`.
    public static SolidColorBrush Rgb(uint rgb, double alpha = 1)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue((rgb, alpha), out var b)) return b;
            b = new SolidColorBrush(Color.FromArgb((byte)Math.Round(alpha * 255),
                (byte)((rgb >> 16) & 0xff), (byte)((rgb >> 8) & 0xff), (byte)(rgb & 0xff)));
            b.Freeze();
            Cache[(rgb, alpha)] = b;
            return b;
        }
    }

    /// NSColor(white:alpha:).
    public static SolidColorBrush White(double white, double alpha = 1)
    {
        var v = (uint)Math.Round(Math.Clamp(white, 0, 1) * 255);
        return Rgb((v << 16) | (v << 8) | v, alpha);
    }
}

/// The island games' lettering: `BreakGameArt.Glyphs`, three by five, drawn as
/// filled cells so it stays pixels at any scale. Shared by both games' views and
/// the office.
public static class PixelFont
{
    /// `s` with its baseline at `y` (y up).
    public static void Text(PixelCanvas c, string s, double x, double y, double pixel, Brush color)
    {
        var cx = x;
        foreach (var ch in s)
        {
            foreach (var (col, row) in BreakGameArt.Cells(ch))
                c.Fill(cx + col * pixel, y + (4 - row) * pixel, pixel, pixel, color);
            cx += 4 * pixel;
        }
    }

    /// `s` centred on `mid`.
    public static void Banner(PixelCanvas c, string s, double y, double pixel, Brush color, double mid)
        => Text(c, s, mid - Width(s, pixel) / 2, y, pixel, color);

    public static double Width(string s, double pixel) => BreakGameArt.TextWidth(s, pixel);
}
