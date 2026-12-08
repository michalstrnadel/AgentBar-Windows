using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using AgentBar.Core.Wiring;

namespace AgentBar.Core.Tests.Wiring;

/// A temporary directory that stands in for `%USERPROFILE%`, never the real one.
internal sealed class TempHome : IDisposable
{
    public string Path { get; }

    public TempHome(string prefix = "agentbar-wire")
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
    }

    public string Log => At(".agentbar/config-changes.json");

    public string At(string rel) => System.IO.Path.Combine(Path, rel.Replace('/', System.IO.Path.DirectorySeparatorChar));

    public void Dir(string rel) => Directory.CreateDirectory(At(rel));

    public void Put(string rel, string text)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(At(rel))!);
        File.WriteAllBytes(At(rel), Encoding.UTF8.GetBytes(text));
    }

    public string? Read(string rel) => File.Exists(At(rel)) ? Encoding.UTF8.GetString(File.ReadAllBytes(At(rel))) : null;

    public bool Exists(string rel) => File.Exists(At(rel)) || Directory.Exists(At(rel));

    public List<ConfigBackup.Record> Records() => ConfigBackup.Recent(Log);

    /// An empty environment, always: the runner's own CLAUDE_CONFIG_DIR or
    /// COPILOT_HOME must never reach a pass, or a test would write into the person's
    /// real settings.
    public HookInstaller.Context Ctx(IEnumerable<string>? off = null, IEnumerable<string>? enabled = null,
                                     string? node = "/opt/homebrew/bin/node", string? claudeVersion = null,
                                     char? pluginDirSeparator = null) => new()
    {
        Home = Path,
        Environment = WiringEnvironment.EmptyEnvironment,
        Node = node,
        Log = Log,
        Disabled = (off ?? Array.Empty<string>()).ToHashSet(),
        Enabled = (enabled ?? Array.Empty<string>()).ToHashSet(),
        ClaudeVersion = claudeVersion,
        // The platform's, as in the app: on Windows a drive letter would split on ':'.
        PluginDirSeparator = pluginDirSeparator ?? System.IO.Path.PathSeparator,
    };

    /// The installer's own serializer, so "the file as it was" means the same bytes.
    public static string Json(JsonObject o) => JsonText.Serialize(o);

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch { /* best effort */ }
    }
}

internal static class Fixtures
{
    /// `tests/AgentBar.Core.Tests/Fixtures`, found from this source file the way the
    /// macOS suite finds its own through `#filePath` — no copy into the build output.
    public static string Dir([CallerFilePath] string self = "") =>
        System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(self)!)!, "Fixtures");

    public static JsonObject Load(string name) =>
        JsonNode.Parse(File.ReadAllText(System.IO.Path.Combine(Dir(), name, "cases.json")))!.AsObject();

    public static IEnumerable<JsonObject> Cases(JsonObject fixture) =>
        (fixture["cases"] as JsonArray ?? new JsonArray()).OfType<JsonObject>();

    /// `$FEFF` is a U+FEFF that has to reach the file as it is (the CLI half fills it
    /// the same way).
    public static string Raw(string text) => text.Replace("$FEFF", "\uFEFF");

    public static string? Str(JsonNode? n) => JsonText.Str(n);
}
