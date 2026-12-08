using System.Runtime.CompilerServices;
using System.Text.Json;
using AgentBar.Core.Sessions;
using AgentBar.Core.Watching;

namespace AgentBar.Core.Tests;

/// A directory of its own per test, removed afterwards: tests run in parallel, and none
/// of them may ever touch the real `.agentbar`.
public sealed class TempDir : IDisposable
{
    public string Path { get; }

    public TempDir(string prefix = "agentbar-test")
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
    }

    public string Sub(string relative)
    {
        var p = System.IO.Path.Combine(Path, relative);
        Directory.CreateDirectory(p);
        return p;
    }

    public string File(string relative, string text)
    {
        var p = System.IO.Path.Combine(Path, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p)!);
        System.IO.File.WriteAllText(p, text);
        return p;
    }

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// A liveness probe with a fixed answer: every pid alive, or only the listed ones.
public sealed class FixedProbe : IProcessProbe
{
    private readonly Func<int, bool> _alive;
    public FixedProbe(Func<int, bool> alive) => _alive = alive;
    public static readonly FixedProbe AllAlive = new(_ => true);
    public bool IsAlive(int pid) => pid > 0 && _alive(pid);
}

public static class T
{
    public static double Now => Session.UnixNow();

    /// `o` as JSON text.
    public static string Json(object o) => JsonSerializer.Serialize(o);

    /// Writes `o` as `<dir>/<name>` and returns the path.
    public static string WriteJson(string dir, string name, object o)
    {
        Directory.CreateDirectory(dir);
        var p = System.IO.Path.Combine(dir, name);
        System.IO.File.WriteAllText(p, Json(o));
        return p;
    }

    /// A row object read back through the real decoder.
    public static Session Row(object o, string id = "s")
    {
        using var doc = JsonDocument.Parse(Json(o));
        return Session.FromJson(id, doc.RootElement);
    }

    public static Session RowText(string text, string id = "s")
    {
        using var doc = JsonDocument.Parse(text);
        return Session.FromJson(id, doc.RootElement);
    }

    public static JsonElement El(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    public static JsonElement El(object o) => El(Json(o));

    /// The Windows repository's root, found from this file.
    public static string RepoRoot([CallerFilePath] string file = "") =>
        System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(file)!, "..", ".."));

    /// `tests/AgentBar.Core.Tests/Fixtures/<name>/cases.json`.
    public static JsonElement Fixture(string name, [CallerFilePath] string file = "") =>
        El(System.IO.File.ReadAllText(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(file)!, "Fixtures", name, "cases.json")));
}
