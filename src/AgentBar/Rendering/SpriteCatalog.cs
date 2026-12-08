using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AgentBar.Rendering;

/// A decoded, ready-to-draw sprite for one agent: every frame of its artwork, its
/// working loop, its resting picture, and the loop's playback rate.
public sealed class Sprite
{
    /// Every frame of the artwork, frame 0 first (frame 0 rests).
    public IReadOnlyList<ImageSource> Frames { get; init; } = Array.Empty<ImageSource>();
    /// The working loop: `Frames`, except for a `markFrames` agent, whose frame 0 is
    /// a resting-only mark and whose loop is frames 1…N.
    public IReadOnlyList<ImageSource> Loop { get; init; } = Array.Empty<ImageSource>();
    /// Shown while the agent is idle or done: frame 0 of the artwork.
    public ImageSource? Resting { get; init; }
    public double Fps { get; init; } = 11;
    /// How tall the island draws it, in points (macOS `IconRenderer.fit`): 17 for the
    /// animated mascots, 15 for a single mark. Its width follows the picture.
    public double MarkHeight { get; init; } = 17;
    /// The agent alone, for a one-line row: the mascot's own mark where the artwork
    /// has one (Copilot's frames carry their working dots beside it), else `Resting`.
    public ImageSource? Mark { get => _mark ?? Resting; init => _mark = value; }
    private readonly ImageSource? _mark;
    public bool IsEmpty => Frames.Count == 0;
}

/// Per-agent sprites from the embedded art (`ArtCatalog`, groups `mascot` and
/// `mark`), built the way the macOS `Agent.Artwork` cases say:
/// - `frames` (Copilot) and `clawd` (Claude's walk): every frame loops, frame 0 rests;
/// - `markFrames` (Codex, Antigravity): frame 0 is the resting-only mark, the loop
///   is frames 1…N;
/// - `tintedMark` (Qwen, Devin): one monochrome mark recoloured with the brand;
/// - `colorMark` (Gemini) and `appIconMark` (Cursor, OpenCode): one full-colour mark.
///   (macOS knocks the app-icon marks out only for its monochrome menu-bar mode,
///   which the Windows tray does not have, so here they stay in colour.)
/// Everything is decoded once and cached.
public static class SpriteCatalog
{
    private enum Kind { Frames, MarkFrames, Clawd, TintedMark, ColorMark, AppIconMark }

    /// Art names and brand colours as macOS has them (Agents.swift), so marks for
    /// agents the app-side catalog does not list yet still tint right.
    private static readonly Dictionary<string, (Kind Kind, string Name, double Fps, uint Brand)> Artwork = new()
    {
        ["claude"] = (Kind.Clawd, "claude", 12.5, 0xD97757),
        ["codex"] = (Kind.MarkFrames, "codex", 11, 0x10A37F),
        ["copilot"] = (Kind.Frames, "copilot", 11, 0x8250DF),
        ["antigravity"] = (Kind.MarkFrames, "antigravity", 11, 0x4285F4),
        ["cursor"] = (Kind.AppIconMark, "cursorLogo", 1, 0),
        ["gemini"] = (Kind.ColorMark, "geminiLogo", 1, 0x1A80FD),
        ["qwen"] = (Kind.TintedMark, "qwenMark", 1, 0x615CED),
        ["opencode"] = (Kind.AppIconMark, "opencodeMark", 1, 0),
        ["devin"] = (Kind.TintedMark, "devinMark", 1, 0x2B80FF),
    };

    private static readonly Dictionary<string, Sprite> Cache = new();

    public static Sprite For(string agentId)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(agentId, out var cached)) return cached;
            var sprite = Build(agentId);
            Cache[agentId] = sprite;
            return sprite;
        }
    }

    private static Sprite Build(string agentId)
    {
        if (!Artwork.TryGetValue(agentId, out var art)) return new Sprite(); // IconRenderer falls back to a dot
        switch (art.Kind)
        {
            case Kind.Frames:
            case Kind.Clawd:
            {
                var frames = ArtCatalog.Frames("mascot", art.Name);
                var own = ArtCatalog.Get("mark", art.Name + "MascotMark");
                return new Sprite { Frames = frames, Loop = frames, Resting = frames.Count > 0 ? frames[0] : null, Fps = art.Fps,
                                    Mark = own is null ? null : Trim(own, widthOnly: false) };
            }
            case Kind.MarkFrames:
            {
                var frames = ArtCatalog.Frames("mascot", art.Name);
                if (frames.Count == 0) return new Sprite();
                IReadOnlyList<ImageSource> loop = frames.Count > 1 ? frames.Skip(1).ToArray() : frames.ToArray();
                // The canvas keeps room for the working dots; at rest the mark is
                // cropped to its own width (full height, so it keeps its scale).
                return new Sprite { Frames = frames, Loop = loop, Resting = Trim(frames[0], widthOnly: true), Fps = art.Fps };
            }
            default:
            {
                var mark = ArtCatalog.Get("mark", art.Name);
                if (mark is null) return new Sprite();
                var trimmed = Trim(mark, widthOnly: false);
                ImageSource img = art.Kind == Kind.TintedMark ? Tint(trimmed, art.Brand) : trimmed;
                return new Sprite { Frames = new[] { img }, Loop = new[] { img }, Resting = img, Fps = 1, MarkHeight = 15 };
            }
        }
    }

    /// Crops transparent margins (macOS `IconRenderer.trim` / `trimWidth`): a mark
    /// drawn on a wide canvas would otherwise come out a sliver of the box it is fitted to.
    internal static BitmapSource Trim(BitmapSource source, bool widthOnly)
    {
        var bmp = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int w = bmp.PixelWidth, h = bmp.PixelHeight, stride = w * 4;
        var px = new byte[h * stride];
        bmp.CopyPixels(px, stride, 0);
        int minX = w, minY = h, maxX = -1, maxY = -1;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                if (px[y * stride + x * 4 + 3] > 5)
                {
                    if (x < minX) minX = x; if (x > maxX) maxX = x;
                    if (y < minY) minY = y; if (y > maxY) maxY = y;
                }
        if (maxX < minX) return source;
        if (widthOnly) { minY = 0; maxY = h - 1; }
        var crop = new CroppedBitmap(bmp, new System.Windows.Int32Rect(minX, minY, maxX - minX + 1, maxY - minY + 1));
        crop.Freeze();
        return crop;
    }

    /// Recolour every pixel to the brand colour, keeping the source alpha — turns a
    /// monochrome mark into a brand-tinted glyph.
    private static ImageSource Tint(BitmapSource source, uint brand)
    {
        var bmp = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var w = bmp.PixelWidth;
        var h = bmp.PixelHeight;
        var stride = w * 4;
        var px = new byte[h * stride];
        bmp.CopyPixels(px, stride, 0);

        for (var i = 0; i < px.Length; i += 4)
        {
            px[i] = (byte)(brand & 0xff);
            px[i + 1] = (byte)((brand >> 8) & 0xff);
            px[i + 2] = (byte)((brand >> 16) & 0xff);
            // px[i + 3] (alpha) preserved
        }

        var outBmp = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
        outBmp.WritePixels(new System.Windows.Int32Rect(0, 0, w, h), px, stride, 0);
        outBmp.Freeze();
        return outBmp;
    }
}
