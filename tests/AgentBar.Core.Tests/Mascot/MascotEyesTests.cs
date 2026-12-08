using System.IO.Compression;
using AgentBar.Core.Mascot;
using AgentBar.Core.Usage;
using E = AgentBar.Core.Mascot.MascotEyes;
using P = AgentBar.Core.Mascot.MascotPersonality;

namespace AgentBar.Core.Tests.Mascot;

/// The eye and claw searches (macOS `MascotPersonalityTests` "Eyes" and "Wave", and
/// `ClawdSceneTests`' hand frames), on grids drawn here and on the real art the app
/// embeds.
public class MascotEyesTests
{
    private static Func<int, int, bool> Grid(string[] rows, char c) => (x, y) => rows[y][x] == c;

    // MARK: - Eyes

    /// Two dots inside a block, drawn as a grid: what Clawd looks like to the search.
    [Fact]
    public void FindsTwoIslands()
    {
        var art = new[]
        {
            "..........",
            ".########.",
            ".#oo##oo#.",
            ".#oo##oo#.",
            ".########.",
            "..........",
        };
        var boxes = E.Islands(10, 6, Grid(art, 'o'));
        Assert.Equal(new[] { new E.PixelBox(2, 2, 3, 3), new E.PixelBox(6, 2, 7, 3) }, boxes);
        Assert.True(E.LooksLikeEyes(boxes, 10, 6));
    }

    [Fact]
    public void RefusesArtThatIsNotAPairOfEyes()
    {
        var one = new List<E.PixelBox> { new(2, 2, 3, 3) };
        Assert.False(E.LooksLikeEyes(one, 10, 6));
        // Touching the edge: an outline, not an eye.
        Assert.False(E.LooksLikeEyes(one.Append(new E.PixelBox(0, 2, 1, 3)).ToList(), 10, 6));
        // Too big to be an eye.
        Assert.False(E.LooksLikeEyes(one.Append(new E.PixelBox(3, 1, 8, 4)).ToList(), 10, 6));
    }

    /// The real sprite: if Clawd is ever regenerated and the search stops finding his
    /// eyes, the gaze switches itself off — this is what says so out loud.
    [Fact]
    public void FindsClawdsEyes()
    {
        var rest = Art("mascot", "claude_0");
        var eyes = E.Find(rest);
        Assert.NotNull(eyes);
        Assert.Equal(2, eyes!.Ink.Count);
        var (left, right) = (eyes.Ink[0], eyes.Ink[1]);
        if (left.MinX > right.MinX) (left, right) = (right, left);
        Assert.True(left.MaxX < right.MinX);
        var step = E.StepFor(rest);
        foreach (var e in eyes.Ink)
        {
            // Upper half of the mark (y down), and room for a step every way.
            Assert.True((e.MinY + e.MaxY) / 2.0 < rest.Height / 2.0);
            Assert.True(e.MinX - step > 0 && e.MaxX + step < rest.Width - 1 && e.MinY - step > 0);
        }
    }

    /// Clawd raises a hand to ask; his eyes move there too, so they must be found on
    /// every frame of both scenes.
    [Theory]
    [InlineData("approve")]
    [InlineData("ask")]
    public void FindsTheEyesOnTheRaisedHandFrames(string scene)
    {
        var dir = Path.Combine(Root(), "src", "AgentBar", "Resources", "art", "clawd-scene");
        var frames = Directory.GetFiles(dir, scene + "_*.png");
        Assert.NotEmpty(frames);
        foreach (var f in frames) Assert.NotNull(E.Find(Png.Read(f)));
    }

    /// Moving the eyes changes only the eyes and what surrounds them; ahead and open
    /// is the frame as drawn.
    [Fact]
    public void RedrawMovesOnlyTheEyes()
    {
        var rest = Art("mascot", "claude_0");
        var eyes = E.Find(rest)!;
        var step = E.StepFor(rest);
        Assert.True(E.Redraw(rest, eyes, P.Pupil.Ahead, false, step).SamePixels(rest));
        foreach (var pupil in new[] { new P.Pupil(1, 0), new P.Pupil(-1, 1), new P.Pupil(0, -1) })
        {
            var moved = E.Redraw(rest, eyes, pupil, false, step);
            Assert.False(moved.SamePixels(rest));
            for (var y = 0; y < rest.Height; y++)
            for (var x = 0; x < rest.Width; x++)
            {
                if (moved.Pixel(x, y) == rest.Pixel(x, y)) continue;
                Assert.Contains(eyes.Cover, b => x >= b.MinX - step && x <= b.MaxX + step && y >= b.MinY - step && y <= b.MaxY + step);
            }
        }
        // Shut: the eye keeps only its bottom, so less of it is dark.
        int Dark(PixelImage img) => Enumerable.Range(0, img.Width * img.Height)
            .Count(i => (img.Luminance(i % img.Width, i / img.Width) ?? 1) < 0.45);
        Assert.True(Dark(E.Redraw(rest, eyes, P.Pupil.Ahead, true, step)) < Dark(rest));
    }

    /// Pupil `dy` counts up, as on macOS; bitmaps count down.
    [Fact]
    public void APupilUpMovesTheEyeUpTheBitmap()
    {
        var art = new[]
        {
            "##########",
            "##########",
            "##o####o##",
            "##########",
            "##########",
            "##########",
        };
        var img = new PixelImage(10, 6);
        for (var y = 0; y < 6; y++)
        for (var x = 0; x < 10; x++)
            img.Set(x, y, art[y][x] == 'o' ? 0xFF000000u : 0xFFD77757u);
        var eyes = E.Find(img)!;
        var up = E.Redraw(img, eyes, new P.Pupil(0, 1), false);
        Assert.Equal(0xFF000000u, up.Pixel(2, 1));
        Assert.NotEqual(0xFF000000u, up.Pixel(2, 2));
        var right = E.Redraw(img, eyes, new P.Pupil(1, 0), false);
        Assert.Equal(0xFF000000u, right.Pixel(3, 2));
        Assert.NotEqual(0xFF000000u, right.Pixel(2, 2));
    }

    [Fact]
    public void TheStepIsAboutOneMacPoint()
    {
        Assert.Equal(2, E.StepFor(new PixelImage(51, 36)));
        Assert.Equal(1, E.StepFor(new PixelImage(22, 12)));
        Assert.Equal(1, E.StepFor(new PixelImage(4, 4)));
    }

    // MARK: - Wave

    /// A body with an arm out of each side, drawn as a grid. The right arm waves.
    [Fact]
    public void FindsTheRightClawStub()
    {
        var art = new[]
        {
            "..........",
            "...####...",
            "...####...",
            ".########.",
            ".########.",
            "...####...",
            "...####...",
            "...#..#...",
        };
        var found = E.ClawStub(10, 8, Grid(art, '#'));
        Assert.NotNull(found);
        Assert.Equal(6, found!.Value.Shoulder);
        Assert.Equal(new E.PixelBox(7, 3, 8, 4), found.Value.Stub);
    }

    [Fact]
    public void RefusesArtWithNoClawToWave()
    {
        E.PixelBox? Stub(string[] rows) => E.ClawStub(rows[0].Length, rows.Length, Grid(rows, '#'))?.Stub;
        // Nothing out to the right.
        Assert.Null(Stub(new[] { "......", ".###..", ".###..", ".###..", ".###..", "......" }));
        // Up against the top: nowhere to lift it.
        Assert.Null(Stub(new[] { ".#####", ".###..", ".###..", ".###..", ".###..", "......" }));
        // Not touching the body: a speck, not an arm.
        Assert.Null(Stub(new[] { "......", ".###..", ".###.#", ".###.#", ".###..", "......" }));
    }

    /// The real sprite: his right claw is found, and every wave frame differs from the
    /// resting one only out past the shoulder — the face, the body, the legs and the
    /// other arm stay exactly where they were.
    [Fact]
    public void ClawdWavesOnlyHisClaw()
    {
        var rest = Art("mascot", "claude_0");
        var claw = E.FindClaw(rest);
        Assert.NotNull(claw);
        var eyes = E.Find(rest)!;
        Assert.True(claw!.Stub.MinX > eyes.Ink.Max(b => b.MaxX));
        Assert.True(claw.Stub.Height * 2 < claw.PixelsHigh);
        Assert.True(claw.Lift >= 2);
        var frames = E.WaveFrames(rest, claw)!;
        Assert.Equal(6, frames.Count);
        Assert.Same(rest, frames[^1]);
        var raised = new List<int>();
        foreach (var frame in frames.Take(5))
        {
            var changed = 0;
            for (var y = 0; y < rest.Height; y++)
            for (var x = 0; x < rest.Width; x++)
            {
                if (frame.Pixel(x, y) == rest.Pixel(x, y)) continue;
                Assert.True(x > claw.Shoulder, $"pixel {x},{y} changed inside the body");
                changed++;
            }
            Assert.True(changed > 0);
            var tip = claw.Stub.MaxX;
            raised.Add(Enumerable.Range(0, rest.Height).FirstOrDefault(y => frame.Alpha(tip, y) > 128, rest.Height));
        }
        // Up is higher than half, and the half frames agree with each other.
        Assert.True(raised[1] < raised[0]);
        Assert.Equal(raised[0], raised[2]);
        Assert.Equal(raised[1], raised[3]);
    }

    // MARK: - Backpack

    [Fact]
    public void TheBackpackFillsWithTheContext()
    {
        var rest = Art("mascot", "claude_0");
        var whole = (0.0, 0.0, (double)rest.Width, (double)rest.Height);
        Assert.Same(rest, E.Backpack(rest, ContextGauge.Level.Hidden, whole));
        var packed = new[] { ContextGauge.Level.Notice, ContextGauge.Level.High, ContextGauge.Level.Critical }
            .Select(l => E.Backpack(rest, l, whole)).ToList();
        Assert.All(packed, p => Assert.False(p.SamePixels(rest)));
        Assert.False(packed[0].SamePixels(packed[1]));
        Assert.False(packed[1].SamePixels(packed[2]));
        // The flap, three art pixels wide on his back (row 4 from the top).
        var cell = rest.Height / 12.0;
        Assert.Equal(E.PackFlap, packed[0].Pixel(0, (int)(4.5 * cell)));
        // In one ink, a row not yet filled is cut out of him.
        var mono = E.Backpack(rest, ContextGauge.Level.Notice, whole, ink: 0xFFFFFFFF);
        Assert.Equal(0u, mono.Alpha(0, (int)(5.5 * cell)));
        Assert.Equal(0xFFFFFFFFu, mono.Pixel(0, (int)(7.5 * cell)));
    }

    // MARK: - Art

    /// The repository root, from this file (three folders up).
    private static string Root([System.Runtime.CompilerServices.CallerFilePath] string file = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", "..", ".."));

    private static PixelImage Art(string group, string name) =>
        Png.Read(Path.Combine(Root(), "src", "AgentBar", "Resources", "art", group, name + ".png"));

    /// Just enough PNG to read the app's own art: 8-bit RGBA or RGB, not interlaced.
    private static class Png
    {
        public static PixelImage Read(string path)
        {
            var bytes = File.ReadAllBytes(path);
            int w = 0, h = 0, type = 0;
            var idat = new MemoryStream();
            for (var i = 8; i < bytes.Length;)
            {
                var len = bytes[i] << 24 | bytes[i + 1] << 16 | bytes[i + 2] << 8 | bytes[i + 3];
                var kind = System.Text.Encoding.ASCII.GetString(bytes, i + 4, 4);
                if (kind == "IHDR")
                {
                    w = BE(bytes, i + 8);
                    h = BE(bytes, i + 12);
                    Assert.Equal(8, bytes[i + 16]);
                    type = bytes[i + 17];
                    Assert.Equal(0, bytes[i + 20]);
                }
                else if (kind == "IDAT") idat.Write(bytes, i + 8, len);
                i += 12 + len;
            }
            var bpp = type == 6 ? 4 : type == 2 ? 3 : throw new NotSupportedException($"PNG colour type {type}");
            idat.Position = 0;
            using var z = new ZLibStream(idat, CompressionMode.Decompress);
            var raw = new MemoryStream();
            z.CopyTo(raw);
            var data = raw.ToArray();
            var stride = w * bpp;
            var prev = new byte[stride];
            var img = new PixelImage(w, h);
            for (var y = 0; y < h; y++)
            {
                var filter = data[y * (stride + 1)];
                var line = new byte[stride];
                Array.Copy(data, y * (stride + 1) + 1, line, 0, stride);
                for (var x = 0; x < stride; x++)
                {
                    int a = x >= bpp ? line[x - bpp] : 0, b = prev[x], c = x >= bpp ? prev[x - bpp] : 0;
                    line[x] = (byte)(line[x] + filter switch
                    {
                        1 => a,
                        2 => b,
                        3 => (a + b) / 2,
                        4 => Paeth(a, b, c),
                        _ => 0,
                    });
                }
                for (var x = 0; x < w; x++)
                {
                    var o = x * bpp;
                    var alpha = bpp == 4 ? line[o + 3] : (byte)255;
                    img.Set(x, y, (uint)(alpha << 24 | line[o] << 16 | line[o + 1] << 8 | line[o + 2]));
                }
                prev = line;
            }
            return img;
        }

        private static int BE(byte[] b, int i) => b[i] << 24 | b[i + 1] << 16 | b[i + 2] << 8 | b[i + 3];

        private static int Paeth(int a, int b, int c)
        {
            var p = a + b - c;
            int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
            return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
        }
    }
}
