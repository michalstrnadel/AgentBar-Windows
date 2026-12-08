using System.Text.Json;
using System.Text.Json.Nodes;
using AgentBar.Core.Home;

namespace AgentBar.Core.Settings;

/// The Claude Code mod's band (`Scripts/mods/claude`): one line inside Claude Code while
/// **another** session waits on you. Off unless the person turns it on, and the switch is
/// a file the mod reads (`mods/config.json`), not a preference of the app's — the mod
/// runs inside Claude Code and cannot see settings.json. A running session picks it up
/// within half a minute, a new one at once.
public static class ModBandPrefs
{
    public static string FilePath(string? root = null) => Path.Combine(root ?? AgentBarHome.Root(), "mods", "config.json");

    /// Exactly a JSON `true`, as the mod's `cfg.band === true` reads it: a `1` or `"true"`
    /// would be read as on here and off there, and the two sides would disagree.
    public static bool IsOn(string? root = null)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(FilePath(root)));
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("band", out var b) && b.ValueKind == JsonValueKind.True;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    /// Atomic, like every other file AgentBar writes for a reader it does not own. A file
    /// that does not parse is replaced rather than left to keep the band in a state
    /// nobody can see from here. Throws when it cannot be written; the switch goes back.
    public static void Set(bool on, string? root = null)
    {
        var target = FilePath(root);
        JsonObject o;
        try { o = JsonNode.Parse(File.ReadAllText(target)) as JsonObject ?? new JsonObject(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { o = new JsonObject(); }
        o["band"] = on;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var sorted = new JsonObject();
        foreach (var kv in o.OrderBy(k => k.Key, StringComparer.Ordinal)) sorted[kv.Key] = kv.Value?.DeepClone();
        var tmp = target + ".tmp";
        File.WriteAllText(tmp, sorted.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, target, overwrite: true);
    }
}
