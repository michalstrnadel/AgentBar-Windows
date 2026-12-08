using System.Globalization;
using AgentBar.Core.Agents;
using AgentBar.Core.Mascot;

namespace AgentBar.Core.Recap;

/// The recap's look: palettes, type, motion, and the few drawing primitives the
/// card is made of. Kept apart from `WrapRenderer` so the card reads as layout,
/// and so one change to the type or the easing reaches all of them.
///
/// Everything draws into a **flipped** canvas (y grows downward) whose short side
/// is 1080 units: `u` converts. The live window and every export call the same
/// functions, so a shared card is exactly what was on screen. Wrapped, the receipt
/// and a replay use these helpers too.
public static class WrapStyle
{
    // MARK: - Colour

    /// An opaque 0xRRGGBB with alpha `a`, as 0xAARRGGBB.
    public static uint Hex(uint rgb, double a = 1) => Argb.Hex(rgb, a);

    // The card: paper, ink, and nothing that glows.
    /// Where a picture someone shares leads back to: every card AgentBar renders
    /// (Your Day, the receipt, a replay) prints it, since a screenshot carries no link.
    public const string HomeUrl = "github.com/michalstrnadel/AgentBar";

    public static readonly uint Paper = Hex(0xF7F5F0);
    public static readonly uint Ink = Hex(0x1D1D1F);
    public static readonly uint Secondary = Hex(0x6E6E73);
    public static readonly uint Tertiary = Hex(0xA1A1A6);
    public static readonly uint Hairline = Hex(0xE2DED6);
    public static readonly uint Added = Hex(0x1E8E3E);
    public static readonly uint Removed = Hex(0xC5221F);

    /// An agent's colour as the recap paints it. Cursor and OpenCode wear the
    /// system label colour in the tray, which is nothing on a poster, so they
    /// get a fixed one; everyone else keeps their brand.
    public static uint Colour(string agentId) => agentId switch
    {
        "cursor" => Hex(0xE8E8E8),
        "opencode" => Hex(0xF2C14E),
        "" => Secondary,
        _ => Agent.ById(agentId).Brand,
    };

    /// An agent's colour as ink on paper: a brand too pale to read on the card
    /// (Cursor's near-white) falls back to the secondary grey.
    public static uint OnPaper(string agentId)
    {
        var c = Colour(agentId);
        return Argb.Luminance(c) > 0.8 ? Secondary : c;
    }

    /// `a` moved `t` of the way to `b`, in sRGB: the skyline's side and roof
    /// tones, flat shades of the agent's own colour rather than gradients.
    public static uint Mix(uint a, uint b, double t) => Argb.Mix(a, b, t);

    // MARK: - Motion

    public static double Clamp(double x) => Math.Min(1, Math.Max(0, x));
    public static double EaseOut(double x) { var p = 1 - Clamp(x); return 1 - p * p * p; }
    /// 0…1 for an element that starts `delay` seconds into the build and takes `dur`.
    public static double Appear(double seconds, double delay, double dur = 0.7) => Clamp((seconds - delay) / dur);

    // MARK: - Type

    /// `NSFont.systemFont(ofSize:weight:)`, SF Rounded when `rounded`.
    public static FontSpec Font(double size, FontWeight weight = FontWeight.Black, bool rounded = false) =>
        new(size, weight, rounded);

    /// The monospaced system face (`NSFont.monospacedSystemFont`).
    public static FontSpec Mono(double size, FontWeight weight = FontWeight.Regular) => new(size, weight, Mono: true);

    /// Draws `s` with its top at `y`, and returns its height. Tracking is in
    /// thousandths of an em, as a designer would say it: −40 is tight display type.
    public static double Text(ICanvas c, string s, FontSpec font, uint color, double x, double y, double width,
                              TextAlign align = TextAlign.Left, double tracking = 0, double lineHeight = 1.0,
                              double alpha = 1) =>
        c.Text(s, font, color, x, y, width, align, tracking, lineHeight, alpha);

    /// Draws attributed text with its top at `y`, and returns its height.
    public static double Rich(ICanvas c, IReadOnlyList<TextRun> runs, double x, double y, double width,
                              double lineHeight = 1.2) =>
        c.Rich(runs, x, y, width, lineHeight);

    public static SizeD Measure(ICanvas c, string s, FontSpec font, double tracking = 0) => c.Measure(s, font, tracking);

    /// The largest size up to `max` at which `s` fits on one line in `width`.
    public static FontSpec Fitting(ICanvas c, string s, double max, double width, FontWeight weight = FontWeight.Black,
                                   bool rounded = false, double tracking = -40)
    {
        var size = max;
        while (size > 12)
        {
            var f = Font(size, weight, rounded);
            if (Measure(c, s, f, tracking).Width <= width) return f;
            size *= 0.94;
        }
        return Font(size, weight, rounded);
    }

    // MARK: - Numbers

    /// "1,240", in English grouping whatever the PC's locale.
    public static string Grouped(long n) => n.ToString("#,0", CultureInfo.GetCultureInfo("en-US"));

    /// "5h 42m", counting up: minutes are what tick.
    public static string Duration(double seconds, double progress = 1) =>
        HistoryDigest.Duration(seconds * progress < 60 && seconds >= 60 ? 60 : seconds * progress);

    public static string ShortWait(double s) =>
        s < 60 ? $"{Math.Max(1, RecapTime.Round(s))} s" : HistoryDigest.Duration(s);

    // MARK: - Shapes

    public static void Fill(ICanvas c, RectD rect, uint color) => c.FillRect(rect, color);

    public static void Circle(ICanvas c, PointD center, double r, uint color) =>
        c.FillEllipse(new RectD(center.X - r, center.Y - r, r * 2, r * 2), color);

    public static void Pill(ICanvas c, RectD rect, uint color, double? radius = null)
    {
        var r = radius ?? Math.Min(rect.Width, rect.Height) / 2;
        c.FillRoundedRect(rect, r, r, color);
    }

    /// Draws an image the right way up (the canvas is flipped already).
    public static void Image(ICanvas c, string key, RectD rect, double alpha = 1) => c.Image(key, rect, alpha);

    // MARK: - Signature

    /// The foot every shared card carries: a hairline, Clawd, and where AgentBar
    /// lives — a screenshot carries no link, so the picture names it.
    public static void Signature(ICanvas c, double height, double u, double m, double inner, bool square, double alpha)
    {
        var a = alpha;
        var H = height;
        var baseY = H - (square ? 48 : 80) * u;
        Fill(c, new RectD(m, baseY - (square ? 44 : 60) * u, inner, Math.Max(1, 2 * u)), Argb.WithAlpha(Hairline, a));
        var px = (square ? 2.4 : 3) * u;
        Clawd(c, ClawdPoses(ClawdScene.Think).FirstOrDefault() ?? "", new PointD(m, baseY - 9 * px), px, a);
        var regular = Font((square ? 22 : 26) * u, FontWeight.Regular);
        var x = m + 22 * px + 14 * u;
        var line = new[]
        {
            new TextRun("AgentBar", Font((square ? 22 : 26) * u, FontWeight.Semibold), Argb.WithAlpha(Ink, a)),
            new TextRun($"  ·  free for Windows  ·  {HomeUrl}", regular, Argb.WithAlpha(Secondary, a)),
        };
        Rich(c, line, x, baseY - regular.PointSize * 1.05, inner);
    }

    // MARK: - Marks

    /// The image key for an agent's mark at poster size (`"mark:<id>"`), resolved by the
    /// WPF side from its source artwork rather than the tray's small frames, which would
    /// blur at this scale. Clawd is drawn as pixels by `Clawd(…)` instead: null for him.
    public static string? MarkKey(string agentId) =>
        Agent.ById(agentId).Artwork.Kind == ArtworkKind.Clawd ? null : "mark:" + agentId;

    /// Clawd, in his own pixels, `pixel` units to a square, with his top-left at
    /// `origin`. `pose` is a `ClawdSceneArt` grid.
    public static void Clawd(ICanvas c, string pose, PointD origin, double pixel, double alpha = 1)
    {
        var y = 0;
        foreach (var line in pose.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            for (var x = 0; x < line.Length; x++)
            {
                if (!ClawdSceneArt.Palette.TryGetValue(line[x], out var rgb)) continue;
                // A hair of overlap so neighbouring squares never show a seam.
                c.FillRect(new RectD(origin.X + x * pixel, origin.Y + y * pixel, pixel + 0.5, pixel + 0.5), Hex(rgb, alpha));
            }
            y++;
        }
    }

    /// Clawd's poses for a scene, or the thinking ones when the scene has none.
    public static IReadOnlyList<string> ClawdPoses(ClawdScene scene) =>
        scene.Reel()?.Poses ?? ClawdScene.Think.Reel()?.Poses ?? (IReadOnlyList<string>)Array.Empty<string>();
}
