using System.Text;
using System.Text.Json.Nodes;
using AgentBar.Core.Wiring;

namespace AgentBar.Core.Tests.Wiring;

/// The Claude Code mod is loaded through one entry in `env.CLAUDE_CODE_PLUGIN_DIRS`,
/// in a settings file that belongs to the person and may already list plugin
/// directories of their own. These pin the promises: theirs survive in order, a
/// second wiring is nothing, wiring then unwiring gives back the bytes, a value of the
/// wrong type is refused rather than repaired — and none of it happens until somebody
/// switches it on. Lists here are `:`-separated, as on macOS; Windows' `;` has a test
/// of its own.
public class ClaudeModWiringTests
{
    private const string Ours = "/Users/x/.agentbar/mods/claude";
    private const char Colon = ':';

    private static JsonObject O(string json) => JsonNode.Parse(json)!.AsObject();
    private static string? Dirs(JsonObject root) => JsonText.Str((root["env"] as JsonObject)?[ClaudeModWiring.EnvKey]);

    // MARK: - The transform

    [Fact]
    public void AFreshSettingsFileGainsOnlyOurEntry()
    {
        var o = ClaudeModWiring.Wired(O("{\"theme\":\"dark\"}"), Ours, Colon);
        Assert.Equal(ClaudeModWiring.Plan.Write, o.Plan);
        Assert.Equal(Ours, Dirs(o.Root));
        Assert.Equal("dark", JsonText.Str(o.Root["theme"]));
    }

    [Fact]
    public void ThePersonsOwnDirectoriesStayFirstAndInOrder()
    {
        var o = ClaudeModWiring.Wired(O("{\"env\":{\"CLAUDE_CODE_PLUGIN_DIRS\":\"/opt/b:/opt/a\",\"FOO\":\"1\"}}"), Ours, Colon);
        Assert.Equal("/opt/b:/opt/a:" + Ours, Dirs(o.Root));
        Assert.Equal("1", JsonText.Str(o.Root["env"]!["FOO"]));
    }

    /// On Windows the list is `;`-separated — `C:` already holds a colon — and the
    /// mod's directory goes in with forward slashes, like every path AgentBar writes.
    [Fact]
    public void WindowsListsAreSemicolonSeparated()
    {
        var o = ClaudeModWiring.Wired(O("{\"env\":{\"CLAUDE_CODE_PLUGIN_DIRS\":\"C:\\\\mine;D:\\\\old\\\\.agentbar\\\\mods\\\\claude\"}}"),
                                      @"C:\Users\x\.agentbar\mods\claude", ';');
        Assert.Equal(@"C:\mine;C:/Users/x/.agentbar/mods/claude", Dirs(o.Root));
        Assert.Equal(@"C:\mine", Dirs(ClaudeModWiring.Unwired(o.Root, ';').Root));
        Assert.True(ClaudeModWiring.IsWired(o.Root, ';'));
    }

    /// An entry left by another AgentBar home, or an older layout, is replaced.
    [Fact]
    public void AnOlderAgentBarEntryIsReplacedNotDoubled()
    {
        var o = ClaudeModWiring.Wired(O("{\"env\":{\"CLAUDE_CODE_PLUGIN_DIRS\":\"/old/.agentbar/mods/claude:/opt/a\"}}"), Ours, Colon);
        Assert.Equal("/opt/a:" + Ours, Dirs(o.Root));
    }

    [Fact]
    public void WiringTwiceIsNothing()
    {
        var once = ClaudeModWiring.Wired(O("{\"env\":{\"CLAUDE_CODE_PLUGIN_DIRS\":\"/opt/a\"}}"), Ours, Colon).Root;
        Assert.Equal(ClaudeModWiring.Plan.Unchanged, ClaudeModWiring.Wired(once, Ours, Colon).Plan);
        Assert.True(ClaudeModWiring.IsWired(once, Colon));
    }

    [Fact]
    public void BlanksInTheListAreNotDirectories()
    {
        Assert.Equal(new[] { "a", "b" }, ClaudeModWiring.Entries("a::b: ", Colon));
        Assert.Empty(ClaudeModWiring.Entries(null, Colon));
    }

    /// Claude Code reads a string there. Anything else is the person's to fix, and
    /// "fixing" it would throw their value away.
    [Fact]
    public void AValueOfTheWrongTypeIsRefusedAndLeftAlone()
    {
        Assert.Equal(ClaudeModWiring.Plan.Refused, ClaudeModWiring.Wired(O("{\"env\":\"FOO=1\"}"), Ours, Colon).Plan);
        Assert.Equal(ClaudeModWiring.Plan.Refused, ClaudeModWiring.Wired(O("{\"env\":null}"), Ours, Colon).Plan);
        Assert.Equal(ClaudeModWiring.Plan.Refused,
                     ClaudeModWiring.Wired(O("{\"env\":{\"CLAUDE_CODE_PLUGIN_DIRS\":[\"/opt/a\"]}}"), Ours, Colon).Plan);
        Assert.Equal(ClaudeModWiring.Plan.Refused,
                     ClaudeModWiring.Wired(O("{\"env\":{\"CLAUDE_CODE_PLUGIN_DIRS\":5}}"), Ours, Colon).Plan);
        // Unwiring something it cannot read is not a write either.
        Assert.Equal(ClaudeModWiring.Plan.Unchanged,
                     ClaudeModWiring.Unwired(O("{\"env\":{\"CLAUDE_CODE_PLUGIN_DIRS\":[\"/x/.agentbar/mods/claude\"]}}"), Colon).Plan);
        Assert.Equal(ClaudeModWiring.Plan.Unchanged, ClaudeModWiring.Unwired(O("{\"env\":\"x\"}"), Colon).Plan);
    }

    [Fact]
    public void UnwiringLeavesTheirsAndDropsWhatEmptied()
    {
        Assert.Equal("/opt/a", Dirs(ClaudeModWiring.Unwired(O($"{{\"env\":{{\"CLAUDE_CODE_PLUGIN_DIRS\":\"/opt/a:{Ours}\"}}}}"), Colon).Root));

        var keepsEnv = ClaudeModWiring.Unwired(O($"{{\"env\":{{\"CLAUDE_CODE_PLUGIN_DIRS\":\"{Ours}\",\"FOO\":\"1\"}}}}"), Colon).Root;
        Assert.Null(Dirs(keepsEnv));
        Assert.Equal("1", JsonText.Str(keepsEnv["env"]!["FOO"]));

        var emptied = ClaudeModWiring.Unwired(O($"{{\"theme\":\"dark\",\"env\":{{\"CLAUDE_CODE_PLUGIN_DIRS\":\"{Ours}\"}}}}"), Colon).Root;
        Assert.False(emptied.ContainsKey("env"));
        Assert.Equal("dark", JsonText.Str(emptied["theme"]));

        Assert.Equal(ClaudeModWiring.Plan.Unchanged, ClaudeModWiring.Unwired(O("{\"env\":{\"CLAUDE_CODE_PLUGIN_DIRS\":\"/opt/a\"}}"), Colon).Plan);
        Assert.Equal(ClaudeModWiring.Plan.Unchanged, ClaudeModWiring.Unwired(O("{\"theme\":\"dark\"}"), Colon).Plan);
    }

    // MARK: - The version gate

    [Fact]
    public void TheGateOpensAt2_1_287()
    {
        Assert.True(ClaudeModWiring.Supports("2.1.287"));
        Assert.True(ClaudeModWiring.Supports("2.1.289"));
        Assert.True(ClaudeModWiring.Supports("2.2.0"));
        Assert.True(ClaudeModWiring.Supports("3"));
        Assert.False(ClaudeModWiring.Supports("2.1.286"));
        Assert.False(ClaudeModWiring.Supports("2.1.99"));
        Assert.False(ClaudeModWiring.Supports("1.9.999"));
        // Unknown is not a refusal: an older Claude Code ignores the setting.
        Assert.True(ClaudeModWiring.Supports(null));
        Assert.Equal("2.1.289", ClaudeModWiring.ParseVersion("2.1.289 (Claude Code)\n"));
        Assert.Equal("2.1.289", ClaudeModWiring.ParseVersion("2.1.289 (Claude Code)\r\n"));
        Assert.Null(ClaudeModWiring.ParseVersion("Claude Code\n"));
    }

    [Fact]
    public void TheInstalledVersionIsTheNewestFolder()
    {
        using var home = new TempHome("agentbar-mod");
        Assert.Null(ClaudeModWiring.InstalledCLIVersion(home.Path));
        home.Dir(".local/share/claude/versions/2.1.99");
        home.Dir(".local/share/claude/versions/2.1.289");
        home.Dir(".local/share/claude/versions/latest");
        Assert.Equal("2.1.289", ClaudeModWiring.InstalledCLIVersion(home.Path));
    }

    // MARK: - Through a real pass, in a borrowed home

    private static TempHome Home()
    {
        var home = new TempHome("agentbar-mod");
        home.Dir(".claude");
        home.Dir(".agentbar/mods/claude");
        return home;
    }

    private static byte[] InstallerBytes(JsonObject o) => Encoding.UTF8.GetBytes(JsonText.Serialize(o));

    private static HookInstaller.Context Ctx(TempHome home, bool on = false, string? version = "2.1.289") =>
        home.Ctx(enabled: on ? new[] { ClaudeModWiring.Id } : null, claudeVersion: version);

    /// The point of `WiringPrefs.DefaultOff`: a pass nobody asked for writes nothing.
    [Fact]
    public void APassWithoutTheSwitchNeverWiresTheMod()
    {
        using var home = Home();
        var original = InstallerBytes(O("{\"theme\":\"dark\",\"env\":{\"FOO\":\"1\"}}"));
        File.WriteAllBytes(home.At(".claude/settings.json"), original);
        HookInstaller.RunPass(Ctx(home), preview: false, only: ClaudeModWiring.Id);
        Assert.Equal(original, File.ReadAllBytes(home.At(".claude/settings.json")));
    }

    [Fact]
    public void SwitchedOnItIsWiredAndOffItGivesBackTheBytes()
    {
        using var home = Home();
        var path = home.At(".claude/settings.json");
        var original = InstallerBytes(O("{\"theme\":\"dark\",\"env\":{\"CLAUDE_CODE_PLUGIN_DIRS\":\"/opt/mine\",\"FOO\":\"1\"}}"));
        File.WriteAllBytes(path, original);

        HookInstaller.RunPass(Ctx(home, on: true), preview: false, only: ClaudeModWiring.Id);
        var wired = JsonText.ParseObject(File.ReadAllBytes(path))!;
        Assert.Equal("/opt/mine" + Path.PathSeparator + PathText.Forward(home.At(".agentbar/mods/claude")), Dirs(wired));

        // Idempotent through the pass as well: no second backup.
        var before = Directory.GetFileSystemEntries(home.At(".claude")).OrderBy(s => s).ToList();
        HookInstaller.RunPass(Ctx(home, on: true), preview: false, only: ClaudeModWiring.Id);
        Assert.Equal(before, Directory.GetFileSystemEntries(home.At(".claude")).OrderBy(s => s).ToList());

        HookInstaller.RunPass(Ctx(home), preview: false, only: ClaudeModWiring.Id);
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public void APreviewShowsTheChangeAndWritesNothing()
    {
        using var home = Home();
        var original = InstallerBytes(O("{\"theme\":\"dark\"}"));
        File.WriteAllBytes(home.At(".claude/settings.json"), original);
        var planned = HookInstaller.RunPass(Ctx(home, on: true), preview: true, only: ClaudeModWiring.Id).Planned;
        Assert.Single(planned);
        Assert.Equal(ClaudeModWiring.Id, planned[0].Agent);
        Assert.Equal(original, File.ReadAllBytes(home.At(".claude/settings.json")));
    }

    [Fact]
    public void AClaudeCodeTooOldIsNotWired()
    {
        using var home = Home();
        var original = InstallerBytes(O("{\"theme\":\"dark\"}"));
        File.WriteAllBytes(home.At(".claude/settings.json"), original);
        HookInstaller.RunPass(Ctx(home, on: true, version: "2.1.200"), preview: false, only: ClaudeModWiring.Id);
        Assert.Equal(original, File.ReadAllBytes(home.At(".claude/settings.json")));
    }

    /// Pointing Claude Code at a directory that is not there would load nothing and
    /// say nothing; better not to write it at all.
    [Fact]
    public void AModThatWasNeverCopiedIsNotWired()
    {
        using var home = Home();
        Directory.Delete(home.At(".agentbar/mods/claude"));
        var original = InstallerBytes(O("{\"theme\":\"dark\"}"));
        File.WriteAllBytes(home.At(".claude/settings.json"), original);
        HookInstaller.RunPass(Ctx(home, on: true), preview: false, only: ClaudeModWiring.Id);
        Assert.Equal(original, File.ReadAllBytes(home.At(".claude/settings.json")));
    }

    /// `wire-disabled` wins: a line written there by hand turns the mod off even when
    /// `wire-enabled` still lists it.
    [Fact]
    public void WireDisabledWinsOverWireEnabled()
    {
        var id = ClaudeModWiring.Id;
        Assert.Contains(id, WiringPrefs.EffectiveDisabled(Array.Empty<string>(), Array.Empty<string>()));
        Assert.DoesNotContain(id, WiringPrefs.EffectiveDisabled(Array.Empty<string>(), new[] { id }));
        Assert.Contains(id, WiringPrefs.EffectiveDisabled(new[] { id }, new[] { id }));
        // Every agent stays on by default — only the default-off list starts off.
        Assert.True(WiringPrefs.EffectiveDisabled(Array.Empty<string>(), Array.Empty<string>()).SetEquals(WiringPrefs.DefaultOff));
    }

    // MARK: - The copy

    [Fact]
    public void TheCopyReplacesTheModAndKeepsTheConfig()
    {
        using var root = Home();
        var bundled = root.At("bundle/mods");
        var dest = root.At("installed/mods");
        root.Put("bundle/mods/claude/hooks/mod.mjs", "v2");
        root.Put("installed/mods/claude/old.mjs", "stale");
        root.Put("installed/mods/config.json", "{\"band\":true}");

        HookInstaller.CopyMods(bundled, dest);
        Assert.Equal("v2", root.Read("installed/mods/claude/hooks/mod.mjs"));
        Assert.False(root.Exists("installed/mods/claude/old.mjs"));
        Assert.Equal("{\"band\":true}", root.Read("installed/mods/config.json"));
        Assert.True(HookInstaller.SameTree(Path.Combine(bundled, "claude"), Path.Combine(dest, "claude")));

        // An identical copy is left alone — Claude Code reloads a mod whose files change.
        var file = root.At("installed/mods/claude/hooks/mod.mjs");
        var stamp = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, stamp);
        HookInstaller.CopyMods(bundled, dest);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(file));
    }

    // MARK: - WiringPrefs, the switch

    [Fact]
    public void TheSwitchWritesWireEnabledAndLiftsADisabledLine()
    {
        using var home = Home();
        home.Put(".agentbar/wire-disabled", "cursor\nclaude-mod\n");

        WiringPrefs.Set(ClaudeModWiring.Id, disabled: false, home.Path);
        Assert.True(WiringPrefs.LoadEnabled(home.Path).SetEquals(new[] { ClaudeModWiring.Id }));
        Assert.True(WiringPrefs.Load(home.Path).SetEquals(new[] { "cursor" }));
        Assert.DoesNotContain(ClaudeModWiring.Id, WiringPrefs.EffectiveDisabled(home.Path));
        Assert.StartsWith("# Integrations AgentBar wires only because you asked", home.Read(".agentbar/wire-enabled"));

        WiringPrefs.Set(ClaudeModWiring.Id, disabled: true, home.Path);
        Assert.False(File.Exists(WiringPrefs.EnabledUrl(home.Path)));
        Assert.True(WiringPrefs.Load(home.Path).SetEquals(new[] { "cursor" })); // off is not a line in wire-disabled
        Assert.Contains(ClaudeModWiring.Id, WiringPrefs.EffectiveDisabled(home.Path));
    }
}
