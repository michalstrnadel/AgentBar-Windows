using System.Globalization;
using System.Text;

namespace AgentBar.Core.Text;

/// Swift's string semantics, where the port depends on them. Swift counts and cuts
/// strings by **characters** (extended grapheme clusters), so "24 characters" in the
/// protocol is 24 of what a person sees, never 24 UTF-16 code units — a cut there would
/// split an emoji in half. And `CharacterSet.controlCharacters` is Unicode's Cc plus Cf,
/// format characters included, so a zero-width space or a bidi mark goes with a newline.
public static class Chars
{
    /// How many characters (grapheme clusters) `s` holds: Swift's `count`.
    public static int Count(string s)
    {
        if (s.Length == 0) return 0;
        if (IsAscii(s)) return s.Length;
        var n = 0;
        var e = StringInfo.GetTextElementEnumerator(s);
        while (e.MoveNext()) n++;
        return n;
    }

    /// The first `n` characters: Swift's `prefix(n)`.
    public static string Prefix(string s, int n)
    {
        if (n <= 0) return "";
        if (s.Length <= n) return s;
        if (IsAscii(s)) return s[..n];
        var e = StringInfo.GetTextElementEnumerator(s);
        var taken = 0;
        while (e.MoveNext())
        {
            if (taken == n) return s[..e.ElementIndex];
            taken++;
        }
        return s;
    }

    /// `s.count > cap ? prefix(cap) : s`.
    public static string Cap(string s, int cap) => Count(s) > cap ? Prefix(s, cap) : s;

    /// `CharacterSet.controlCharacters`: general categories Cc and Cf.
    public static bool IsControl(Rune r)
    {
        var c = Rune.GetUnicodeCategory(r);
        return c is UnicodeCategory.Control or UnicodeCategory.Format;
    }

    /// `CharacterSet.whitespaces`: Zs plus tab.
    public static bool IsSpaceOrTab(Rune r) =>
        r.Value == '\t' || Rune.GetUnicodeCategory(r) == UnicodeCategory.SpaceSeparator;

    /// `s` with every control and format character removed. A lone surrogate is dropped
    /// too: it is no character at all.
    public static string DropControls(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var r in EnumerateRunesLossy(s))
            if (r is { } rune && !IsControl(rune)) sb.Append(rune.ToString());
        return sb.ToString();
    }

    /// `s` with every control and format character turned into `with`.
    public static string ReplaceControls(string s, string with)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var r in EnumerateRunesLossy(s))
        {
            if (r is not { } rune) { sb.Append(with); continue; }
            sb.Append(IsControl(rune) ? with : rune.ToString());
        }
        return sb.ToString();
    }

    public static bool ContainsControl(string s)
    {
        foreach (var r in EnumerateRunesLossy(s))
            if (r is not { } rune || IsControl(rune)) return true;
        return false;
    }

    /// `trimmingCharacters(in: .whitespacesAndNewlines)`.
    public static string TrimWhitespaceAndNewlines(string s) => s.Trim();

    /// `trimmingCharacters(in: .whitespaces)`: spaces and tabs, not line breaks.
    public static string TrimSpaces(string s)
    {
        int a = 0, b = s.Length;
        while (a < b && (s[a] == '\t' || CharUnicodeInfo.GetUnicodeCategory(s[a]) == UnicodeCategory.SpaceSeparator)) a++;
        while (b > a && (s[b - 1] == '\t' || CharUnicodeInfo.GetUnicodeCategory(s[b - 1]) == UnicodeCategory.SpaceSeparator)) b--;
        return s[a..b];
    }

    /// Runes of `s`, with null for an unpaired surrogate.
    private static IEnumerable<Rune?> EnumerateRunesLossy(string s)
    {
        for (var i = 0; i < s.Length;)
        {
            if (Rune.TryGetRuneAt(s, i, out var r))
            {
                yield return r;
                i += r.Utf16SequenceLength;
            }
            else
            {
                yield return null;
                i++;
            }
        }
    }

    /// ASCII with no carriage return: one character per code unit ("\r\n" is one
    /// character, in Swift and in .NET's text elements alike).
    private static bool IsAscii(string s)
    {
        foreach (var c in s) if (c >= 0x80 || c == '\r') return false;
        return true;
    }
}
