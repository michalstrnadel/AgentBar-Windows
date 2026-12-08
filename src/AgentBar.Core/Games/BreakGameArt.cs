namespace AgentBar.Core.Games;

/// The break game's pictures, drawn the way Clawd's scenes are (`ClawdSceneArt`):
/// text art, one character per pixel, edited by editing the picture. Rendered once
/// and drawn without smoothing, so the pixels stay pixels. scripts/extract-art.js
/// writes the same pictures to art/break/*.png for the WPF views; ArtExtractionTests
/// checks they agree.
///
/// | Mark | Drawn as |
/// | --- | --- |
/// | `o` `O` | Clawd's body, in shade |
/// | `#` | eye |
/// | `r` | antenna tip, wasp red |
/// | `y` `Y` | amber, deep amber |
/// | `v` `V` | drone blue, deep blue |
/// | `g` `G` | wing green, deep green |
/// | `p` `P` | boss purple, deep purple |
/// | `w` | white |
/// | `.` | empty |
public static class BreakGameArt
{
    public static readonly IReadOnlyDictionary<char, uint> Palette = new Dictionary<char, uint>
    {
        ['o'] = 0xd77757, ['O'] = 0xbd674b, ['#'] = 0x000000, ['r'] = 0xe5534b,
        ['y'] = 0xf5c542, ['Y'] = 0xf08a2b, ['v'] = 0x8ab4f8, ['V'] = 0x4f6e9c,
        ['g'] = 0x5fd38d, ['G'] = 0x2f8f5b, ['p'] = 0xb48cf2, ['P'] = 0x7a52c4, ['w'] = 0xffffff,
    };

    /// Clawd as the ship: antenna up, eyes forward, legs as the exhaust.
    public static readonly string Ship = """
        .....r.....
        .....o.....
        ...ooooo...
        ..oo#o#oo..
        .ooooooooo.
        ooooooooooo
        O.O.O.O.O.O
        """;

    /// Two wing beats per bug, alternated as the formation sways.
    public static readonly IReadOnlyDictionary<BreakGame.Kind, IReadOnlyList<string>> Bugs =
        new Dictionary<BreakGame.Kind, IReadOnlyList<string>>
        {
            [BreakGame.Kind.Drone] = new[]
            {
                """
                ..v.....v..
                ...v...v...
                ..vvvvvvv..
                .vv#vvv#vv.
                vvvvvvvvvvv
                V.vvvvvvv.V
                V.V.....V.V
                """,
                """
                ..v.....v..
                V..v...v..V
                V.vvvvvvv.V
                Vvv#vvv#vvV
                .vvvvvvvvv.
                ..vvvvvvv..
                .V.......V.
                """,
            },
            [BreakGame.Kind.Wasp] = new[]
            {
                """
                ...r...r...
                ....r.r....
                g.yyyyyyy.g
                gGy#yyy#yGg
                gGyyyyyyyGg
                g..YyyyY..g
                ....Y.Y....
                """,
                """
                ...r...r...
                ....r.r....
                ..yyyyyyy..
                .gy#yyy#yg.
                gGyyyyyyyGg
                gG.YyyyY.Gg
                ....Y.Y....
                """,
            },
            [BreakGame.Kind.Boss] = new[]
            {
                """
                ....y.y....
                ...ppppp...
                ..pp#p#pp..
                Ppppppppppp
                PPpppppppPP
                P.pPpppPp.P
                ..P.....P..
                """,
                """
                ....y.y....
                ...ppppp...
                ..pp#p#pp..
                .ppppppppp.
                PPpppppppPP
                PPpPpppPpPP
                .P.......P.
                """,
            },
        };

    /// A burst, big to small.
    public static readonly IReadOnlyList<string> Burst = new[]
    {
        """
        ...y...
        .y.Y.y.
        ..YwY..
        yYwwwYy
        ..YwY..
        .y.Y.y.
        ...y...
        """,
        """
        y..Y..y
        .Y...Y.
        ...w...
        Y.w.w.Y
        ...w...
        .Y...Y.
        y..Y..y
        """,
    };

    /// A token: what a diving bug drops now and then.
    public static readonly string Token = """
        ..yyy..
        .yYYYy.
        yYyyyYy
        yYyYyYy
        yYyyyYy
        .yYYYy.
        ..yyy..
        """;

    /// One pixel per mark, in `colors` (this game's palette unless another game
    /// passes its own). Null for an empty picture, like the CGImage it replaces.
    public static PixelArt.Bitmap? Image(string art, IReadOnlyDictionary<char, uint>? colors = null)
    {
        var bmp = PixelArt.Rasterize(art, colors ?? Palette);
        return bmp.Width > 0 && bmp.Height > 0 ? bmp : null;
    }

    // MARK: - Pixel font

    /// Three by five, rows top to bottom, `#` lit. Enough for the stats and banners.
    public static readonly IReadOnlyDictionary<char, string> Glyphs = new Dictionary<char, string>
    {
        ['A'] = ".#.#.#####.##.#", ['B'] = "##.#.###.#.###.", ['C'] = ".###..#..#...##", ['D'] = "##.#.##.##.###.",
        ['E'] = "####..##.#..###", ['F'] = "####..##.#..#..", ['G'] = ".###..#.##.#.##", ['H'] = "#.##.#####.##.#",
        ['I'] = "###.#..#..#.###", ['J'] = "..#..#..##.#.#.", ['K'] = "#.##.###.#.##.#", ['L'] = "#..#..#..#..###",
        ['M'] = "#.########.##.#", ['N'] = "##.#.##.##.##.#", ['O'] = ".#.#.##.##.#.#.", ['P'] = "##.#.###.#..#..",
        ['Q'] = ".#.#.##.###..##", ['R'] = "##.#.###.#.##.#", ['S'] = ".###...#...###.", ['T'] = "###.#..#..#..#.",
        ['U'] = "#.##.##.##.####", ['V'] = "#.##.##.##.#.#.", ['W'] = "#.##.########.#", ['X'] = "#.##.#.#.#.##.#",
        ['Y'] = "#.##.#.#..#..#.", ['Z'] = "###..#.#.#..###", ['0'] = "####.##.##.####", ['1'] = ".#.##..#..#.###",
        ['2'] = "##...#.#.#..###", ['3'] = "##...#.#...###.", ['4'] = "#.##.####..#..#", ['5'] = "####..##...###.",
        ['6'] = ".###..####.####", ['7'] = "###..#.#..#..#.", ['8'] = "####.#####.####", ['9'] = "####.####..###.",
        [' '] = "...............", ['-'] = "......###......", [':'] = "....#.....#....", ['!'] = ".#..#..#.....#.",
        ['.'] = ".............#.", ['·'] = ".......#.......", ['<'] = "..#.#.#...#...#", ['>'] = "#...#...#.#.#..",
        ['='] = "...###...###...", ['?'] = "##...#.#.....#.", ['+'] = "....#.###.#....", ['/'] = "..#..#.#.#..#..",
    };

    /// The lit cells of a glyph, as (column, row) with row 0 at the top. A glyph
    /// table entry of the wrong length draws nothing rather than garbage.
    public static IReadOnlyList<(int Col, int Row)> Cells(char c)
    {
        var upper = char.ToUpperInvariant(c);
        if (!Glyphs.TryGetValue(upper, out var g) || g.Length != 15) return Array.Empty<(int, int)>();
        var cells = new List<(int, int)>();
        for (var i = 0; i < g.Length; i++)
            if (g[i] == '#') cells.Add((i % 3, i / 3));
        return cells;
    }

    /// Width in points of `text` at `pixel` points to a font pixel: three lit
    /// columns and one gap per character, no gap after the last.
    public static double TextWidth(string text, double pixel)
        => string.IsNullOrEmpty(text) ? 0 : (text.Length * 4 - 1) * pixel;
}
