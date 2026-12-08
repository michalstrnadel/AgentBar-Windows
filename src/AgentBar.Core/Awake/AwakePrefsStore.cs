using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentBar.Core.Awake;

/// Where Keep Awake keeps its files: `%USERPROFILE%\.agentbar`, or `AGENTBAR_HOME` when
/// that is a fully qualified path (a relative one would land wherever the app happened
/// to start). A local stand-in for the shared home resolver another unit owns; it
/// follows the same rule, so the two always agree.
public static class AwakeHome
{
    public static string Root()
    {
        var env = Environment.GetEnvironmentVariable("AGENTBAR_HOME");
        if (!string.IsNullOrEmpty(env) && Path.IsPathFullyQualified(env)) return env;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".agentbar");
    }

    public static string File(string name) => Path.Combine(Root(), name);
}

/// A small key-value file in place of macOS's `UserDefaults`: one JSON object, read once,
/// written whole and atomically on every change. Its own file (`keep-awake.json`), not
/// the app's `settings.json`: two writers rewriting one file from their own in-memory
/// copies would undo each other's changes.
///
/// Best effort like the defaults it replaces: a missing or unreadable file reads as
/// empty, and a failed write is dropped rather than thrown into a click handler.
public sealed class AwakePrefsStore
{
    private static readonly Lazy<AwakePrefsStore> standard = new(() => new AwakePrefsStore(AwakeHome.File("keep-awake.json")));
    public static AwakePrefsStore Standard => standard.Value;

    private readonly object gate = new();
    private JsonObject? data;
    public string FilePath { get; }

    public AwakePrefsStore(string filePath) => FilePath = filePath;

    private JsonObject Data()
    {
        if (data is not null) return data;
        try
        {
            data = JsonNode.Parse(System.IO.File.ReadAllText(FilePath)) as JsonObject;
        }
        catch
        {
            data = null;
        }
        return data ??= new JsonObject();
    }

    public bool Has(string key)
    {
        lock (gate) return Data()[key] is not null;
    }

    public bool? Bool(string key)
    {
        lock (gate) return Data()[key] is JsonValue v && v.TryGetValue(out bool b) ? b : null;
    }

    public int? Int(string key)
    {
        lock (gate)
        {
            if (Data()[key] is not JsonValue v) return null;
            if (v.TryGetValue(out int i)) return i;
            if (v.TryGetValue(out double d) && d >= int.MinValue && d <= int.MaxValue && d == Math.Floor(d)) return (int)d;
            return null;
        }
    }

    public double? Double(string key)
    {
        lock (gate) return Data()[key] is JsonValue v && v.TryGetValue(out double d) && double.IsFinite(d) ? d : null;
    }

    public string? String(string key)
    {
        lock (gate) return Data()[key] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
    }

    public IReadOnlyList<string>? Strings(string key)
    {
        lock (gate)
        {
            if (Data()[key] is not JsonArray a) return null;
            var list = new List<string>();
            foreach (var n in a)
                if (n is JsonValue v && v.TryGetValue(out string? s) && s is not null) list.Add(s);
            return list;
        }
    }

    public void Set(string key, bool value) => Put(key, JsonValue.Create(value));
    public void Set(string key, int value) => Put(key, JsonValue.Create(value));
    public void Set(string key, double value) => Put(key, JsonValue.Create(value));
    public void Set(string key, string value) => Put(key, JsonValue.Create(value));
    public void Set(string key, IEnumerable<string> values) => Put(key, new JsonArray(values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray()));
    public void Set(string key, JsonObject value) => Put(key, value);

    public JsonObject? Object(string key)
    {
        lock (gate) return Data()[key] as JsonObject;
    }

    public void Remove(string key)
    {
        lock (gate)
        {
            if (Data().Remove(key)) Save();
        }
    }

    private void Put(string key, JsonNode? value)
    {
        lock (gate)
        {
            Data()[key] = value;
            Save();
        }
    }

    private void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = FilePath + ".tmp-" + Environment.ProcessId;
            System.IO.File.WriteAllText(tmp, Data().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            System.IO.File.Move(tmp, FilePath, overwrite: true);
        }
        catch
        {
            // Best effort: the value stays in memory for this run.
        }
    }
}
