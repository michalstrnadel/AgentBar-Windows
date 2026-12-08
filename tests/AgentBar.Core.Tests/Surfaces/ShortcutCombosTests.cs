using AgentBar.Core.Games;
using AgentBar.Core.Surfaces;

namespace AgentBar.Core.Tests.Surfaces;

public class ShortcutCombosTests
{
    private const uint Ctrl = ShortcutCombo.Control, Alt = ShortcutCombo.Alt, Shift = ShortcutCombo.Shift, Win = ShortcutCombo.Win;

    [Fact]
    public void NeverRecordedReadsTheDefaults()
    {
        var d = new MemoryPrefs();
        Assert.Equal("Ctrl+Alt+A", ShortcutCombos.Allow(d).Display);
        Assert.Equal("Ctrl+Alt+D", ShortcutCombos.Deny(d).Display);
        Assert.Equal("Ctrl+Alt+Q", ShortcutCombos.Queue(d).Display);
        Assert.Equal("Ctrl+Alt+Space", ShortcutCombos.Launch(d).Display);
        Assert.Equal("Ctrl+Alt+K", ShortcutCombos.Awake(d).Display);
    }

    [Fact]
    public void ARecordedChordRoundTrips()
    {
        var d = new MemoryPrefs();
        var combo = ShortcutCombos.Record(Ctrl | Shift, 0x4A);
        Assert.Equal("Ctrl+Shift+J", combo.Display);
        ShortcutCombos.Store(d, ShortcutCombos.AllowKey, combo);
        Assert.Equal(combo, ShortcutCombos.Allow(d));
        Assert.Equal("Ctrl+Alt+D", ShortcutCombos.Deny(d).Display); // the others untouched
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"keyCode\":65}")]
    [InlineData("{\"keyCode\":\"65\",\"modifiers\":3}")]
    [InlineData("{\"keyCode\":65,\"modifiers\":0}")]     // no Ctrl, Alt or Win: would fire while typing
    [InlineData("{\"keyCode\":65,\"modifiers\":4}")]     // Shift alone is no chord
    [InlineData("{\"keyCode\":17,\"modifiers\":2}")]     // a modifier as the key
    [InlineData("{\"keyCode\":999,\"modifiers\":3}")]
    [InlineData("{\"keyCode\":65,\"modifiers\":255}")]
    public void AValueThatDoesNotParseFallsBack(string stored)
    {
        var d = new MemoryPrefs();
        d.SetString(ShortcutCombos.QueueKey, stored);
        Assert.Equal(ShortcutCombos.DefaultQueue, ShortcutCombos.Queue(d));
    }

    [Fact]
    public void TheWordsComeFromTheKeysNotTheFile()
    {
        var d = new MemoryPrefs();
        d.SetString(ShortcutCombos.AllowKey, "{\"keyCode\":66,\"modifiers\":3,\"display\":\"Ctrl+Alt+Z\"}");
        Assert.Equal("Ctrl+Alt+B", ShortcutCombos.Allow(d).Display);
    }

    [Fact]
    public void EscCancels() =>
        Assert.Equal(ShortcutCombos.Verdict.Cancel, ShortcutCombos.Judge(0, ShortcutCombos.VkEscape, []));

    [Theory]
    [InlineData(0u, 0x41u)]          // a bare letter
    [InlineData(Shift, 0x41u)]       // Shift+letter is typing
    [InlineData(Ctrl, 0x11u)]        // the modifier itself, still held down
    [InlineData(Ctrl | Alt, 0xA4u)]
    public void ANonChordKeepsListening(uint mods, uint vk) =>
        Assert.Equal(ShortcutCombos.Verdict.KeepListening, ShortcutCombos.Judge(mods, vk, []));

    [Theory]
    [InlineData(Ctrl, 0x41u)]
    [InlineData(Alt, 0x70u)]
    [InlineData(Win | Shift, 0x4Bu)]
    [InlineData(Ctrl | Alt, ShortcutCombos.VkEscape)] // Esc with a modifier is a chord
    public void AChordIsRecorded(uint mods, uint vk) =>
        Assert.Equal(ShortcutCombos.Verdict.Record, ShortcutCombos.Judge(mods, vk, []));

    [Fact]
    public void AChordAnotherShortcutHasIsRefusedWhateverItsWords()
    {
        var others = new[] { new ShortcutCombo(Ctrl | Alt, 0x44, "old words") };
        Assert.Equal(ShortcutCombos.Verdict.Taken, ShortcutCombos.Judge(Ctrl | Alt, 0x44, others));
        Assert.Equal(ShortcutCombos.Verdict.Record, ShortcutCombos.Judge(Ctrl | Alt | Shift, 0x44, others));
    }

    [Theory]
    [InlineData(Ctrl | Alt | Shift | Win, 0x4Bu, "Ctrl+Alt+Shift+Win+K")]
    [InlineData(Alt, 0x7Bu, "Alt+F12")]
    [InlineData(Ctrl, 0x31u, "Ctrl+1")]
    [InlineData(Ctrl, 0x25u, "Ctrl+Left")]
    [InlineData(Ctrl, 0xBCu, "Ctrl+,")]
    [InlineData(Ctrl, 0x62u, "Ctrl+Num 2")]
    [InlineData(Ctrl, 0xE5u, "Ctrl+Key E5")]
    public void DescribeReadsTheWayWindowsWritesIt(uint mods, uint vk, string expected) =>
        Assert.Equal(expected, ShortcutCombos.Describe(mods, vk));

    [Fact]
    public void EveryDefaultIsAcceptedAndDistinct()
    {
        foreach (var (_, combo) in ShortcutCombos.All)
            Assert.True(ShortcutCombos.Accepts(combo.Modifiers, combo.Key));
        Assert.Equal(ShortcutCombos.All.Count, ShortcutCombos.All.Select(e => (e.Fallback.Modifiers, e.Fallback.Key)).Distinct().Count());
        Assert.Equal(ShortcutCombos.All.Count, ShortcutCombos.All.Select(e => e.Key).Distinct().Count());
    }
}
