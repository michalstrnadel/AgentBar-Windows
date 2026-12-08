using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AgentBar.Core.Agents;
using AgentBar.Core.Recap;
using AgentBar.Rendering;

namespace AgentBar.Recap;

/// The image keys the recap renderers draw with (`ICanvas.Image(key, …)`), answered
/// from the app's artwork — the WPF half of `WrapStyle.mark(for:)`.
///
/// `"mark:<agentId>"` is an agent's mark at poster size, from its source artwork rather
/// than the tray's small frames, which would blur at this scale: the first frame of a
/// mascot, or the agent's single mark, trimmed of its transparent margins; a
/// monochrome mark tinted with `WrapStyle.Colour`; a monogram drawn for an agent with
/// no artwork. Clawd is drawn as pixels by `WrapStyle.Clawd` instead and answers null.
///
/// Every image is built once, frozen (so any thread may draw it) and cached; a key
/// nobody knows is null, never an exception.
public static class RecapImages
{
    private static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.Ordinal);

    /// The `mark` group's names for each single-mark agent's resource key, as
    /// scripts/extract-art.js wrote them from the macOS artwork.
    private static readonly Dictionary<string, string> MarkNames = new(StringComparer.Ordinal)
    {
        ["cursor"] = "cursorLogo",
        ["gemini"] = "geminiLogo",
        ["qwen"] = "qwenMark",
        ["opencode"] = "opencodeMark",
        ["devin"] = "devinMark",
    };

    /// The resolver to hand `RecapBitmap.Render` and `WpfCanvas`.
    public static readonly Func<string, ImageSource?> Resolver = Resolve;

    public static ImageSource? Resolve(string key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var hit)) return hit;
        }
        ImageSource? image = null;
        try
        {
            if (key.StartsWith("mark:", StringComparison.Ordinal)) image = Mark(key["mark:".Length..]);
        }
        catch (Exception)
        {
            // A picture that will not decode is a card without that mark, not a crash.
            image = null;
        }
        lock (Cache)
        {
            Cache[key] = image;
        }
        return image;
    }

    /// An agent's mark at poster size, or null for Clawd and for art that is missing.
    public static ImageSource? Mark(string agentId)
    {
        var agent = Agent.ById(agentId);
        var art = agent.Artwork;
        switch (art.Kind)
        {
            case ArtworkKind.Clawd:
                return null;
            case ArtworkKind.Frames:
            case ArtworkKind.MarkFrames:
                return ArtCatalog.Get("mascot", art.ResourceKey, 0) is { } frame ? Trim(frame) : null;
            case ArtworkKind.ColorMark:
            case ArtworkKind.AppIconMark:
                return Single(art.ResourceKey) is { } mark ? Trim(mark) : null;
            case ArtworkKind.TintedMark:
                return Single(art.ResourceKey) is { } mono ? Tint(Trim(mono), WrapStyle.Colour(agentId)) : null;
            case ArtworkKind.Monogram:
                return Monogram(art.Letter ?? "?", 256, WrapStyle.Colour(agentId));
            default:
                return null;
        }
    }

    private static BitmapSource? Single(string resourceKey) =>
        ArtCatalog.Get("mark", MarkNames.TryGetValue(resourceKey, out var name) ? name : resourceKey);

    private static byte[] Pixels(BitmapSource source, out int width, out int height)
    {
        var bmp = source.Format == PixelFormats.Bgra32 ? source : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        width = bmp.PixelWidth;
        height = bmp.PixelHeight;
        var px = new byte[height * width * 4];
        bmp.CopyPixels(px, width * 4, 0);
        return px;
    }

    /// Crop transparent margins so differently-padded source canvases all behave the
    /// same (`IconRenderer.trim`: anything above 2 % alpha counts as the picture).
    public static BitmapSource Trim(BitmapSource source)
    {
        var px = Pixels(source, out var w, out var h);
        int minX = w, minY = h, maxX = -1, maxY = -1;
        for (var y = 0; y < h; y++)
        {
            var row = y * w * 4;
            for (var x = 0; x < w; x++)
            {
                if (px[row + x * 4 + 3] <= 5) continue; // 0.02 × 255
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }
        if (maxX < minX || maxY < minY) return source;
        if (minX == 0 && minY == 0 && maxX == w - 1 && maxY == h - 1) return source;
        var cropped = new CroppedBitmap(source, new Int32Rect(minX, minY, maxX - minX + 1, maxY - minY + 1));
        cropped.Freeze();
        return cropped;
    }

    /// Every pixel recoloured to `argb`, keeping the source's alpha: a monochrome mark
    /// as a glyph in the agent's colour.
    public static BitmapSource Tint(BitmapSource source, uint argb)
    {
        var px = Pixels(source, out var w, out var h);
        var a = (argb >> 24) & 0xFF;
        for (var i = 0; i < px.Length; i += 4)
        {
            px[i] = (byte)(argb & 0xFF);
            px[i + 1] = (byte)((argb >> 8) & 0xFF);
            px[i + 2] = (byte)((argb >> 16) & 0xFF);
            px[i + 3] = (byte)(px[i + 3] * a / 255);
        }
        var bmp = BitmapSource.Create(w, h, source.DpiX > 0 ? source.DpiX : 96, source.DpiY > 0 ? source.DpiY : 96,
                                      PixelFormats.Bgra32, null, px, w * 4);
        bmp.Freeze();
        return bmp;
    }

    /// `IconRenderer.monogram`: one letter knocked out of a filled rounded square,
    /// `height` pixels a side, in `argb`. The letter is centred on its cap height, not
    /// its line box, so it sits optically in the middle instead of riding high on the
    /// descender's room.
    public static BitmapSource Monogram(string letter, int height, uint argb)
    {
        var h = (double)height;
        var plate = new RectangleGeometry(new Rect(0, 0, h, h), h * 0.24, h * 0.24);
        var face = new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal,
                                FontWeights.ExtraBold, FontStretches.Normal);
        var size = h * 0.66;
        var ft = new FormattedText(letter, CultureInfo.GetCultureInfo("en-US"), FlowDirection.LeftToRight, face, size,
                                   Brushes.Black, 1.0);
        var cap = face.CapsHeight * size;
        var baseline = (h + cap) / 2; // top-down: the cap's top at (h - cap) / 2
        var origin = new Point(Math.Round((h - ft.WidthIncludingTrailingWhitespace) / 2), baseline - ft.Baseline);
        var glyph = ft.BuildGeometry(origin);
        var knocked = new CombinedGeometry(GeometryCombineMode.Exclude, plate, glyph);
        knocked.Freeze();

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            dc.DrawGeometry(WpfCanvas.Brush(argb), null, knocked);
        var bmp = new RenderTargetBitmap(height, height, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }
}
