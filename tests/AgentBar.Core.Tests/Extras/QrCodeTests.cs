using System.Text;
using AgentBar.Core.Extras;

namespace AgentBar.Core.Tests.Extras;

/// The QR code on Settings ▸ Phone. Checked against published ISO/IEC 18004 values
/// (the format and version information tables, the Reed–Solomon codewords of the
/// well-known "HELLO WORLD" 1-M symbol), and end to end by reading each symbol back
/// with a reader written here, independently of the encoder's own placement.
public class QrCodeTests
{
    // ---- Published reference values --------------------------------------------------

    [Theory]
    [InlineData(0, "101010000010010")]
    [InlineData(1, "101000100100101")]
    [InlineData(2, "101111001111100")]
    [InlineData(3, "101101101001011")]
    [InlineData(4, "100010111111001")]
    [InlineData(5, "100000011001110")]
    [InlineData(6, "100111110010111")]
    [InlineData(7, "100101010100000")]
    public void FormatBitsMatchTheLevelMTable(int mask, string expected) =>
        Assert.Equal(Convert.ToInt32(expected, 2), QrCode.FormatBits(mask));

    [Theory]
    [InlineData(7, 0x07C94)]
    [InlineData(8, 0x085BC)]
    [InlineData(9, 0x09A99)]
    [InlineData(10, 0x0A4D3)]
    public void VersionBitsMatchTheTable(int version, int expected) =>
        Assert.Equal(expected, QrCode.VersionBits(version));

    [Fact]
    public void ReedSolomonMatchesTheHelloWorld1MSymbol()
    {
        byte[] data = { 32, 91, 11, 120, 209, 114, 220, 77, 67, 64, 236, 17, 236, 17, 236, 17 };
        byte[] ec = { 196, 35, 39, 119, 235, 215, 231, 226, 93, 23 };
        Assert.Equal(ec, QrCode.ReedSolomon.Remainder(data, QrCode.ReedSolomon.Generator(10)));
        // The whole 1-M codeword stream is the data then the EC: one block, nothing to interleave.
        Assert.Equal(data.Concat(ec).ToArray(), QrCode.Interleave(1, data));
    }

    [Fact]
    public void GeneratorOfDegreeTenMatchesThePublishedExponents()
    {
        // α^0, α^251, α^67, α^46, α^61, α^118, α^70, α^64, α^94, α^32, α^45 (leading 1 left out).
        int[] exponents = { 251, 67, 46, 61, 118, 70, 64, 94, 32, 45 };
        var expected = exponents.Select(e => Alpha(e)).ToArray();
        Assert.Equal(expected, QrCode.ReedSolomon.Generator(10));
    }

    [Fact]
    public void ByteModeDataIsModeCountPayloadTerminatorAndPadding()
    {
        var bits = QrCode.DataBits(1, Encoding.ASCII.GetBytes("Hi"));
        // 0100 | 00000010 | 01001000 01101001 | 0000 | 0xEC 0x11 ...
        byte[] expected = { 0x40, 0x24, 0x86, 0x90, 0xEC, 0x11, 0xEC, 0x11, 0xEC, 0x11, 0xEC, 0x11, 0xEC, 0x11, 0xEC, 0x11 };
        Assert.Equal(expected, bits);
    }

    [Fact]
    public void VersionTenCountsInSixteenBits()
    {
        var bits = QrCode.DataBits(10, new byte[] { 0xAB });
        Assert.Equal(new byte[] { 0x40, 0x00, 0x1A, 0xB0 }, bits[..4]);
    }

    [Fact]
    public void CapacitiesMatchTheByteModeTable()
    {
        int[] published = { 0, 14, 26, 42, 62, 84, 106, 122, 152, 180, 213 };
        for (var v = 1; v <= 10; v++) Assert.Equal(published[v], QrCode.ByteCapacity(v));
    }

    // ---- Choosing a version ------------------------------------------------------------

    [Fact]
    public void PicksTheSmallestVersionThatFits()
    {
        Assert.Equal(1, QrCode.Encode(new string('a', 14))!.Version);
        Assert.Equal(2, QrCode.Encode(new string('a', 15))!.Version);
        Assert.Equal(10, QrCode.Encode(new string('a', 213))!.Version);
    }

    [Fact]
    public void TooLongForVersionTenIsNull() => Assert.Null(QrCode.Encode(new string('a', 214)));

    [Fact]
    public void ATypicalNtfyLinkFitsComfortably()
    {
        var link = PhoneRelay.SubscribeLink("https://ntfy.sh", "agentbar-3f9c1a7e2b5d4c08a1b2c3d4");
        var q = QrCode.Encode(link)!;
        Assert.InRange(q.Version, 2, 5);
        Assert.Equal(q.Version * 4 + 17, q.Size);
    }

    // ---- Structure ---------------------------------------------------------------------

    [Theory]
    [InlineData("ntfy://ntfy.sh/a")]
    [InlineData("ntfy://relay.example.com:8443/team/agentbar-0123456789abcdef0123456789abcdef?secure=false")]
    [InlineData("ntfy://ntfy.sh/agentbar-0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")]
    public void FindersTimingAndDarkModuleAreInPlace(string text)
    {
        var q = QrCode.Encode(text)!;
        var n = q.Size;
        foreach (var (r, c) in new[] { (0, 0), (0, n - 7), (n - 7, 0) })
            for (var dy = 0; dy < 7; dy++)
                for (var dx = 0; dx < 7; dx++)
                {
                    var ring = Math.Max(Math.Abs(dy - 3), Math.Abs(dx - 3));
                    Assert.Equal(ring != 2, q[r + dy, c + dx]);
                }
        for (var i = 8; i < n - 8; i++)
        {
            Assert.Equal(i % 2 == 0, q[6, i]);
            Assert.Equal(i % 2 == 0, q[i, 6]);
        }
        Assert.True(q[n - 8, 8]);
    }

    [Fact]
    public void VersionSevenAndUpCarryTheirVersionBlocks()
    {
        var q = QrCode.Encode(new string('v', 150))!; // version 8
        Assert.Equal(8, q.Version);
        var bits = 0;
        for (var i = 17; i >= 0; i--) bits = (bits << 1) | (q[i / 3, q.Size - 11 + i % 3] ? 1 : 0);
        Assert.Equal(QrCode.VersionBits(8), bits);
    }

    // ---- Reading it back ---------------------------------------------------------------

    [Theory]
    [InlineData("HELLO WORLD")]
    [InlineData("ntfy://ntfy.sh/agentbar-3f9c1a7e2b5d4c08")]
    [InlineData("ntfy://relay.example.com:8443/team/agentbar-0123456789abcdef0123456789abcdef?secure=false")]
    [InlineData("žluťoučký kůň — ntfy://ntfy.sh/x")]
    public void ReadsBackTheSameBytes(string text)
    {
        for (var mask = 0; mask < 8; mask++)
            Assert.Equal(Encoding.UTF8.GetBytes(text), Reader.Read(QrCode.Encode(text, mask)!));
        Assert.Equal(Encoding.UTF8.GetBytes(text), Reader.Read(QrCode.Encode(text)!));
    }

    [Theory]
    [InlineData(1)] [InlineData(4)] [InlineData(7)] [InlineData(8)] [InlineData(9)] [InlineData(10)]
    public void EveryVersionReadsBack(int version)
    {
        var data = Enumerable.Range(0, QrCode.ByteCapacity(version)).Select(i => (byte)(i * 37 + 5)).ToArray();
        var q = QrCode.Encode(data)!;
        Assert.Equal(version, q.Version);
        Assert.Equal(data, Reader.Read(q));
    }

    [Fact]
    public void TheChosenMaskHasTheLowestPenalty()
    {
        const string text = "ntfy://ntfy.sh/agentbar-3f9c1a7e2b5d4c08";
        var chosen = QrCode.Encode(text)!;
        var best = Enumerable.Range(0, 8).Min(m => QrCode.Penalty(QrCode.Encode(text, m)!.Modules));
        Assert.Equal(best, QrCode.Penalty(chosen.Modules));
    }

    [Fact]
    public void PenaltyCountsAnAllLightGrid()
    {
        // 21×21 light: N1 = 2·21·(3 + 16), N2 = 3·20·20, N3: per line, 1011101 never
        // matches, N4: 0 % dark is ten steps of 5 % from half.
        var grid = new bool[21, 21];
        Assert.Equal(2 * 21 * 19 + 3 * 400 + 0 + 90, QrCode.Penalty(grid));
    }

    // ---- Helpers -----------------------------------------------------------------------

    private static byte Alpha(int e)
    {
        var v = 1;
        for (var i = 0; i < e; i++) { v <<= 1; if (v >= 256) v ^= 0x11D; }
        return (byte)v;
    }

    /// A minimal reader: format bits from the top-left copy, unmask, walk the zig-zag
    /// over every module that is not a function pattern, de-interleave, check each
    /// block's syndromes, then parse byte mode.
    private static class Reader
    {
        private static readonly (int Ec, int B1, int D1, int B2, int D2)[] M =
        {
            default, (10, 1, 16, 0, 0), (16, 1, 28, 0, 0), (26, 1, 44, 0, 0), (18, 2, 32, 0, 0),
            (24, 2, 43, 0, 0), (16, 4, 27, 0, 0), (18, 4, 31, 0, 0), (22, 2, 38, 2, 39),
            (22, 3, 36, 2, 37), (26, 4, 43, 1, 44),
        };

        public static byte[] Read(QrCode q)
        {
            var n = q.Size;
            var v = (n - 17) / 4;
            var format = 0;
            for (var i = 14; i >= 0; i--) format = (format << 1) | (FormatModule(q, i) ? 1 : 0);
            var match = Enumerable.Range(0, 8).Single(m => QrCode.FormatBits(m) == format);
            Assert.Equal(q.Mask, match);

            var reserved = Reserved(v, n);
            var bits = new List<bool>();
            var upward = true;
            for (var right = n - 1; right > 0; right -= 2)
            {
                if (right == 6) right--;
                for (var k = 0; k < n; k++)
                {
                    var y = upward ? n - 1 - k : k;
                    for (var x = right; x >= right - 1; x--)
                        if (!reserved[y, x]) bits.Add(q[y, x] ^ QrCode.MaskBit(match, y, x));
                }
                upward = !upward;
            }
            var t = M[v];
            var total = (t.B1 * t.D1 + t.B2 * t.D2) + (t.B1 + t.B2) * t.Ec;
            var cw = new byte[total];
            for (var i = 0; i < total * 8; i++) if (bits[i]) cw[i >> 3] |= (byte)(0x80 >> (i & 7));

            var blocks = Enumerable.Range(0, t.B1 + t.B2).Select(b => new List<byte>()).ToList();
            var pos = 0;
            for (var i = 0; i < Math.Max(t.D1, t.D2); i++)
                for (var b = 0; b < blocks.Count; b++)
                    if (i < (b < t.B1 ? t.D1 : t.D2)) blocks[b].Add(cw[pos++]);
            var data = blocks.SelectMany(b => b).ToArray();
            for (var i = 0; i < t.Ec; i++)
                foreach (var b in blocks) b.Add(cw[pos++]);
            foreach (var b in blocks) AssertSyndromesZero(b.ToArray(), t.Ec);

            var reader = new BitReader(data);
            Assert.Equal(0b0100, reader.Take(4));
            var count = reader.Take(v <= 9 ? 8 : 16);
            return Enumerable.Range(0, count).Select(_ => (byte)reader.Take(8)).ToArray();
        }

        private static bool FormatModule(QrCode q, int i) => i switch
        {
            <= 5 => q[i, 8],
            6 => q[7, 8],
            7 => q[8, 8],
            8 => q[8, 7],
            _ => q[8, 14 - i],
        };

        private static bool[,] Reserved(int v, int n)
        {
            var r = new bool[n, n];
            void Box(int y0, int x0, int h, int w)
            {
                for (var y = y0; y < y0 + h; y++)
                    for (var x = x0; x < x0 + w; x++)
                        if (y >= 0 && x >= 0 && y < n && x < n) r[y, x] = true;
            }
            Box(0, 0, 9, 9); Box(0, n - 8, 9, 8); Box(n - 8, 0, 8, 9);
            Box(6, 0, 1, n); Box(0, 6, n, 1);
            if (v >= 2)
            {
                var step = v switch { 2 => 12, 3 => 16, 4 => 20, 5 => 24, 6 => 28, 7 => 16, 8 => 18, 9 => 20, _ => 22 };
                var centers = new List<int> { 6 };
                for (var c = n - 7; c > 6; c -= step) centers.Insert(1, c);
                foreach (var cy in centers)
                    foreach (var cx in centers)
                    {
                        if ((cy == 6 && cx == 6) || (cy == 6 && cx == n - 7) || (cy == n - 7 && cx == 6)) continue;
                        Box(cy - 2, cx - 2, 5, 5);
                    }
            }
            if (v >= 7) { Box(0, n - 11, 6, 3); Box(n - 11, 0, 3, 6); }
            return r;
        }

        private static void AssertSyndromesZero(byte[] block, int ec)
        {
            for (var i = 0; i < ec; i++)
            {
                var root = Alpha(i);
                var s = 0;
                foreach (var b in block) s = Mul((byte)s, root) ^ b;
                Assert.Equal(0, s);
            }
        }

        private static byte Mul(byte a, byte b)
        {
            var r = 0;
            for (int x = a, y = b; y > 0; y >>= 1, x = (x << 1) >= 256 ? (x << 1) ^ 0x11D : x << 1)
                if ((y & 1) != 0) r ^= x;
            return (byte)r;
        }

        private sealed class BitReader(byte[] bytes)
        {
            private int _pos;
            public int Take(int n)
            {
                var v = 0;
                for (var i = 0; i < n; i++, _pos++) v = (v << 1) | ((bytes[_pos >> 3] >> (7 - (_pos & 7))) & 1);
                return v;
            }
        }
    }
}
