namespace AgentBar.Core.Games;

/// Text art, one character per pixel, turned into pixels: the format every drawn
/// picture in AgentBar uses (`ClawdSceneArt`, `BreakGameArt`, `HuntGameArt`).
/// Platform-neutral on purpose — the result is plain ARGB, and the WPF side turns
/// it into a bitmap drawn without smoothing, so the pixels stay pixels.
public static class PixelArt
{
    /// Width x height ARGB pixels, rows top to bottom; 0 is clear.
    public sealed record Bitmap(int Width, int Height, uint[] Argb)
    {
        public uint At(int x, int y) => Argb[y * Width + x];
    }

    /// The lines of `art`, whatever line endings the source file was checked out with.
    public static string[] Lines(string art)
        => art.Replace("\r\n", "\n").Split('\n');

    /// `art` with each mark coloured from `palette`. A mark missing from the
    /// palette ('.' among them) is clear; with `only`, so is every mark not in it.
    /// `minWidth` widens the canvas (a Clawd pose is always 22 wide).
    public static Bitmap Rasterize(string art, IReadOnlyDictionary<char, uint> palette,
                                   ISet<char>? only = null, int minWidth = 0)
    {
        var lines = Lines(art);
        var h = lines.Length;
        var w = Math.Max(minWidth, lines.Length == 0 ? 0 : lines.Max(l => l.Length));
        var px = new uint[w * h];
        for (var y = 0; y < h; y++)
        {
            var line = lines[y];
            for (var x = 0; x < line.Length; x++)
            {
                var mark = line[x];
                if (!palette.TryGetValue(mark, out var rgb)) continue;
                if (only is not null && !only.Contains(mark)) continue;
                px[y * w + x] = 0xff000000 | (rgb & 0xffffff);
            }
        }
        return new Bitmap(w, h, px);
    }

    /// Every line the same length: a ragged picture is a typo.
    public static bool IsRectangular(string art)
        => Lines(art).Select(l => l.Length).Distinct().Count() == 1;

    /// Mirrored side to side, or (`horizontally: false`) upside down.
    public static string Flipped(string art, bool horizontally = true)
    {
        var lines = Lines(art);
        if (horizontally) return string.Join("\n", lines.Select(l => new string(l.Reverse().ToArray())));
        return string.Join("\n", lines.Reverse());
    }
}
