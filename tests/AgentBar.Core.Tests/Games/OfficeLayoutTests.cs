using AgentBar.Core.Games;
using AgentBar.Core.Mascot;

namespace AgentBar.Core.Tests.Games;

/// The office: who sits where, what each one is seen doing, where a click on a
/// desk leads, and when the room steps aside for work.
public class OfficeLayoutTests
{
    private static Office.Seat Seat(string id, string agent = "claude", MascotState state = MascotState.Tool,
                                    string label = "Editing", int subagents = 0)
        => new(id, agent, $"proj-{id}", state, label, Array.Empty<string>(), 1_000, subagents);

    [Fact]
    public void DesksFillTwoToARowFromTheTopLeftAndNeverOverlap()
    {
        var sessions = Enumerable.Range(0, 8).Select(i => Seat($"s{i}")).ToList();
        var layout = Office.LayoutFor(sessions, 1_000);
        Assert.Equal(sessions.Select(s => s.Id), layout.Desks.Select(d => d.SessionId));
        var rects = layout.Desks.Select(d => d.Rect).ToList();
        var room = new Office.Rect(0, 0, Office.Size.Width, Office.Size.Height);
        for (var i = 0; i < rects.Count; i++)
        {
            var r = rects[i];
            Assert.True(room.Contains(r));
            Assert.True(r.MaxY <= Office.Size.Height - Office.WallHeight);
            Assert.True(r.MinY >= Office.FooterHeight);
            foreach (var other in rects.Skip(i + 1)) Assert.False(r.Intersects(other));
        }
        Assert.True(rects[0].MinX < rects[1].MinX && rects[0].MinY == rects[1].MinY);
        Assert.True(rects[2].MinY < rects[0].MinY);
        Assert.Equal(Office.Size.Height - Office.WallHeight, rects[0].MaxY);
    }

    [Fact]
    public void PastEightDesksTheRestAreACount()
    {
        var sessions = Enumerable.Range(0, 11).Select(i => Seat($"s{i}")).ToList();
        var layout = Office.LayoutFor(sessions, 1_000);
        Assert.Equal(Office.MaxDesks, layout.Desks.Count);
        Assert.Equal(3, layout.Overflow);
        Assert.Equal(0, Office.LayoutFor(sessions.Take(3).ToList(), 1_000).Overflow);
    }

    [Fact]
    public void WaitingRaisesTheHandAndAFinishedTurnSleeps()
    {
        var asks = Seat("a", state: MascotState.Permission, label: "Bash: git push");
        var question = Seat("q", state: MascotState.Question, label: "");
        var done = Seat("d", state: MascotState.Done, label: "");
        var working = Seat("w", state: MascotState.Tool, label: "Reading");
        var unknownTool = Seat("u", state: MascotState.Tool, label: "Fiddling");
        var desks = Office.LayoutFor(new[] { asks, question, done, working, unknownTool }, 1_000).Desks;
        Assert.True(desks[0].Scene == ClawdScene.Approve && desks[0].HandRaised);
        Assert.True(desks[1].Scene == ClawdScene.Ask && desks[1].HandRaised);
        Assert.True(desks[2].Scene == ClawdScene.Sleep && !desks[2].HandRaised);
        Assert.Equal(ClawdScene.Read, desks[3].Scene);
        // At a desk, nothing more specific is typing — not the walk.
        Assert.Equal(ClawdScene.Type, desks[4].Scene);
    }

    [Fact]
    public void ARaisedHandLeadsToTheRequestNeverToTheTerminal()
    {
        var asks = Seat("a", state: MascotState.Permission);
        var working = Seat("w");
        var layout = Office.LayoutFor(new[] { asks, working }, 1_000);
        var desks = layout.Desks;
        Assert.Equal(Office.Target.ShowRequest("a"), Office.TargetFor(desks[0]));
        Assert.Equal(Office.Target.Focus("w"), Office.TargetFor(desks[1]));
        var hit = Office.DeskAt(desks[0].Rect.MidX, desks[0].Rect.MidY, layout);
        Assert.Equal("a", hit?.SessionId);
        Assert.Null(Office.DeskAt(1, 1, layout));
    }

    [Fact]
    public void HelpersAreCountedAtTheDesk()
    {
        var s = Seat("h", subagents: 3);
        Assert.Equal(3, Office.LayoutFor(new[] { s }, 1_000).Desks[0].Subagents);
    }

    [Fact]
    public void AHandGoingUpAtADeskDoesNotStepTheOfficeAside()
    {
        var seated = new HashSet<string> { "a", "b" };
        var files = new Dictionary<string, string> { ["a.json"] = "a", ["c.json"] = "c" };
        var none = new HashSet<string>();
        // Session a, at a desk, starts waiting and writes its request: the hand is the signal.
        Assert.False(Office.Yields(none, new HashSet<string> { "ses:a", "req:a.json" }, seated, files));
        // Session c has no desk: it steps the office aside, as it would a game.
        Assert.True(Office.Yields(none, new HashSet<string> { "ses:c" }, seated, files));
        Assert.True(Office.Yields(none, new HashSet<string> { "req:c.json" }, seated, files));
        // A request nobody can place is treated as new work.
        Assert.True(Office.Yields(none, new HashSet<string> { "req:x.json" }, seated, files));
        // What was already waiting when it opened never does.
        Assert.False(Office.Yields(new HashSet<string> { "ses:c" }, new HashSet<string> { "ses:c" }, seated, files));
        // The games are unchanged: anything new steps them aside.
        Assert.True(BreakGame.Yields(none, new HashSet<string> { "ses:a" }));
    }

    [Fact]
    public void TheOfficeIsABreakWithoutAScore()
    {
        Assert.False(GameChoice.Office.IsGame());
        Assert.Equal("Back to the office", GameChoice.Office.BackTitle(1234));
        Assert.Contains("1 234", GameChoice.SpaceBugs.BackTitle(1234));
        Assert.DoesNotContain(GameChoice.Office, GameChoices.GameOrder(new MemoryPrefs()));
    }

    [Fact]
    public void EachStateHasItsWord()
    {
        Office.Desk Desk(MascotState s) => Office.LayoutFor(new[] { Seat("x", state: s) }, 1_000).Desks[0];
        Assert.Equal("waits on you", Office.StateWord(Desk(MascotState.Permission), "Bash"));
        Assert.Equal("has a question", Office.StateWord(Desk(MascotState.Question), ""));
        Assert.Equal("stopped on an error", Office.StateWord(Desk(MascotState.Error), ""));
        Assert.Equal("thinking", Office.StateWord(Desk(MascotState.Thinking), ""));
        Assert.Equal("working", Office.StateWord(Desk(MascotState.Tool), ""));
        Assert.Equal("Reading", Office.StateWord(Desk(MascotState.Tool), "Reading"));
    }
}
