using AgentBar.Core.Games;

namespace AgentBar.Core.Tests.Games;

/// The contract every break keeps (CLAUDE.md rule 2): the clock runs only while it
/// is played, and the picker remembers the last game, never the office.
public class IslandGameTests
{
    [Fact]
    public void TheClockRunsOnlyWhilePlayed()
    {
        var c = new GameClock();
        Assert.Equal(0, c.Advance(10));            // closed
        c.Resume(10);
        Assert.Equal(0, c.Advance(10));
        Assert.Equal(0.5, c.Advance(10.5), 9);
        c.Pause();
        Assert.Equal(0, c.Advance(20));            // paused: nothing passes
        c.Resume(100);
        // Resumed an age later: the first frame starts from the resume, not from the pause.
        Assert.Equal(0.25, c.Advance(100.25), 9);
        c.Yield();
        Assert.Equal(GameClock.State.Yielded, c.Current);
        Assert.Equal(0, c.Advance(200));           // yielded to work
        c.Stop();
        Assert.Equal(0, c.Advance(300));           // closed
        Assert.False(c.IsRunning);
    }

    [Fact]
    public void YieldingAClosedGameKeepsItClosed()
    {
        var c = new GameClock();
        c.Yield();
        Assert.Equal(GameClock.State.Closed, c.Current);
        c.Resume(0);
        c.Pause();
        c.Pause();
        Assert.Equal(GameClock.State.Paused, c.Current);
    }

    [Fact]
    public void TheLastGameIsListedFirstAndTheOfficeIsNeverIt()
    {
        var d = new MemoryPrefs();
        Assert.Equal(GameChoice.SpaceBugs, GameChoices.Last(d));
        Assert.Equal(new[] { GameChoice.SpaceBugs, GameChoice.BugHunt }, GameChoices.GameOrder(d));
        GameChoices.SetLast(d, GameChoice.BugHunt);
        Assert.Equal(new[] { GameChoice.BugHunt, GameChoice.SpaceBugs }, GameChoices.GameOrder(d));
        GameChoices.SetLast(d, GameChoice.Office);
        Assert.Equal(GameChoice.BugHunt, GameChoices.Last(d));
        // A stored value that is no game falls back to Space Bugs.
        d.SetString(GameChoices.LastKey, "office");
        Assert.Equal(GameChoice.SpaceBugs, GameChoices.Last(d));
    }

    [Fact]
    public void ChoicesKeepTheirMacOSNamesAndRawValues()
    {
        Assert.Equal(new[] { "space", "hunt", "office" }, GameChoices.All.Select(c => c.RawValue()));
        Assert.All(GameChoices.All, c => Assert.Equal(c, GameChoices.FromRawValue(c.RawValue())));
        Assert.Equal("Space Bugs", GameChoice.SpaceBugs.Title());
        Assert.Equal("Bug Hunt", GameChoice.BugHunt.Title());
        Assert.Equal((432.0, 470.0), GameChoices.Size);
        Assert.Equal(GameChoices.Size, (HuntGame.Width, HuntGame.Height));
        Assert.Equal(GameChoices.Size, Office.Size);
    }
}
