using System.Text.Json.Nodes;
using AgentBar.Core.Settings;

namespace AgentBar.Core.Tests.Settings;

/// The band's switch is a file the mod reads from inside Claude Code; the two must
/// agree on what "on" means, and the switch must not eat keys it does not own.
public class ModBandPrefsTests
{
    [Fact]
    public void OffUnlessTheFileSaysSo()
    {
        using var dir = new TempDir("agentbar-band");
        Assert.False(ModBandPrefs.IsOn(dir.Path));
        foreach (var text in new[] { "{ not json", "{\"band\": \"yes\"}", "{\"band\": 1}", "{\"band\": \"true\"}" })
        {
            dir.File("mods/config.json", text);
            Assert.False(ModBandPrefs.IsOn(dir.Path), text);
        }
        dir.File("mods/config.json", "{\"band\": true}");
        Assert.True(ModBandPrefs.IsOn(dir.Path));
    }

    [Fact]
    public void TheSwitchKeepsOtherKeys()
    {
        using var dir = new TempDir("agentbar-band");
        dir.File("mods/config.json", "{\"future\": 3}");
        ModBandPrefs.Set(true, dir.Path);
        Assert.True(ModBandPrefs.IsOn(dir.Path));
        var o = JsonNode.Parse(File.ReadAllText(ModBandPrefs.FilePath(dir.Path)))!.AsObject();
        Assert.Equal(3, o["future"]!.GetValue<int>());
        ModBandPrefs.Set(false, dir.Path);
        Assert.False(ModBandPrefs.IsOn(dir.Path));
        Assert.False(File.Exists(ModBandPrefs.FilePath(dir.Path) + ".tmp"));
    }

    [Fact]
    public void AFileThatWillNotParseIsReplaced()
    {
        using var dir = new TempDir("agentbar-band");
        dir.File("mods/config.json", "{ broken");
        ModBandPrefs.Set(true, dir.Path);
        Assert.True(ModBandPrefs.IsOn(dir.Path));
    }
}
