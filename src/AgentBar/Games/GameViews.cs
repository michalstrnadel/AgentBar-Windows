using System;
using System.IO;
using System.Text.Json.Nodes;
using AgentBar.Core.Games;
using AgentBar.Stores;

namespace AgentBar.Games;

/// `GameChoice.make` on macOS: the view a break opens into. Every one is the
/// island's size (`GameChoices.Size`) and an `IIslandGame`.
public static class GameViews
{
    public static IslandGameView Make(GameChoice choice, IPrefsStore? prefs = null) => choice switch
    {
        GameChoice.SpaceBugs => new BreakGameView(prefs ?? GamePrefs.Shared),
        GameChoice.BugHunt => new HuntGameView(prefs ?? GamePrefs.Shared),
        _ => new OfficeView(),
    };
}

/// The games' few preferences (high scores, the last game played, the mascot's
/// personality switch), kept in ~/.agentbar/games.json — UserDefaults' job on
/// macOS. Best effort, like Settings: a file that will not read is an empty one,
/// and a write that fails leaves the score unrecorded rather than crashing a game.
public sealed class GamePrefs : IPrefsStore
{
    public static GamePrefs Shared { get; } = new(Path.Combine(Paths.Root, "games.json"));

    private readonly string _path;
    private readonly object _lock = new();

    public GamePrefs(string path) { _path = path; }

    private JsonObject Read()
    {
        try { return JsonNode.Parse(File.ReadAllText(_path)) as JsonObject ?? new JsonObject(); }
        catch { return new JsonObject(); }
    }

    private void Write(string key, JsonNode value)
    {
        lock (_lock)
        {
            var root = Read();
            root[key] = value;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                var tmp = _path + ".tmp";
                File.WriteAllText(tmp, root.ToJsonString());
                File.Move(tmp, _path, overwrite: true);
            }
            catch { /* best effort */ }
        }
    }

    private T? Get<T>(string key) where T : struct
    {
        lock (_lock)
            return Read()[key] is JsonValue v && v.TryGetValue(out T t) ? t : null;
    }

    public int? GetInt(string key) => Get<int>(key);
    public void SetInt(string key, int value) => Write(key, JsonValue.Create(value));
    public bool? GetBool(string key) => Get<bool>(key);
    public void SetBool(string key, bool value) => Write(key, JsonValue.Create(value));

    public string? GetString(string key)
    {
        lock (_lock)
            return Read()[key] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
    }

    public void SetString(string key, string value) => Write(key, JsonValue.Create(value)!);
}
