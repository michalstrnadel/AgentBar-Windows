namespace AgentBar.Core.Games;

/// The few small preferences the games and the mascot keep (high scores, the last
/// game played, whether the mascot's personality is on). On macOS these lived in
/// UserDefaults; here the host passes a store in, so Core never touches a file or
/// the registry, and a test passes a `MemoryPrefs`. Missing keys read as absent.
public interface IPrefsStore
{
    int? GetInt(string key);
    void SetInt(string key, int value);
    string? GetString(string key);
    void SetString(string key, string value);
    bool? GetBool(string key);
    void SetBool(string key, bool value);
}

/// An in-memory store: tests, offscreen renders, and the fallback when no store
/// was given.
public sealed class MemoryPrefs : IPrefsStore
{
    private readonly Dictionary<string, object> _values = new();

    public int? GetInt(string key) => _values.TryGetValue(key, out var v) && v is int i ? i : null;
    public void SetInt(string key, int value) => _values[key] = value;
    public string? GetString(string key) => _values.TryGetValue(key, out var v) ? v as string : null;
    public void SetString(string key, string value) => _values[key] = value;
    public bool? GetBool(string key) => _values.TryGetValue(key, out var v) && v is bool b ? b : null;
    public void SetBool(string key, bool value) => _values[key] = value;
    public IReadOnlyCollection<string> Keys => _values.Keys;
}
