using System.IO;
using System.Text.Json;

namespace AgentBar.Core.Json;

/// The macOS app reads every file in the protocol with `JSONSerialization` and Swift's
/// `as?` casts. Those casts have rules of their own — a JSON `true` is an `NSNumber`,
/// `1.5 as? Int` is nil, `0 as? Bool` is false — and every row a stranger can write
/// is decoded through them. These helpers reproduce the casts over `JsonElement`, so a
/// row means the same thing to both frontends. Each is named after the cast it stands for.
public static class JsonRead
{
    /// Parses `bytes` as one JSON document, or null. A UTF-8 byte-order mark in front is
    /// skipped: Windows editors and PowerShell's `Out-File` write one, and
    /// `JSONSerialization` reads past it too.
    public static JsonDocument? Parse(ReadOnlyMemory<byte> bytes)
    {
        var span = bytes.Span;
        if (span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF) bytes = bytes[3..];
        try { return JsonDocument.Parse(bytes); }
        catch (JsonException) { return null; }
        catch (ArgumentException) { return null; }
    }

    /// The file's JSON, or null when it cannot be read or parsed.
    public static JsonDocument? ParseFile(string path)
    {
        try { return Parse(ReadShared(path)); }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// The whole file, opened so a writer may rename over it meanwhile. Hooks write a
    /// row by renaming a temp file over it; on Windows `File.ReadAllBytes` shares only
    /// Read, and a rename that landed while the poll read the row failed, left a
    /// `.tmp` behind and lost the update (a turn that never showed as thinking).
    public static byte[] ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var ms = new MemoryStream(fs.CanSeek ? (int)Math.Min(fs.Length, int.MaxValue) : 0);
        fs.CopyTo(ms);
        return ms.ToArray();
    }

    /// `o[key]`, or null when `o` is not an object or has no such key.
    public static JsonElement? Get(JsonElement o, string key) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(key, out var v) ? v : null;

    /// `x as? String`.
    public static string? AsString(JsonElement? e) =>
        e is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    public static string Str(JsonElement o, string key, string fallback = "") =>
        AsString(Get(o, key)) ?? fallback;

    /// `x as? NSNumber`: any number, and a boolean too (as 1 or 0) — JSONSerialization
    /// hands both over as NSNumber. Infinite or unrepresentable values are null.
    public static double? AsNSNumber(JsonElement? e)
    {
        if (e is not { } v) return null;
        switch (v.ValueKind)
        {
            case JsonValueKind.Number:
                return v.TryGetDouble(out var d) && double.IsFinite(d) ? d : null;
            case JsonValueKind.True: return 1;
            case JsonValueKind.False: return 0;
            default: return null;
        }
    }

    /// A number that is not a boolean: `NSNumber` with `CFBooleanGetTypeID` excluded.
    public static double? AsNumberNotBool(JsonElement? e) =>
        e is { ValueKind: JsonValueKind.Number } v && v.TryGetDouble(out var d) && double.IsFinite(d) ? d : null;

    /// `x as? Int`: a whole number (or a boolean, which bridges to 1 or 0). `1.5`, a
    /// string, and anything past 64 bits are nil.
    public static long? AsInt(JsonElement? e)
    {
        if (e is not { } v) return null;
        switch (v.ValueKind)
        {
            case JsonValueKind.Number:
                if (v.TryGetInt64(out var n)) return n;
                if (v.TryGetDouble(out var d) && double.IsFinite(d) && d == Math.Floor(d)
                    && d >= long.MinValue && d < 9.2e18) return (long)d;
                return null;
            case JsonValueKind.True: return 1;
            case JsonValueKind.False: return 0;
            default: return null;
        }
    }

    /// `(x as? NSNumber)?.intValue`: any number, truncated toward zero and clamped into
    /// Int's range rather than trapping.
    public static long? NSNumberIntValue(JsonElement? e)
    {
        if (AsNSNumber(e) is not { } d) return null;
        if (d >= 9.2e18) return long.MaxValue;
        if (d <= -9.2e18) return long.MinValue;
        return (long)Math.Truncate(d);
    }

    /// `x as? Bool`: a JSON boolean, or a number that is exactly 0 or 1.
    public static bool? AsBool(JsonElement? e)
    {
        if (e is not { } v) return null;
        switch (v.ValueKind)
        {
            case JsonValueKind.True: return true;
            case JsonValueKind.False: return false;
            case JsonValueKind.Number when v.TryGetDouble(out var d):
                return d == 0 ? false : d == 1 ? true : null;
            default: return null;
        }
    }

    /// Only a JSON `true` (ModReport's `bool`: an NSNumber that is a CFBoolean).
    public static bool IsTrue(JsonElement? e) => e is { ValueKind: JsonValueKind.True };

    public static bool IsObject(JsonElement? e) => e is { ValueKind: JsonValueKind.Object };
    public static bool IsArray(JsonElement? e) => e is { ValueKind: JsonValueKind.Array };

    /// `x as? [Any]`, as a list of elements (empty when not an array).
    public static List<JsonElement> Array(JsonElement? e)
    {
        var list = new List<JsonElement>();
        if (e is { ValueKind: JsonValueKind.Array } v)
            foreach (var item in v.EnumerateArray()) list.Add(item);
        return list;
    }

    /// `x as? [[String: Any]]`: nil unless every element is an object — Swift's cast of
    /// a heterogeneous array fails whole.
    public static List<JsonElement>? ObjectArray(JsonElement? e)
    {
        if (e is not { ValueKind: JsonValueKind.Array } v) return null;
        var list = new List<JsonElement>();
        foreach (var item in v.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) return null;
            list.Add(item);
        }
        return list;
    }

    /// `x as? [String]`: nil unless every element is a string.
    public static List<string>? StringArray(JsonElement? e)
    {
        if (e is not { ValueKind: JsonValueKind.Array } v) return null;
        var list = new List<string>();
        foreach (var item in v.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String) return null;
            list.Add(item.GetString() ?? "");
        }
        return list;
    }

    /// The last `n` items (Swift's `suffix`).
    public static List<T> Suffix<T>(IReadOnlyList<T> list, int n) =>
        list.Count <= n ? list.ToList() : list.Skip(list.Count - n).ToList();
}
