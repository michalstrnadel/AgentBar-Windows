using System.Text.Json;

namespace AgentBar.Core.Json;

/// What a lenient reader lets through that JSON — and the CLI's `JSON.parse` — does
/// not. Two files are read by both halves and must be read the same way by both:
/// `rules.json`, where a disagreement is a rule one half applies and the other lists as
/// void, and the agents' JSON settings, where it is a file one half rewrites and the
/// other refuses to touch. Run on bytes that already parsed. `Scripts/cli/agentbar`
/// holds the other half; `Tests/Fixtures/` holds both to it.
///
/// (`System.Text.Json` refuses a trailing comma by default, where macOS's
/// `JSONSerialization` accepts one; the check stays so a reader configured to allow
/// them, or the bytes of a file about to be rewritten, can still be asked.)
public static class StrictJSON
{
    private const byte Quote = (byte)'"';

    /// A `,` with nothing after it but `}` or `]`. `{"v":1,}` is not JSON, and the CLI
    /// does not read it.
    public static bool HasTrailingComma(ReadOnlySpan<byte> b)
    {
        byte lastSignificant = 0;
        var i = 0;
        while (i < b.Length)
        {
            var c = b[i];
            if (c == Quote)
            {
                i = EndOfString(b, i) + 1;
                lastSignificant = Quote;
                continue;
            }
            if ((c == (byte)'}' || c == (byte)']') && lastSignificant == (byte)',') return true;
            if (c is not (0x20 or 0x09 or 0x0A or 0x0D)) lastSignificant = c;
            i++;
        }
        return false;
    }

    /// The first key any object repeats, or null. Keys are compared decoded, so `"a"`
    /// and `"a"` are one key, and so are two that differ only by a leading U+FEFF
    /// (which `JSONSerialization` drops). Readers disagree about which of two equal keys
    /// wins (the macOS app keeps the first, `JSON.parse` the last), so a file that has
    /// any is a file nobody can say the meaning of.
    public static string? RepeatedKey(ReadOnlySpan<byte> b)
    {
        var stack = new List<(HashSet<string> Keys, bool IsObject, bool WantKey)>();
        var i = 0;
        while (i < b.Length)
        {
            switch (b[i])
            {
                case Quote:
                    var j = EndOfString(b, i);
                    if (stack.Count > 0 && stack[^1] is { IsObject: true, WantKey: true } top && j < b.Length)
                    {
                        var key = Decode(b.Slice(i, j - i + 1));
                        if (!top.Keys.Add(key)) return key;
                        stack[^1] = (top.Keys, true, false);
                    }
                    i = j + 1;
                    continue;
                case (byte)'{': stack.Add((new HashSet<string>(StringComparer.Ordinal), true, true)); break;
                case (byte)'[': stack.Add((new HashSet<string>(StringComparer.Ordinal), false, false)); break;
                case (byte)'}' or (byte)']': if (stack.Count > 0) stack.RemoveAt(stack.Count - 1); break;
                case (byte)',':
                    if (stack.Count > 0 && stack[^1].IsObject) stack[^1] = (stack[^1].Keys, true, true);
                    break;
            }
            i++;
        }
        return null;
    }

    private static string Decode(ReadOnlySpan<byte> token)
    {
        try
        {
            var s = JsonSerializer.Deserialize<string>(token) ?? "";
            return s.StartsWith('﻿') ? s[1..] : s;
        }
        catch (JsonException) { return ""; }
    }

    /// The index of the quote that closes the string opened at `start`.
    private static int EndOfString(ReadOnlySpan<byte> b, int start)
    {
        var j = start + 1;
        while (j < b.Length && b[j] != Quote) j += b[j] == (byte)'\\' ? 2 : 1;
        return j;
    }
}
