using AgentBar.Core.Extras;
using AgentBar.Core.Games;
using AgentBar.Core.Mascot;
using AgentBar.Core.Settings;
using AgentBar.Core.Surfaces;
using AgentBar.Core.Usage;

namespace AgentBar.Core.Tests.Settings;

/// A switch on a page is only honest if the code that acts on it reads the key it
/// writes. Each toggle here is written through the page's model and read back through
/// the reader the feature itself uses.
public class SettingsTogglesTests
{
    /// The two that live in the decisions area's own store are left out: they write a
    /// process-wide preference (`DecisionPrefs.Store`), and other tests run in parallel.
    private static IEnumerable<SettingsToggle> Local() =>
        SettingsToggles.Every().Where(t => t.Id is not ("rememberDecisions" or "rulesEnabled"));

    [Fact]
    public void EveryToggleReadsBackWhatItWrote()
    {
        foreach (var t in Local())
        {
            var d = new MemoryPrefs();
            t.Set(d, true);
            Assert.True(t.Get(d), t.Id);
            t.Set(d, false);
            Assert.False(t.Get(d), t.Id);
        }
        Assert.Equal(SettingsToggles.Every().Count(), SettingsToggles.Every().Select(t => t.Id).Distinct().Count());
    }

    [Fact]
    public void TheFeaturesReadTheKeysThePagesWrite()
    {
        var d = new MemoryPrefs();
        foreach (var t in Local()) t.Set(d, true);
        Assert.True(ExtrasPrefs.Read(d).SoundsEnabled);
        Assert.True(ExtrasPrefs.Read(d).NotifyApprovals);
        Assert.True(ExtrasPrefs.Read(d).NotifyCollisions);
        Assert.True(UpdatePrefs.AutoUpdate(d));
        Assert.True(IslandVisibility.Prefs.HideWhenEmpty(d));
        Assert.True(IslandVisibility.Prefs.HideWhenAway(d));
        Assert.True(MascotPersonality.Prefs.Enabled(d));
        Assert.True(ShortcutPrefs.Approval(d));
        Assert.True(ShortcutPrefs.Queue(d));
        Assert.True(HoldClock.Enabled(d));
        Assert.Equal(true, d.GetBool(Core.Sessions.Collisions.PrefKey));
    }

    /// The defaults a fresh install sees match each feature's own.
    [Fact]
    public void DefaultsMatchTheFeatures()
    {
        var d = new MemoryPrefs();
        foreach (var t in Local())
        {
            var expected = t.Id switch
            {
                ExtrasPrefs.Keys.QuietWhenLooking or UpdatePrefs.AutoUpdateKey or HoldClock.EnabledKey or SettingsToggles.LiveFeedKey
                    or Core.Sessions.Collisions.PrefKey => true,
                _ => false,
            };
            Assert.True(expected == t.Get(d), t.Id);
        }
    }
}

/// Swaps `UsagePrefs.Store`, so it runs in the collection that never swaps it twice at once.
[Collection(AgentBar.Core.Tests.Usage.UsagePrefsCollection.Name)]
public class SettingsBudgetTests
{
    /// The budget lives in the engine's store (`CostBudget.Limit`), so the field and
    /// the amber chip read one value; a field typed with junk clears it.
    [Fact]
    public void TheBudgetIsTheEnginesBudget()
    {
        var saved = UsagePrefs.Store;
        var dir = Path.Combine(Path.GetTempPath(), "agentbar-settings-budget-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            UsagePrefs.Store = new AgentBar.Core.Awake.AwakePrefsStore(Path.Combine(dir, "usage-prefs.json"));
            Assert.Null(SettingsChoices.Budget());
            Assert.Equal("12.50", SettingsChoices.SetBudget("$12.5"));
            Assert.Equal(12.5, SettingsChoices.Budget());
            Assert.Equal(12.5, CostBudget.Limit);
            Assert.True(CostBudget.IsOver(13));
            Assert.Equal("", SettingsChoices.SetBudget("abc"));
            Assert.Null(CostBudget.Limit);
        }
        finally
        {
            UsagePrefs.Store = saved;
            Directory.Delete(dir, recursive: true);
        }
        Assert.Equal("", SettingsChoices.BudgetField(null));
        Assert.Equal("Never", SettingsChoices.QuietTitle(0));
        Assert.Equal("20 min", SettingsChoices.QuietTitle(20));
    }
}
