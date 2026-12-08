using AgentBar.Core.Games;
using AgentBar.Core.Requests;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;

namespace AgentBar.Core.Tests.Surfaces;

public class IslandHostTests
{
    private sealed class Probe
    {
        public readonly IslandHost Host = new();
        public int Taken, HandedBack, NotReactivated;
        public readonly List<IslandHost.BreakEvent> Breaks = new();
        public Probe()
        {
            Host.KeysTaken += () => Taken++;
            Host.KeysHandedBack += reactivate => { HandedBack++; if (!reactivate) NotReactivated++; };
            Host.BreakChanged += e => Breaks.Add(e);
        }
    }

    private static Session Working(string id = "w") => S.Make(id, SessionState.Thinking);
    private static Session Waiting(string id = "p") => S.Make(id, SessionState.Permission);

    // MARK: - Hover

    [Fact]
    public void AParkedPointerNeverOpens()
    {
        var p = new Probe();
        // Launched with the pointer already at the top: parked, not arriving.
        p.Host.Pointer(true, 10);
        p.Host.Tick(20);
        Assert.Equal(IslandHost.Mode.Collapsed, p.Host.Current);
    }

    [Fact]
    public void AFreshArrivalOpensAfterTheDwell()
    {
        var p = new Probe();
        p.Host.Pointer(false, 10);
        p.Host.Pointer(true, 10.5);
        p.Host.Tick(10.5 + IslandHost.Dwell - 0.01);
        Assert.Equal(IslandHost.Mode.Collapsed, p.Host.Current);
        p.Host.Tick(10.5 + IslandHost.Dwell);
        Assert.Equal(IslandHost.Mode.Expanded, p.Host.Current);
        Assert.Equal(0, p.Taken); // opening takes no keys
    }

    [Fact]
    public void ADriveByDoesNotOpen()
    {
        var p = new Probe();
        p.Host.Pointer(false, 10);
        p.Host.Pointer(true, 10.2);
        p.Host.Pointer(false, 10.3);
        p.Host.Tick(11);
        Assert.Equal(IslandHost.Mode.Collapsed, p.Host.Current);
    }

    [Fact]
    public void ArrivingAfterAWhileAwayIsNotFresh()
    {
        var p = new Probe();
        p.Host.Pointer(false, 10);
        p.Host.Pointer(true, 11.5); // last seen away 1.5 s ago — parked
        p.Host.Tick(13);
        Assert.Equal(IslandHost.Mode.Collapsed, p.Host.Current);
    }

    [Fact]
    public void LeavingClosesAfterTheGrace()
    {
        var p = Opened();
        p.Host.Pointer(false, 20);
        p.Host.Tick(20 + IslandHost.Grace - 0.01);
        Assert.Equal(IslandHost.Mode.Expanded, p.Host.Current);
        p.Host.Tick(20 + IslandHost.Grace);
        Assert.Equal(IslandHost.Mode.Collapsed, p.Host.Current);
    }

    [Fact]
    public void CrossingAGapKeepsItOpen()
    {
        var p = Opened();
        p.Host.Pointer(false, 20);
        p.Host.Pointer(true, 20.1);
        p.Host.Tick(21);
        Assert.Equal(IslandHost.Mode.Expanded, p.Host.Current);
    }

    [Fact]
    public void ARequestArrivingNeverOpensThePanel()
    {
        var p = new Probe();
        p.Host.Apply(new[] { Waiting() }, new[] { S.Request("r.json", "p") }, 10);
        p.Host.Tick(100);
        Assert.Equal(IslandHost.Mode.Collapsed, p.Host.Current);
        Assert.True(p.Host.ClickThrough);
        Assert.Equal(0, p.Taken);
        Assert.Equal("approve?", p.Host.PillText("Thinking"));
    }

    private static Probe Opened()
    {
        var p = new Probe();
        p.Host.Apply(new[] { Working() }, Array.Empty<ApprovalRequest>(), 0);
        p.Host.Pointer(false, 10);
        p.Host.Pointer(true, 10.2);
        p.Host.Tick(11);
        Assert.Equal(IslandHost.Mode.Expanded, p.Host.Current);
        return p;
    }

    // MARK: - Visibility

    [Fact]
    public void HideWhenEmptyHidesAndAFreshArrivalPeeks()
    {
        var p = new Probe();
        p.Host.HideWhenEmpty = () => true;
        p.Host.Refresh(false);
        Assert.True(p.Host.Hidden);
        p.Host.Pointer(false, 5);
        p.Host.Pointer(true, 5.5);
        Assert.False(p.Host.Hidden);
        Assert.True(p.Host.Peeking);
        p.Host.Pointer(false, 6);
        p.Host.Tick(6 + IslandHost.Grace);
        Assert.True(p.Host.Hidden);
    }

    [Fact]
    public void APendingRequestKeepsThePillUpWhateverTheSwitches()
    {
        var p = new Probe();
        p.Host.HideWhenEmpty = () => true;
        p.Host.HideWhenAway = () => true;
        p.Host.IdleSeconds = () => 10_000;
        p.Host.Apply(new[] { Waiting() }, new[] { S.Request("r.json", "p") }, 0);
        Assert.False(p.Host.Hidden);
    }

    [Fact]
    public void MenuBarOnlyHidesTheIsland()
    {
        var p = new Probe();
        p.Host.Presentation = () => Presentation.MenuBar;
        p.Host.Refresh(false);
        Assert.True(p.Host.Hidden);
        Assert.False(p.Host.BeginQueue(0));
    }

    // MARK: - Flash

    [Fact]
    public void AFlashEchoesTheAnswerThenGoes()
    {
        var p = Opened();
        p.Host.FlashAnswer("allow", plan: false, now: 30);
        Assert.Equal("✓ Allowed", p.Host.PillText(""));
        Assert.Equal(IslandHost.Mode.Collapsed, p.Host.Current);
        p.Host.Tick(30 + IslandHost.FlashFor);
        Assert.Null(p.Host.Flash);
    }

    [Theory]
    [InlineData("allow", false, "✓ Allowed")]
    [InlineData("allow", true, "Approving plan…")]
    [InlineData("always", false, "✓ Always allowed")]
    [InlineData("deny", false, "✕ Denied")]
    [InlineData("deny", true, "✎ Planning on")]
    [InlineData("denyNote", false, "✕ Denied · told it")]
    [InlineData("denyNote", true, "✎ Sent back")]
    [InlineData("answer", false, "✓ Answered")]
    public void FlashWords(string behavior, bool plan, string text)
        => Assert.Equal(text, IslandHost.FlashFor_(behavior, plan)!.Value.Text);

    [Fact]
    public void DeferHasNoFlash() => Assert.Null(IslandHost.FlashFor_("defer", false));

    // MARK: - Rows

    [Fact]
    public void WaitingSessionsLeadStably()
    {
        var a = S.Make("a", SessionState.Done);
        var b = S.Make("b", SessionState.Permission);
        var c = S.Make("c", SessionState.Thinking);
        var d = S.Make("d", SessionState.Done);
        var order = IslandHost.Ordered(new[] { a, b, c, d }).Select(s => s.Id);
        Assert.Equal(new[] { "b", "c", "a", "d" }, order);
    }

    [Fact]
    public void ModelChipsOnlyWhenTheyDiffer()
    {
        Assert.False(IslandHost.ModelsDiffer(new[] { "opus", "opus", null }));
        Assert.True(IslandHost.ModelsDiffer(new[] { "opus", "sonnet" }));
        Assert.False(IslandHost.ModelsDiffer(new string?[] { null, null }));
    }

    [Fact]
    public void DeferTitles()
    {
        Assert.Equal("Answer in terminal", IslandHost.DeferTitle(Waiting()));
        Assert.Equal("Review in Claude", IslandHost.DeferTitle(S.Make("x", SessionState.Permission, entrypoint: "claude-desktop"), plan: true));
        Assert.Equal("+1 more session", IslandHost.More(1));
        Assert.Equal("+3 more sessions", IslandHost.More(3));
    }

    [Fact]
    public void ARequestReplacedUnderTheSameNameCountsAsArrived()
    {
        var p = new Probe();
        Assert.Equal(new[] { "r.json" }, p.Host.Apply(new[] { Waiting() }, new[] { S.Request("r.json", "p", ts: 1) }, 0));
        Assert.Empty(p.Host.Apply(new[] { Waiting() }, new[] { S.Request("r.json", "p", ts: 1) }, 1));
        Assert.Equal(new[] { "r.json" }, p.Host.Apply(new[] { Waiting() }, new[] { S.Request("r.json", "p", ts: 2) }, 2));
    }

    [Fact]
    public void ANoteEndsWhenItsRequestGoes()
    {
        var p = new Probe();
        p.Host.Apply(new[] { Waiting() }, new[] { S.Request("r.json", "p") }, 0);
        p.Host.BeginComposing("r.json");
        Assert.True(p.Host.HasKeys);
        Assert.Equal(IslandHost.Mode.Expanded, p.Host.Current);
        p.Host.Apply(new[] { Working("p") }, Array.Empty<ApprovalRequest>(), 1);
        Assert.Null(p.Host.Composing);
        Assert.False(p.Host.HasKeys);
        Assert.Equal(1, p.HandedBack);
    }

    [Fact]
    public void ANoteIsNotAbandonedByThePointerLeaving()
    {
        var p = Opened();
        p.Host.Apply(new[] { Waiting() }, new[] { S.Request("r.json", "p") }, 12);
        p.Host.BeginComposing("r.json");
        p.Host.Pointer(false, 20);
        p.Host.Tick(25);
        Assert.Equal(IslandHost.Mode.Expanded, p.Host.Current);
        p.Host.KeysLost();
        Assert.True(p.Host.HasKeys); // a note keeps its field
    }

    // MARK: - Queue

    private static Probe Queued(int count = 2)
    {
        var p = new Probe();
        var sessions = Enumerable.Range(0, count).Select(i => Waiting($"p{i}")).ToArray();
        var requests = Enumerable.Range(0, count).Select(i => S.Request($"r{i}.json", $"p{i}")).ToArray();
        p.Host.Apply(sessions, requests, 0);
        Assert.True(p.Host.BeginQueue(1));
        return p;
    }

    [Fact]
    public void TheQueueTakesTheKeysOnlyOnTheShortcut()
    {
        var p = Queued();
        Assert.Equal(1, p.Taken);
        Assert.True(p.Host.QueueOpen);
        Assert.Equal("r0.json", p.Host.QueueSelection);
        Assert.Equal(IslandHost.Mode.Expanded, p.Host.Current);
    }

    [Fact]
    public void AnEmptyQueueFlashesAndTakesNothing()
    {
        var p = new Probe();
        p.Host.Apply(new[] { Working() }, Array.Empty<ApprovalRequest>(), 0);
        Assert.False(p.Host.BeginQueue(1));
        Assert.Equal("Nothing waiting", p.Host.PillText(""));
        Assert.Equal(0, p.Taken);
    }

    [Fact]
    public void QuestionsAreNotInTheQueue()
    {
        var p = new Probe();
        p.Host.Apply(new[] { Waiting("p"), S.Make("q", SessionState.Question) },
            new[] { S.Request("r.json", "p"), S.Question("q.json", "q") }, 0);
        Assert.Equal(new[] { "r.json" }, p.Host.QueueRequests.Select(r => r.FileName));
    }

    [Fact]
    public void ArrowsMoveAndBeepAtTheEnds()
    {
        var p = Queued();
        Assert.Equal(QueueCommand.Beep, p.Host.QueueKeyPressed(QueueKey.Up, true));
        Assert.Equal(QueueCommand.Select, p.Host.QueueKeyPressed(QueueKey.Down, true));
        Assert.Equal("r1.json", p.Host.QueueSelection);
        Assert.Equal(QueueCommand.Beep, p.Host.QueueKeyPressed(QueueKey.Down, true));
        Assert.Equal(QueueCommand.None, p.Host.QueueKeyPressed(QueueKey.Down, false));
    }

    [Fact]
    public void EnterIsAHoldNotAClick()
    {
        var p = Queued();
        Assert.Equal(QueueCommand.PressAllow, p.Host.QueueKeyPressed(QueueKey.Allow, true));
        Assert.Equal(QueueCommand.ReleaseAllow, p.Host.QueueKeyPressed(QueueKey.Allow, false));
        Assert.Equal(QueueCommand.Deny, p.Host.QueueKeyPressed(QueueKey.Deny, true));
        Assert.Equal(QueueCommand.Always, p.Host.QueueKeyPressed(QueueKey.Always, true));
    }

    [Fact]
    public void NHandsTheKeysToANote()
    {
        var p = Queued();
        Assert.Equal(QueueCommand.Compose, p.Host.QueueKeyPressed(QueueKey.Note, true));
        Assert.False(p.Host.QueueOpen);
        Assert.Equal("r0.json", p.Host.Composing);
        Assert.True(p.Host.HasKeys);
    }

    [Fact]
    public void EscHandsTheKeysBack()
    {
        var p = Queued();
        Assert.Equal(QueueCommand.Close, p.Host.QueueKeyPressed(QueueKey.Close, true));
        Assert.False(p.Host.QueueOpen);
        Assert.False(p.Host.HasKeys);
        Assert.Equal(1, p.HandedBack);
        Assert.Equal(IslandHost.Mode.Collapsed, p.Host.Current);
    }

    [Fact]
    public void LosingTheKeyboardClosesTheQueue()
    {
        var p = Queued();
        p.Host.KeysLost();
        Assert.False(p.Host.QueueOpen);
        Assert.False(p.Host.HasKeys);
    }

    [Fact]
    public void AnAnsweredRequestMovesTheQueueOnAndTheLastClosesIt()
    {
        var p = Queued();
        p.Host.Apply(new[] { Waiting("p1") }, new[] { S.Request("r1.json", "p1") }, 2);
        Assert.Equal("r1.json", p.Host.QueueSelection);
        p.Host.Apply(new[] { Working("p1") }, Array.Empty<ApprovalRequest>(), 3);
        Assert.False(p.Host.QueueOpen);
        Assert.Equal(1, p.HandedBack);
    }

    [Fact]
    public void TheQueueStaysOpenAfterAnAnswerFlash()
    {
        var p = Queued();
        p.Host.FlashAnswer("allow", false, 5);
        Assert.Equal(IslandHost.Mode.Expanded, p.Host.Current);
    }

    [Theory]
    [InlineData(0x0D, QueueKey.Allow)]
    [InlineData(0x2E, QueueKey.Deny)]
    [InlineData(0x08, QueueKey.Deny)]
    [InlineData(0x4E, QueueKey.Note)]
    [InlineData(0x41, QueueKey.Always)]
    [InlineData(0x26, QueueKey.Up)]
    [InlineData(0x28, QueueKey.Down)]
    [InlineData(0x1B, QueueKey.Close)]
    public void QueueKeyCodes(int vk, QueueKey key) => Assert.Equal(key, IslandQueueKeys.KeyFor(vk));

    [Fact]
    public void OtherKeysAreNotTheQueues() => Assert.Null(IslandQueueKeys.KeyFor(0x59)); // Y

    // MARK: - Take a break

    [Fact]
    public void ABreakTakesTheKeysAndStepsAsideForSomethingNew()
    {
        var p = new Probe();
        p.Host.Apply(new[] { Working() }, Array.Empty<ApprovalRequest>(), 0);
        var opened = p.Host.BeginBreak(GameChoice.SpaceBugs, GameChoice.BugHunt, 1);
        Assert.Equal((GameChoice.SpaceBugs, true), opened);
        Assert.True(p.Host.BreakShown);
        Assert.Equal(1, p.Taken);
        p.Host.Apply(new[] { Working(), Waiting() }, new[] { S.Request("r.json", "p") }, 2);
        Assert.False(p.Host.BreakShown);
        Assert.True(p.Host.HasBreak);
        Assert.Contains(IslandHost.BreakEvent.Yield, p.Breaks);
        // It shows the rows, with that request in them.
        Assert.Equal(IslandHost.Mode.Expanded, p.Host.Current);
        Assert.True(p.Host.Peeking);
        Assert.False(p.Host.HasKeys);
    }

    [Fact]
    public void WhatWasAlreadyWaitingDoesNotStepTheBreakAside()
    {
        var p = new Probe();
        p.Host.Apply(new[] { Waiting() }, new[] { S.Request("r.json", "p") }, 0);
        p.Host.BeginBreak(GameChoice.BugHunt, GameChoice.BugHunt, 1);
        p.Host.Apply(new[] { Waiting() }, new[] { S.Request("r.json", "p") }, 2);
        Assert.True(p.Host.BreakShown);
    }

    [Fact]
    public void AnAnsweredRequestThatComesBackStillCounts()
    {
        var p = new Probe();
        p.Host.Apply(new[] { Waiting() }, new[] { S.Request("r.json", "p") }, 0);
        p.Host.BeginBreak(GameChoice.BugHunt, GameChoice.BugHunt, 1);
        p.Host.Apply(new[] { Working("p") }, Array.Empty<ApprovalRequest>(), 2);
        Assert.True(p.Host.BreakShown);
        p.Host.Apply(new[] { Waiting() }, new[] { S.Request("r.json", "p") }, 3);
        Assert.False(p.Host.BreakShown);
    }

    [Fact]
    public void LosingTheKeyboardPausesTheGame()
    {
        var p = new Probe();
        p.Host.BeginBreak(GameChoice.SpaceBugs, GameChoice.SpaceBugs, 0);
        p.Host.KeysLost();
        Assert.Equal(IslandHost.BreakEvent.Pause, p.Breaks[^1]);
        Assert.True(p.Host.BreakShown);
        p.Host.GameWantsKeys();
        Assert.Equal(IslandHost.BreakEvent.Resume, p.Breaks[^1]);
    }

    [Fact]
    public void EscEndsTheBreakAndHandsTheKeysBack()
    {
        var p = new Probe();
        p.Host.BeginBreak(GameChoice.SpaceBugs, GameChoice.SpaceBugs, 0);
        p.Host.EndBreak();
        Assert.False(p.Host.HasBreak);
        Assert.Equal(IslandHost.BreakEvent.Stop, p.Breaks[^1]);
        Assert.Equal(1, p.HandedBack);
    }

    [Fact]
    public void APutAsideGameIsKeptForFifteenMinutes()
    {
        var p = new Probe();
        var d = new MemoryPrefs();
        p.Host.BeginBreak(GameChoice.SpaceBugs, GameChoice.SpaceBugs, 0);
        p.Host.YieldBreak(10);
        var menu = p.Host.BreakMenu(d, 1200, 10 + IslandHost.BreakKept - 1);
        Assert.IsType<IslandHost.BreakMenuEntry.Back>(Assert.Single(menu));
        var resumed = p.Host.BeginBreak(null, GameChoice.BugHunt, 20);
        Assert.Equal((GameChoice.SpaceBugs, false), resumed);
        p.Host.YieldBreak(30);
        var later = p.Host.BreakMenu(d, 0, 30 + IslandHost.BreakKept + 1);
        Assert.IsType<IslandHost.BreakMenuEntry.Header>(later[0]);
        Assert.False(p.Host.HasBreak);
    }

    [Fact]
    public void ChoosingTheOtherGameEndsTheOneAside()
    {
        var p = new Probe();
        p.Host.BeginBreak(GameChoice.SpaceBugs, GameChoice.SpaceBugs, 0);
        p.Host.YieldBreak(1);
        var opened = p.Host.BeginBreak(GameChoice.BugHunt, GameChoice.SpaceBugs, 2);
        Assert.Equal((GameChoice.BugHunt, true), opened);
        Assert.Contains(IslandHost.BreakEvent.Stop, p.Breaks);
    }

    [Fact]
    public void TheMenuOffersTheGamesThenTheOffice()
    {
        var p = new Probe();
        var menu = p.Host.BreakMenu(new MemoryPrefs(), 0, 0);
        var picks = menu.OfType<IslandHost.BreakMenuEntry.Pick>().Select(x => x.Choice).ToList();
        Assert.Equal(GameChoice.Office, picks[^1]);
        Assert.Equal(3, picks.Count);
    }

    [Fact]
    public void TheOfficeLetsASeatedSessionRaiseItsHand()
    {
        var p = new Probe();
        var seated = new HashSet<string> { "a" };
        p.Host.Apply(new[] { Working("a") }, Array.Empty<ApprovalRequest>(), 0, seated);
        p.Host.BeginBreak(GameChoice.Office, GameChoice.SpaceBugs, 1);
        p.Host.Apply(new[] { Waiting("a") }, new[] { S.Request("r.json", "a") }, 2, seated);
        Assert.True(p.Host.BreakShown);
        // Someone without a desk steps it aside, as for a game.
        p.Host.Apply(new[] { Waiting("a"), Waiting("b") }, new[] { S.Request("r.json", "a"), S.Request("s.json", "b") }, 3, seated);
        Assert.False(p.Host.BreakShown);
    }

    [Fact]
    public void ARaisedHandClosesOntoTheRowsAndNeverFocuses()
    {
        var p = new Probe();
        p.Host.Apply(new[] { Waiting("a") }, new[] { S.Request("r.json", "a") }, 0, new HashSet<string> { "a" });
        p.Host.BeginBreak(GameChoice.Office, GameChoice.SpaceBugs, 1);
        Assert.Equal(IslandHost.OfficeOutcome.ShowRows, p.Host.OfficePicked(Office.Target.ShowRequest("a")));
        Assert.Equal(IslandHost.Mode.Expanded, p.Host.Current);
        // A desk clicked as "focus" whose session started waiting since: still the rows.
        p.Host.BeginBreak(GameChoice.Office, GameChoice.SpaceBugs, 2);
        Assert.Equal(IslandHost.OfficeOutcome.ShowRows, p.Host.OfficePicked(Office.Target.Focus("a")));
    }

    [Fact]
    public void AQuietDeskFocusesWithoutTakingTheFrontBack()
    {
        var p = new Probe();
        p.Host.Apply(new[] { Working("a") }, Array.Empty<ApprovalRequest>(), 0, new HashSet<string> { "a" });
        p.Host.BeginBreak(GameChoice.Office, GameChoice.SpaceBugs, 1);
        Assert.Equal(IslandHost.OfficeOutcome.Focus, p.Host.OfficePicked(Office.Target.Focus("a")));
        Assert.Equal(1, p.NotReactivated);
        Assert.False(p.Host.HasBreak);
    }

    [Fact]
    public void TheShortcutYieldsARunningGame()
    {
        var p = new Probe();
        p.Host.Apply(new[] { Waiting() }, new[] { S.Request("r.json", "p") }, 0);
        p.Host.BeginBreak(GameChoice.SpaceBugs, GameChoice.SpaceBugs, 1);
        Assert.True(p.Host.BeginQueue(2));
        Assert.False(p.Host.BreakShown);
        Assert.True(p.Host.HasBreak);
        Assert.True(p.Host.QueueOpen);
        Assert.True(p.Host.HasKeys);
    }
}
