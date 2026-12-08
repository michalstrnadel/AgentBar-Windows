using System.Text;
using System.Text.Json.Nodes;
using AgentBar.Core.Wiring;
using E = AgentBar.Core.Wiring.PluginInventory.Event;

namespace AgentBar.Core.Tests.Wiring;

/// What Settings ▸ Agents says about the plugins that could answer a prompt before
/// AgentBar sees one. The fixtures under `Fixtures/plugin-inventory/` are copies of
/// three real mods (blast-radius, token-weather, replay-theater: their `hooks.json`,
/// the `on(…)` lines of their source) and of a classic plugin's `hooks.json` (Warp's),
/// plus what `claude plugin validate --json` printed for each mod, paths replaced by
/// `/fixture/…`. The view's assertions (badges, "also loaded") stay with the view.
public class PluginInventoryTests
{
    private static string Root => Path.Combine(Fixtures.Dir(), "plugin-inventory");

    private static byte[] ValidateOutput(string name) =>
        File.ReadAllBytes(Path.Combine(Root, "validate", name + ".json"));

    // MARK: - Parsing `claude plugin validate --json`

    [Fact]
    public void ValidateNotesBecomeEventsWithTheirFilters()
    {
        var events = PluginInventory.ParseValidate(ValidateOutput("blast-radius"));
        Assert.NotNull(events);
        Assert.Equal(new[] { new E("tool.call", "tool", "Bash"), new E("ui.render", "component", "Pane"),
                             new E("ui.render", "component", "AbovePrompt") }, events);
        var replay = PluginInventory.ParseValidate(ValidateOutput("replay-theater"));
        Assert.NotNull(replay);
        Assert.Contains(new E("command.run", "command", "replay"), replay);
        Assert.Contains(new E("tool.call"), replay);
        Assert.Equal(8, replay!.Count);
    }

    [Fact]
    public void OutputOfAnotherShapeIsNoAnswerRatherThanNoHooks()
    {
        Assert.Null(PluginInventory.ParseValidate(Encoding.UTF8.GetBytes("not json")));
        Assert.Null(PluginInventory.ParseValidate(Encoding.UTF8.GetBytes("{\"contents\":[]}")));
    }

    // MARK: - The fallback: the module source

    [Theory]
    [InlineData("blast-radius")]
    [InlineData("token-weather")]
    [InlineData("replay-theater")]
    public void TheSourceScanFindsTheSameHooksValidateDoes(string name)
    {
        var text = File.ReadAllText(Path.Combine(Root, "plugins", name, "hooks", name + ".mjs"));
        var scanned = PluginInventory.ScanSource(text).ToHashSet();
        var validated = PluginInventory.ParseValidate(ValidateOutput(name))!.ToHashSet();
        Assert.True(scanned.SetEquals(validated), name);
    }

    // MARK: - Classification

    [Fact]
    public void OnlyHooksThatRunBeforeAToolCanAnswer()
    {
        var mod = PluginInventory.Kind.Mod;
        var hooks = PluginInventory.Kind.Hooks;
        Assert.True(PluginInventory.CanAnswer(mod, new[] { new E("tool.call", "tool", "Bash") }));
        Assert.True(PluginInventory.CanAnswer(mod, new[] { new E("tool.check") }));
        Assert.True(PluginInventory.CanAnswer(mod, new[] { new E("classic.PreToolUse") }));
        Assert.True(PluginInventory.CanAnswer(mod, new[] { new E("classic.PermissionRequest") }));
        Assert.False(PluginInventory.CanAnswer(mod, new[] { new E("ui.render"), new E("turn.complete") }));
        Assert.True(PluginInventory.CanAnswer(hooks, new[] { new E("PermissionRequest") }));
        Assert.True(PluginInventory.CanAnswer(hooks, new[] { new E("PreToolUse", "matcher", "Bash") }));
        Assert.False(PluginInventory.CanAnswer(hooks, new[] { new E("PostToolUse"), new E("Stop") }));
        Assert.False(PluginInventory.CanAnswer(PluginInventory.Kind.Other, Array.Empty<E>()));
    }

    [Fact]
    public void TheSentencesSayWhatItCanDoToYou()
    {
        var mod = PluginInventory.Kind.Mod;
        Assert.Equal(new[] { "can hold or refuse Bash commands before they run" },
                     PluginInventory.AnsweringPhrases(mod, new[] { new E("tool.call", "tool", "Bash") }));
        Assert.Equal(new[] { "can hold or refuse any tool call before it runs" },
                     PluginInventory.AnsweringPhrases(mod, new[] { new E("tool.call") }));
        Assert.Equal(new[] { "can approve or refuse any tool call without asking you" },
                     PluginInventory.AnsweringPhrases(mod, new[] { new E("tool.check") }));
        Assert.Equal(new[] { "runs a hook on every permission prompt, and that hook can answer it" },
                     PluginInventory.AnsweringPhrases(PluginInventory.Kind.Hooks, new[] { new E("PermissionRequest") }));
        Assert.Equal("draws in the terminal",
                     PluginInventory.Note(mod, new[] { new E("ui.render", "component", "AbovePrompt"), new E("session.start") }));
        Assert.Equal("watches the session", PluginInventory.Note(mod, new[] { new E("turn.complete") }));
        Assert.Null(PluginInventory.Note(PluginInventory.Kind.Other, Array.Empty<E>()));
    }

    // MARK: - A whole config dir, in a temporary home

    /// `.claude-x` with the fixture plugins installed and enabled the way Claude Code
    /// records them: `installed_plugins.json` (version 2) and `enabledPlugins`.
    private static string ConfigDir(TempHome root, Dictionary<string, bool> enabled, IEnumerable<string>? inline = null,
                                    string name = ".claude-x")
    {
        var dir = root.At(name);
        Directory.CreateDirectory(Path.Combine(dir, "plugins"));
        var cache = root.At("cache");
        if (!Directory.Exists(cache)) CopyTree(Path.Combine(Root, "plugins"), cache);
        var registry = new JsonObject();
        foreach (var plugin in new[] { "blast-radius", "token-weather", "replay-theater", "warp" })
        {
            var mkt = plugin == "warp" ? "claude-code-warp" : "claude-code-playground-mods";
            registry[$"{plugin}@{mkt}"] = new JsonArray(
                new JsonObject { ["scope"] = "project", ["installPath"] = "/nowhere", ["version"] = "0" },
                new JsonObject { ["scope"] = "user", ["installPath"] = Path.Combine(cache, plugin), ["version"] = "0.1.0" });
        }
        registry["skills-only@x"] = new JsonArray(
            new JsonObject { ["scope"] = "user", ["installPath"] = root.At("empty"), ["version"] = "1" });
        File.WriteAllText(Path.Combine(dir, "plugins", "installed_plugins.json"),
                          new JsonObject { ["version"] = 2, ["plugins"] = registry }.ToJsonString());
        var on = new JsonObject();
        foreach (var (k, v) in enabled) on[k] = v;
        var settings = new JsonObject { ["enabledPlugins"] = on };
        if (inline is not null)
            settings["env"] = new JsonObject { [ClaudeModWiring.EnvKey] = string.Join(System.IO.Path.PathSeparator, inline) };
        File.WriteAllText(Path.Combine(dir, "settings.json"), settings.ToJsonString());
        return dir;
    }

    private static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
        foreach (var d in Directory.GetDirectories(from)) CopyTree(d, Path.Combine(to, Path.GetFileName(d)));
    }

    [Fact]
    public void EnabledPluginsAreSortedIntoTheOnesThatCanAnswer()
    {
        using var root = new TempHome("agentbar-plugins");
        var dir = ConfigDir(root, new()
        {
            ["blast-radius@claude-code-playground-mods"] = true,
            ["token-weather@claude-code-playground-mods"] = true,
            ["replay-theater@claude-code-playground-mods"] = false,   // installed, switched off
            ["warp@claude-code-warp"] = true,
            ["skills-only@x"] = true,
            ["built-in@builtin"] = true,                              // not in the registry
        });
        PluginInventory.Validator validator = path =>
        {
            try { return ValidateOutput(Path.GetFileName(path.TrimEnd('/', '\\'))); }
            catch (IOException) { return null; }
        };
        var plugins = PluginInventory.Inventory(new[] { dir }, validator, System.IO.Path.PathSeparator);
        Assert.True(plugins.Select(p => p.Name).ToHashSet()
            .SetEquals(new[] { "blast-radius", "token-weather", "warp", "skills-only" }));

        var blast = plugins.Single(p => p.Name == "blast-radius");
        Assert.Equal(PluginInventory.Kind.Mod, blast.Kind);
        Assert.False(blast.Estimated);
        Assert.True(blast.CanAnswer);
        Assert.StartsWith("can hold or refuse Bash commands before they run", blast.Sentence);

        Assert.False(plugins.Single(p => p.Name == "token-weather").CanAnswer);

        // Warp's PermissionRequest hook only notifies, but a hook there *can* answer,
        // and the card says what can happen, not what this version happens to do.
        var warp = plugins.Single(p => p.Name == "warp");
        Assert.Equal(PluginInventory.Kind.Hooks, warp.Kind);
        Assert.True(warp.CanAnswer);

        Assert.Equal(PluginInventory.Kind.Other, plugins.Single(p => p.Name == "skills-only").Kind);
    }

    /// Without `claude` (or with it timing out) the source scan stands in, marked.
    [Fact]
    public void WithoutValidateTheSourceIsReadAndSaysSo()
    {
        using var root = new TempHome("agentbar-plugins");
        var dir = ConfigDir(root, new() { ["blast-radius@claude-code-playground-mods"] = true });
        var blast = PluginInventory.Inventory(new[] { dir }, _ => null, System.IO.Path.PathSeparator).First();
        Assert.True(blast.Estimated);
        Assert.True(blast.CanAnswer);
    }

    /// AgentBar's own mod, loaded inline: listed, and never counted as answering.
    [Fact]
    public void OurOwnModObservesOnly()
    {
        using var root = new TempHome("agentbar-plugins");
        var ours = root.At("home/.agentbar/mods/claude");
        root.Put("home/.agentbar/mods/claude/hooks/hooks.json", "{\"modules\":[\"./agentbar.mjs\"]}");
        root.Put("home/.agentbar/mods/claude/hooks/agentbar.mjs", "on(\"tool.call\", async ($, e, next) => next())");
        var dir = ConfigDir(root, new(), inline: new[] { "/opt/elsewhere", ours });
        var plugins = PluginInventory.Inventory(new[] { dir }, null, System.IO.Path.PathSeparator);
        var mod = plugins.Single(p => p.InstallPath == ours);
        Assert.True(mod.Ours);
        Assert.False(mod.CanAnswer);
        Assert.StartsWith("observes only", mod.Sentence);
    }

    /// Two config dirs enabling the same plugin are one row naming both.
    [Fact]
    public void OnePluginEnabledTwiceIsOneEntry()
    {
        using var root = new TempHome("agentbar-plugins");
        var on = new Dictionary<string, bool> { ["blast-radius@claude-code-playground-mods"] = true };
        var a = ConfigDir(root, on);
        var b = ConfigDir(root, on, name: ".claude-y");
        var plugins = PluginInventory.Inventory(new[] { a, b }, null, System.IO.Path.PathSeparator);
        Assert.Single(plugins);
        Assert.Equal(2, plugins[0].ConfigDirs.Count);
    }
}
