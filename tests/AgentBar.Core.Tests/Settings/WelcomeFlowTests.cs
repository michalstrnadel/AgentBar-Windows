using AgentBar.Core.Games;
using AgentBar.Core.Settings;
using AgentBar.Core.Surfaces;

namespace AgentBar.Core.Tests.Settings;

/// The welcome window on launch: a first run always shows it, and after that only a
/// launch the person made — never one a hook or an update made in the background.
public class WelcomeFlowTests
{
    private static MemoryPrefs Prefs(params (string Key, bool Value)[] values)
    {
        var d = new MemoryPrefs();
        foreach (var (k, v) in values) d.SetBool(k, v);
        return d;
    }

    [Fact]
    public void AFirstRunShowsItHoweverItStarted()
    {
        var fresh = Prefs();
        Assert.True(WelcomeFlow.ShowsOnLaunch(Array.Empty<string>(), fresh));
        Assert.True(WelcomeFlow.ShowsOnLaunch(new[] { "--background" }, fresh));
    }

    [Fact]
    public void AskedForOnEveryLaunchItShowsOnlyWhenThePersonOpenedIt()
    {
        var on = Prefs((WelcomeFlow.ShownKey, true), (WelcomeFlow.ShowKey, true));
        Assert.True(WelcomeFlow.ShowsOnLaunch(Array.Empty<string>(), on));
        // A hook starting the app for a session — /compact included — or an update.
        Assert.False(WelcomeFlow.ShowsOnLaunch(new[] { "--background" }, on));
    }

    [Fact]
    public void SeenOnceAndNotAskedForItStaysAway()
    {
        Assert.False(WelcomeFlow.ShowsOnLaunch(Array.Empty<string>(), Prefs((WelcomeFlow.ShownKey, true))));
        Assert.False(WelcomeFlow.ShowsOnLaunch(Array.Empty<string>(),
            Prefs((WelcomeFlow.ShownKey, true), (WelcomeFlow.ShowKey, false))));
    }

    /// A copy that ran before this bookkeeping existed has seen the window already; an
    /// empty or missing settings file is a copy that never ran here.
    [Fact]
    public void AnExistingInstallIsNotGreetedAgain()
    {
        var old = Prefs();
        WelcomeFlow.SeedForExistingInstall(new[] { "presentationMode" }, old);
        Assert.False(WelcomeFlow.ShowsOnLaunch(Array.Empty<string>(), old));

        foreach (var domain in new[] { null, Array.Empty<string>() })
        {
            var fresh = Prefs();
            WelcomeFlow.SeedForExistingInstall(domain, fresh);
            Assert.True(WelcomeFlow.ShowsOnLaunch(Array.Empty<string>(), fresh));
        }
    }

    [Fact]
    public void TheDomainIsTheKeysTheFileHeld()
    {
        using var dir = new TempDir("agentbar-welcome");
        Assert.Null(WelcomeFlow.Domain(Path.Combine(dir.Path, "settings.json")));
        var p = dir.File("settings.json", "{\"a\": 1, \"b\": true}");
        Assert.Equal(new[] { "a", "b" }, WelcomeFlow.Domain(p)!.OrderBy(k => k));
        dir.File("settings.json", "not json");
        Assert.Null(WelcomeFlow.Domain(p));
    }

    [Fact]
    public void TheWordsFollowWhatIsTrue()
    {
        Assert.Equal("Welcome to AgentBar", WelcomeFlow.WindowTitle(true));
        Assert.Equal("AgentBar Appearance", WelcomeFlow.WindowTitle(false));
        Assert.StartsWith("Hooks wired up for: Claude, Codex.", WelcomeFlow.WiredLine(new[] { "claude", "codex" }, true));
        Assert.Equal("Setting up hooks…", WelcomeFlow.WiredLine(Array.Empty<string>(), false));
        Assert.StartsWith("No agents wired yet.", WelcomeFlow.WiredLine(Array.Empty<string>(), true));
        Assert.Contains("AGENTBAR_HOME", WelcomeFlow.WiredLine(new[] { "claude" }, true, sandbox: true));
        Assert.Contains("tray", WelcomeFlow.TryWaiting(false, Presentation.MenuBar));
        Assert.Contains("top of the screen", WelcomeFlow.TryWaiting(true, Presentation.Both));
        Assert.StartsWith("✓ Allowed", WelcomeFlow.TryAnswered(new ApprovalSelfTest.Outcome.Answered("allow")));
        Assert.StartsWith("✕ Denied", WelcomeFlow.TryAnswered(new ApprovalSelfTest.Outcome.Answered("deny")));
        Assert.Equal("The demo timed out, the way a real request does.", WelcomeFlow.DemoFinished("expired"));
        Assert.EndsWith("it was a demo.", WelcomeFlow.DemoFinished("always"));
        Assert.NotEqual(WelcomeFlow.TodayCaption(true, false), WelcomeFlow.TodayCaption(false, true));
    }

    /// The real approval only when its hook and a node to run it are there.
    [Fact]
    public void TheRealApprovalNeedsTheInstalledHook()
    {
        using var dir = new TempDir("agentbar-welcome");
        var hook = Path.Combine(dir.Path, "permission.js");
        Assert.False(WelcomeFlow.UsesRealApproval(true, "node", hook));
        File.WriteAllText(hook, "");
        Assert.True(WelcomeFlow.UsesRealApproval(true, "node", hook));
        Assert.False(WelcomeFlow.UsesRealApproval(false, "node", hook));
        Assert.False(WelcomeFlow.UsesRealApproval(true, null, hook));
    }
}
