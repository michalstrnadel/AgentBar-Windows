using AgentBar.Core.Settings;

namespace AgentBar.Core.Tests.Settings;

/// Which pages the sidebar has, and the names links use for them.
public class SettingsPagesTests
{
    [Fact]
    public void EveryPageRoundTripsThroughItsRawName()
    {
        foreach (var p in SettingsPages.All)
        {
            Assert.Equal(p, SettingsPages.FromRaw(p.Raw()));
            Assert.Equal(p.Raw(), p.Raw().ToLowerInvariant());
            Assert.NotEmpty(p.Title());
        }
        Assert.Equal(SettingsPages.All.Count, SettingsPages.All.Select(p => p.Raw()).Distinct().Count());
    }

    /// The shared menu says "awake" for the cup's page; an unknown name opens the window
    /// where it was rather than on a page nobody asked for.
    [Fact]
    public void TheMenusSpellingsAndUnknownNames()
    {
        Assert.Equal(SettingsPage.KeepAwake, SettingsPages.FromRaw("awake"));
        Assert.Equal(SettingsPage.AwakeTriggers, SettingsPages.FromRaw("triggers"));
        Assert.Equal(SettingsPage.ClaudeCode, SettingsPages.FromRaw(" Claude-Code "));
        Assert.Null(SettingsPages.FromRaw("appearance"));
        Assert.Null(SettingsPages.FromRaw(""));
        Assert.Null(SettingsPages.FromRaw(null));
    }

    /// Your Day is a page another port contributes; until it does, no empty page.
    [Fact]
    public void YourDayShowsOnlyOnceContributed()
    {
        Assert.DoesNotContain(SettingsPage.YourDay, SettingsPages.Visible(false));
        Assert.Contains(SettingsPage.YourDay, SettingsPages.Visible(true));
        Assert.Equal(SettingsPages.All.Count - 1, SettingsPages.Visible(false).Count);
        Assert.Equal(SettingsPage.General, SettingsPages.Visible(false)[0]);
        Assert.True(SettingsPage.WhatsNew.IsDocument());
        Assert.False(SettingsPage.General.IsDocument());
    }
}
