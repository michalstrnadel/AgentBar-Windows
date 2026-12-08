using AgentBar.Core.Extras;
using AgentBar.Core.Surfaces;

namespace AgentBar.Core.Tests.Extras;

/// What the Check for Updates… window says in each updater state, and when it may open.
public sealed class UpdatePromptTests
{
    private static UpdatePromptContent? Content(UpdateStatus s) => UpdatePromptContent.For(s, "1.51.1");

    [Fact]
    public void IdleKeepsWhatWasShown() => Assert.Null(Content(UpdateStatus.Idle));

    [Fact]
    public void CheckingShowsItIsWorking()
    {
        var c = Content(UpdateStatus.Checking)!;
        Assert.True(c.Busy);
        Assert.Equal(new[] { UpdatePromptContent.Action.Close }, c.Buttons.Select(b => b.Action));
    }

    [Fact]
    public void UpToDateNamesTheVersion()
    {
        var c = Content(UpdateStatus.UpToDate)!;
        Assert.False(c.Busy);
        Assert.Contains("1.51.1", c.Message);
        Assert.Equal(UpdatePromptContent.Action.Close, c.Buttons[^1].Action);
    }

    [Fact]
    public void AvailableDefaultsToInstall()
    {
        var c = Content(UpdateStatus.Available("1.52.0"))!;
        Assert.Contains("1.52.0", c.Title);
        Assert.Equal(UpdatePromptContent.Action.Install, c.Buttons[^1].Action);
    }

    [Fact]
    public void ReadyOffersRelaunch()
    {
        var c = Content(UpdateStatus.Ready("1.52.0"))!;
        Assert.Equal(UpdatePromptContent.Action.Install, c.Buttons[^1].Action);
        Assert.True(Content(UpdateStatus.Downloading("1.52.0"))!.Busy);
    }

    [Fact]
    public void FailureOffersRetry()
    {
        var c = Content(UpdateStatus.Failed("GitHub is limiting requests"))!;
        Assert.Equal("GitHub is limiting requests", c.Title);
        Assert.Equal(UpdatePromptContent.Action.Retry, c.Buttons[^1].Action);
        Assert.Contains("AgentBar-Windows", c.Message);
    }

    [Fact]
    public void EquivalentComparesTheButtonsByValue()
    {
        Assert.True(Content(UpdateStatus.Checking)!.Equivalent(Content(UpdateStatus.Checking)));
        Assert.False(Content(UpdateStatus.Checking)!.Equivalent(Content(UpdateStatus.UpToDate)));
        Assert.False(Content(UpdateStatus.Checking)!.Equivalent(null));
    }

    /// Rule 2: the window answers the click on "Check for Updates…" and nothing else.
    [Theory]
    [InlineData(UpdateCheckOrigin.MenuClick, true)]
    [InlineData(UpdateCheckOrigin.Schedule, false)]
    [InlineData(UpdateCheckOrigin.Resume, false)]
    [InlineData(UpdateCheckOrigin.Launch, false)]
    public void OnlyTheMenuClickOpensTheWindow(UpdateCheckOrigin origin, bool opens) =>
        Assert.Equal(opens, UpdatePromptContent.MayOpen(origin));
}
