using System.Text;

namespace AgentBar.Core.Extras;

/// A QR code of the ntfy subscribe link, for Settings ▸ Phone (macOS `PhonePage` draws
/// one with Core Image's `CIQRCodeGenerator`). Windows has no QR generator in the box and
/// AgentBar takes no package for one, so this is the small part of ISO/IEC 18004 a link
/// needs: byte mode, error correction level M, versions 1–10 (up to 213 bytes — an ntfy
/// link is well under 100), Reed–Solomon over GF(256), the eight masks scored by the
/// standard penalty rules.
///
/// `Encode` returns the module grid without a quiet zone (`true` is dark); the drawer adds
/// the four-module margin. A text too long for version 10 returns `null`, and the page
/// keeps the link as text, which it always shows anyway.
public sealed class QrCode
{
    public const int MinVersion = 1;
    public const int MaxVersion = 10;

    public int Version { get; }
    public int Size { get; }
    /// The mask actually used, 0–7.
    public int Mask { get; }
    private readonly bool[,] _modules;

    /// `[row, column]`, `true` for a dark module.
    public bool this[int row, int column] => _modules[row, column];

    /// A copy of the grid, `[row, column]`.
    public bool[,] Modules => (bool[,])_modules.Clone();

    private QrCode(int version, int mask, bool[,] modules)
    {
        Version = version;
        Mask = mask;
        Size = modules.GetLength(0);
        _modules = modules;
    }

    // Level M, per version: EC codewords per block, then (blocks, data codewords) for each group.
    private static readonly (int Ec, int B1, int D1, int B2, int D2)[] LevelM =
    {
        default,
        (10, 1, 16, 0, 0),
        (16, 1, 28, 0, 0),
        (26, 1, 44, 0, 0),
        (18, 2, 32, 0, 0),
        (24, 2, 43, 0, 0),
        (16, 4, 27, 0, 0),
        (18, 4, 31, 0, 0),
        (22, 2, 38, 2, 39),
        (22, 3, 36, 2, 37),
        (26, 4, 43, 1, 44),
    };

    private static readonly int[][] AlignmentCenters =
    {
        Array.Empty<int>(), Array.Empty<int>(),
        new[] { 6, 18 }, new[] { 6, 22 }, new[] { 6, 26 }, new[] { 6, 30 }, new[] { 6, 34 },
        new[] { 6, 22, 38 }, new[] { 6, 24, 42 }, new[] { 6, 26, 46 }, new[] { 6, 28, 50 },
    };

    /// Data codewords a version holds at level M.
    public static int DataCodewords(int version)
    {
        var t = LevelM[version];
        return t.B1 * t.D1 + t.B2 * t.D2;
    }

    /// Bytes of payload a version holds in byte mode at level M.
    public static int ByteCapacity(int version)
    {
        var countBits = version <= 9 ? 8 : 16;
        return (DataCodewords(version) * 8 - 4 - countBits) / 8;
    }

    /// The text as UTF-8 in byte mode, at the smallest version that fits. `mask` forces
    /// one of the eight masks (tests); `null` picks the lowest penalty.
    public static QrCode? Encode(string text, int? mask = null) =>
        Encode(Encoding.UTF8.GetBytes(text ?? ""), mask);

    public static QrCode? Encode(byte[] data, int? mask = null, int? version = null)
    {
        if (mask is < 0 or > 7) throw new ArgumentOutOfRangeException(nameof(mask));
        var v = version ?? Enumerable.Range(MinVersion, MaxVersion).FirstOrDefault(n => ByteCapacity(n) >= data.Length);
        if (v < MinVersion || v > MaxVersion || ByteCapacity(v) < data.Length) return null;

        var codewords = Interleave(v, DataBits(v, data));
        var size = v * 4 + 17;
        var modules = new bool[size, size];
        var function = new bool[size, size];
        DrawFunctionPatterns(v, modules, function);
        PlaceCodewords(codewords, modules, function);

        var chosen = mask ?? -1;
        if (chosen < 0)
        {
            var best = int.MaxValue;
            for (var m = 0; m < 8; m++)
            {
                ApplyMask(m, modules, function);
                DrawFormatBits(m, modules, function);
                var score = Penalty(modules);
                if (score < best) { best = score; chosen = m; }
                ApplyMask(m, modules, function); // XOR undoes it
            }
        }
        ApplyMask(chosen, modules, function);
        DrawFormatBits(chosen, modules, function);
        return new QrCode(v, chosen, modules);
    }

    // ---- Data -----------------------------------------------------------------------

    /// Mode, count, payload, terminator, padding: the data codewords of one version.
    internal static byte[] DataBits(int version, byte[] data)
    {
        var capacity = DataCodewords(version);
        var bits = new List<bool>(capacity * 8);
        void Append(int value, int count)
        {
            for (var i = count - 1; i >= 0; i--) bits.Add(((value >> i) & 1) != 0);
        }
        Append(0b0100, 4);
        Append(data.Length, version <= 9 ? 8 : 16);
        foreach (var b in data) Append(b, 8);
        Append(0, Math.Min(4, capacity * 8 - bits.Count));
        Append(0, (8 - bits.Count % 8) % 8);
        for (var pad = 0xEC; bits.Count < capacity * 8; pad ^= 0xEC ^ 0x11) Append(pad, 8);

        var bytes = new byte[capacity];
        for (var i = 0; i < bits.Count; i++)
            if (bits[i]) bytes[i >> 3] |= (byte)(0x80 >> (i & 7));
        return bytes;
    }

    /// Splits the data into blocks, adds each block's EC codewords, and interleaves.
    internal static byte[] Interleave(int version, byte[] data)
    {
        var t = LevelM[version];
        var blocks = new List<byte[]>();
        var offset = 0;
        for (var i = 0; i < t.B1 + t.B2; i++)
        {
            var len = i < t.B1 ? t.D1 : t.D2;
            blocks.Add(data[offset..(offset + len)]);
            offset += len;
        }
        var divisor = ReedSolomon.Generator(t.Ec);
        var ec = blocks.Select(b => ReedSolomon.Remainder(b, divisor)).ToList();

        var result = new List<byte>();
        var longest = blocks.Max(b => b.Length);
        for (var i = 0; i < longest; i++)
            foreach (var b in blocks)
                if (i < b.Length) result.Add(b[i]);
        for (var i = 0; i < t.Ec; i++)
            foreach (var e in ec) result.Add(e[i]);
        return result.ToArray();
    }

    // ---- Function patterns ------------------------------------------------------------

    private static void Set(bool[,] modules, bool[,] function, int row, int col, bool dark)
    {
        modules[row, col] = dark;
        function[row, col] = true;
    }

    private static void DrawFunctionPatterns(int version, bool[,] modules, bool[,] function)
    {
        var size = modules.GetLength(0);
        for (var i = 0; i < size; i++)
        {
            Set(modules, function, 6, i, i % 2 == 0);
            Set(modules, function, i, 6, i % 2 == 0);
        }
        DrawFinder(3, 3, modules, function);
        DrawFinder(3, size - 4, modules, function);
        DrawFinder(size - 4, 3, modules, function);

        var centers = AlignmentCenters[version];
        var last = centers.Length - 1;
        for (var i = 0; i < centers.Length; i++)
            for (var j = 0; j < centers.Length; j++)
            {
                if ((i == 0 && j == 0) || (i == 0 && j == last) || (i == last && j == 0)) continue;
                for (var dy = -2; dy <= 2; dy++)
                    for (var dx = -2; dx <= 2; dx++)
                        Set(modules, function, centers[i] + dy, centers[j] + dx,
                            Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
            }

        // Reserve the format areas (drawn for real once the mask is known) and the dark module.
        DrawFormatBits(0, modules, function);
        DrawVersion(version, modules, function);
    }

    private static void DrawFinder(int cy, int cx, bool[,] modules, bool[,] function)
    {
        var size = modules.GetLength(0);
        for (var dy = -4; dy <= 4; dy++)
            for (var dx = -4; dx <= 4; dx++)
            {
                int y = cy + dy, x = cx + dx;
                if (y < 0 || y >= size || x < 0 || x >= size) continue;
                var d = Math.Max(Math.Abs(dx), Math.Abs(dy));
                Set(modules, function, y, x, d != 2 && d != 4);
            }
    }

    /// The 15 format bits for level M and a mask, BCH-coded and XOR-masked.
    internal static int FormatBits(int mask)
    {
        var data = (0b00 << 3) | mask; // level M is 00
        var rem = data;
        for (var i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        return ((data << 10) | rem) ^ 0x5412;
    }

    /// The 18 version bits (versions 7 and up), BCH-coded.
    internal static int VersionBits(int version)
    {
        var rem = version;
        for (var i = 0; i < 12; i++) rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
        return (version << 12) | rem;
    }

    private static void DrawFormatBits(int mask, bool[,] modules, bool[,] function)
    {
        var size = modules.GetLength(0);
        var bits = FormatBits(mask);
        bool Bit(int i) => ((bits >> i) & 1) != 0;

        for (var i = 0; i <= 5; i++) Set(modules, function, i, 8, Bit(i));
        Set(modules, function, 7, 8, Bit(6));
        Set(modules, function, 8, 8, Bit(7));
        Set(modules, function, 8, 7, Bit(8));
        for (var i = 9; i < 15; i++) Set(modules, function, 8, 14 - i, Bit(i));

        for (var i = 0; i < 8; i++) Set(modules, function, 8, size - 1 - i, Bit(i));
        for (var i = 8; i < 15; i++) Set(modules, function, size - 15 + i, 8, Bit(i));
        Set(modules, function, size - 8, 8, true); // the dark module
    }

    private static void DrawVersion(int version, bool[,] modules, bool[,] function)
    {
        if (version < 7) return;
        var size = modules.GetLength(0);
        var bits = VersionBits(version);
        for (var i = 0; i < 18; i++)
        {
            var dark = ((bits >> i) & 1) != 0;
            int a = size - 11 + i % 3, b = i / 3;
            Set(modules, function, b, a, dark);
            Set(modules, function, a, b, dark);
        }
    }

    // ---- Placement and masks ------------------------------------------------------------

    private static void PlaceCodewords(byte[] codewords, bool[,] modules, bool[,] function)
    {
        var size = modules.GetLength(0);
        var i = 0;
        var total = codewords.Length * 8;
        for (var right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5; // skip the vertical timing column
            for (var vert = 0; vert < size; vert++)
                for (var j = 0; j < 2; j++)
                {
                    var x = right - j;
                    var upward = ((right + 1) & 2) == 0;
                    var y = upward ? size - 1 - vert : vert;
                    if (function[y, x]) continue;
                    // Remainder bits past the last codeword stay light.
                    modules[y, x] = i < total && ((codewords[i >> 3] >> (7 - (i & 7))) & 1) != 0;
                    i++;
                }
        }
    }

    internal static bool MaskBit(int mask, int row, int col) => mask switch
    {
        0 => (row + col) % 2 == 0,
        1 => row % 2 == 0,
        2 => col % 3 == 0,
        3 => (row + col) % 3 == 0,
        4 => (row / 2 + col / 3) % 2 == 0,
        5 => row * col % 2 + row * col % 3 == 0,
        6 => (row * col % 2 + row * col % 3) % 2 == 0,
        7 => ((row + col) % 2 + row * col % 3) % 2 == 0,
        _ => throw new ArgumentOutOfRangeException(nameof(mask)),
    };

    private static void ApplyMask(int mask, bool[,] modules, bool[,] function)
    {
        var size = modules.GetLength(0);
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
                if (!function[y, x] && MaskBit(mask, y, x)) modules[y, x] = !modules[y, x];
    }

    /// The four penalty rules of ISO/IEC 18004 §7.8.3: runs of five or more (N1 = 3),
    /// 2×2 blocks (N2 = 3), finder-like 1:1:3:1:1 runs with four light modules on a side
    /// (N3 = 40), and the dark share away from 50 % (N4 = 10 per 5 %).
    internal static int Penalty(bool[,] m)
    {
        var size = m.GetLength(0);
        var score = 0;

        for (var pass = 0; pass < 2; pass++)
            for (var a = 0; a < size; a++)
            {
                var run = 1;
                for (var b = 1; b < size; b++)
                {
                    bool prev = pass == 0 ? m[a, b - 1] : m[b - 1, a];
                    bool cur = pass == 0 ? m[a, b] : m[b, a];
                    if (cur == prev) run++;
                    else { if (run >= 5) score += 3 + run - 5; run = 1; }
                }
                if (run >= 5) score += 3 + run - 5;
            }

        for (var y = 0; y < size - 1; y++)
            for (var x = 0; x < size - 1; x++)
                if (m[y, x] == m[y, x + 1] && m[y, x] == m[y + 1, x] && m[y, x] == m[y + 1, x + 1])
                    score += 3;

        // 1011101 with 0000 before or after, outside the symbol counting as light.
        bool[] pattern = { true, false, true, true, true, false, true };
        for (var pass = 0; pass < 2; pass++)
            for (var a = 0; a < size; a++)
                for (var b = 0; b + 7 <= size; b++)
                {
                    bool At(int k) => k >= 0 && k < size && (pass == 0 ? m[a, k] : m[k, a]);
                    var match = true;
                    for (var k = 0; k < 7 && match; k++) match = At(b + k) == pattern[k];
                    if (!match) continue;
                    bool LightRun(int from) => !At(from) && !At(from + 1) && !At(from + 2) && !At(from + 3);
                    if (LightRun(b - 4)) score += 40;
                    if (LightRun(b + 7)) score += 40;
                }

        var dark = 0;
        foreach (var d in m) if (d) dark++;
        var total = size * size;
        var k5 = (Math.Abs(dark * 20 - total * 10) + total - 1) / total - 1;
        score += Math.Max(0, k5) * 10;
        return score;
    }

    /// Reed–Solomon over GF(256) with the QR polynomial x⁸ + x⁴ + x³ + x² + 1.
    internal static class ReedSolomon
    {
        internal static byte Multiply(byte x, byte y)
        {
            var z = 0;
            for (var i = 7; i >= 0; i--)
            {
                z = (z << 1) ^ ((z >> 7) * 0x11D);
                z ^= ((y >> i) & 1) * x;
            }
            return (byte)z;
        }

        /// The generator polynomial of the given degree, highest coefficient (1) left out.
        internal static byte[] Generator(int degree)
        {
            var result = new byte[degree];
            result[degree - 1] = 1;
            byte root = 1;
            for (var i = 0; i < degree; i++)
            {
                for (var j = 0; j < degree; j++)
                {
                    result[j] = Multiply(result[j], root);
                    if (j + 1 < degree) result[j] ^= result[j + 1];
                }
                root = Multiply(root, 0x02);
            }
            return result;
        }

        internal static byte[] Remainder(byte[] data, byte[] divisor)
        {
            var result = new byte[divisor.Length];
            foreach (var b in data)
            {
                var factor = (byte)(b ^ result[0]);
                Array.Copy(result, 1, result, 0, result.Length - 1);
                result[^1] = 0;
                for (var i = 0; i < result.Length; i++) result[i] ^= Multiply(divisor[i], factor);
            }
            return result;
        }
    }
}
