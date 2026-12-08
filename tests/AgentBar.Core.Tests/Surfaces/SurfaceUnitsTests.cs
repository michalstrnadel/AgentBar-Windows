using AgentBar.Core.Mascot;
using AgentBar.Core.Games;
using AgentBar.Core.Requests;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;

namespace AgentBar.Core.Tests.Surfaces;

public class HoldClockTests
{
    [Fact]
    public void NoHoldAnswersOnReleaseInside()
    {
        var n = 0;
        var c = new HoldClock(0, () => n++);
        c.Press(0);
        Assert.Equal(0, n);
        c.Release(inside: true, now: 0.05);
        Assert.Equal(1, n);
    }

    [Fact]
    public void NoHoldReleasedOutsideAnswersNothing()
    {
        var n = 0;
        var c = new HoldClock(0, () => n++);
        c.Press(0);
        c.Release(inside: false, now: 0.05);
        Assert.Equal(0, n);
    }

    [Fact]
    public void AHoldAnswersOnlyOnceLongEnough()
    {
        var n = 0;
        var c = new HoldClock(0.6, () => n++);
        c.Press(10);
        c.Tick(10.3);
        Assert.Equal(0.5, c.Progress, 3);
        c.Release(true, 10.4);
        Assert.Equal(0, n);
        Assert.Equal(0, c.Progress);
        c.Press(20);
        // 20.6 − 20 is not quite 0.6 in floating point: the slack keeps it.
        c.Tick(20.6);
        Assert.Equal(1, n);
        c.Tick(30);
        c.Release(true, 31);
        Assert.Equal(1, n); // once
    }

    [Fact]
    public void ScreenReadersPressThrough()
    {
        var n = 0;
        var c = new HoldClock(1.2, () => n++);
        Assert.True(c.AccessibilityPress());
        Assert.False(c.AccessibilityPress());
        Assert.Equal(1, n);
    }

    [Fact]
    public void DurationFollowsSeverityAndTheSwitch()
    {
        Assert.Equal(0, HoldClock.Duration(BlastSeverity.Low, true));
        Assert.Equal(0.6, HoldClock.Duration(BlastSeverity.Medium, true));
        Assert.Equal(1.2, HoldClock.Duration(BlastSeverity.High, true));
        Assert.Equal(0, HoldClock.Duration(BlastSeverity.High, false));
        Assert.True(HoldClock.Enabled(new MemoryPrefs()));
    }

    [Fact]
    public void Labels()
    {
        Assert.Equal("Allow", new HoldClock(0, () => { }).Label("Allow", false));
        Assert.Equal("Hold to Allow", new HoldClock(1, () => { }).Label("Allow", false));
        Assert.Equal("Keep holding…", new HoldClock(1, () => { }).Label("Allow", true));
    }
}

public class IslandShapeTests
{
    [Fact]
    public void PanelWidthPaysForTheEars()
    {
        Assert.Equal(484, IslandShape.PanelWidth(460, 12));
        Assert.Equal(460, IslandShape.PanelWidth(460, 0));
    }

    [Fact]
    public void TheEarGrowsWithHeight()
    {
        Assert.Equal(0, IslandShape.Ear(12, 30, 30));
        Assert.Equal(5, IslandShape.Ear(12, 40, 30));
        Assert.Equal(12, IslandShape.Ear(12, 300, 30));
        Assert.Equal(0, IslandShape.Ear(0, 300, 30));
    }

    [Fact]
    public void AFlushPanelFillsItsTopEdgeAndLeavesTheEarCornersBelow()
    {
        var poly = IslandShape.Flatten(IslandShape.Path(484, 200, IslandShape.Corner, 12, flushTop: true));
        // Just below the top edge the ears widen it nearly to the frame: a concave web
        // centred at (0, ear) and (width, ear).
        Assert.True(IslandShape.Contains(poly, new IslandPoint(4, 0.5)));
        Assert.True(IslandShape.Contains(poly, new IslandPoint(480, 0.5)));
        Assert.False(IslandShape.Contains(poly, new IslandPoint(483, 6)));
        // Under an ear, beside the body: transparent, the desktop's to click.
        Assert.False(IslandShape.Contains(poly, new IslandPoint(2, 100)));
        Assert.True(IslandShape.Contains(poly, new IslandPoint(242, 100)));
        // Rounded below: the bottom corner of the body is cut.
        Assert.False(IslandShape.Contains(poly, new IslandPoint(13, 199)));
        var (minX, minY, maxX, maxY) = IslandShape.Bounds(poly);
        Assert.Equal(0, minX, 3);
        Assert.Equal(0, minY, 3);
        Assert.Equal(484, maxX, 3);
        Assert.Equal(200, maxY, 3);
    }

    [Fact]
    public void ThePillHasNoEars()
    {
        var poly = IslandShape.Flatten(IslandShape.Path(200, 30, IslandShape.Corner, 0, flushTop: true));
        Assert.True(IslandShape.Contains(poly, new IslandPoint(0.5, 0.5)));
        Assert.False(IslandShape.Contains(poly, new IslandPoint(1, 29)));
    }

    [Fact]
    public void AFloatingBarRoundsItsTopToo()
    {
        var poly = IslandShape.Flatten(IslandShape.Path(200, 30, 14, 12, flushTop: false));
        Assert.False(IslandShape.Contains(poly, new IslandPoint(0.5, 0.5)));
        Assert.True(IslandShape.Contains(poly, new IslandPoint(100, 15)));
    }

    [Fact]
    public void OddSizesStillMakeAPath()
    {
        Assert.NotEmpty(IslandShape.Flatten(IslandShape.Path(10, 4, 14, 12, true)));
        Assert.NotEmpty(IslandShape.Flatten(IslandShape.Path(0, 0, 14, 12, true)));
    }

    [Fact]
    public void GeometryHangsFromTheWorkAreaCentred()
    {
        var work = new IslandRect(1920, 40, 2560, 1400);
        var f = IslandGeometry.Frame(200, 30, work);
        Assert.Equal(1920 + 1280 - 100, f.X);
        Assert.Equal(40, f.Y);
        var zone = IslandGeometry.HoverZone(work);
        Assert.True(zone.Contains(new IslandPoint(1920 + 1280, 40)));
        // The pill people see and point at opens it, not only the edge above it.
        Assert.True(zone.Contains(new IslandPoint(1920 + 1280 + 80, 40 + IslandHost.PillHeight / 2)));
        Assert.False(zone.Contains(new IslandPoint(1920 + 1280, 40 + IslandGeometry.HoverHeight)));
    }
}

public class TempoTests
{
    [Fact]
    public void NothingHappeningPlaysSlowAndBusyPlaysFast()
    {
        Assert.Equal(Tempo.RangeLower, Tempo.MultiplierFor(0), 6);
        Assert.Equal(1, Tempo.MultiplierFor(Tempo.Natural), 6);
        Assert.Equal(Tempo.RangeUpper, Tempo.MultiplierFor(Tempo.Busy), 6);
        Assert.Equal(Tempo.RangeUpper, Tempo.MultiplierFor(500), 6);
    }

    [Fact]
    public void EdgesAreChangesOfStateOrLabel()
    {
        var t = new Tempo();
        t.Observe(new[] { new Tempo.Sample("a", SessionState.Tool, "x") }, 0);
        for (var i = 1; i <= 10; i++) t.Observe(new[] { new Tempo.Sample("a", SessionState.Tool, $"x{i}") }, i);
        Assert.Equal(10 * 60.0 / Tempo.Shortest, t.Rate("a", 10), 6);
        t.Observe(new[] { new Tempo.Sample("a", SessionState.Tool, "x10") }, 11);
        Assert.Equal(10 * 60.0 / Tempo.Shortest, t.Rate("a", 11), 6);
    }

    [Fact]
    public void AWorkingSessionWithNoChangeStalls()
    {
        var t = new Tempo();
        t.Observe(new[] { new Tempo.Sample("a", SessionState.Thinking, "") }, 0);
        Assert.False(t.Stalled("a", Tempo.StallsAfter - 1));
        Assert.True(t.Stalled("a", Tempo.StallsAfter));
        t.Observe(new[] { new Tempo.Sample("a", SessionState.Done, "") }, 100);
        Assert.False(t.Stalled("a", 500));
    }

    [Fact]
    public void GoneSessionsAreForgotten()
    {
        var t = new Tempo();
        t.Observe(new[] { new Tempo.Sample("a", SessionState.Tool, "1") }, 0);
        t.Observe(new[] { new Tempo.Sample("a", SessionState.Tool, "2") }, 1);
        t.Observe(Array.Empty<Tempo.Sample>(), 2);
        Assert.Equal(0, t.Rate("a", 2));
    }
}

public class MascotDriverTests
{
    private double _now = 1_000_000;
    private MascotDriver Make(bool reduceMotion = false) => new(() => _now, () => reduceMotion);

    [Fact]
    public void NothingRunningRests()
    {
        var d = Make();
        var plan = d.Update(Array.Empty<Session>());
        Assert.Equal(MascotPlanKind.Resting, plan.Kind);
        Assert.Equal("claude", plan.AgentId);
    }

    [Fact]
    public void ClaudeWorkingRotatesWords()
    {
        var d = Make();
        var plan = d.Update(new[] { S.Make("a", SessionState.Thinking) });
        Assert.Equal(MascotPlanKind.Working, plan.Kind);
        Assert.True(d.WordsRotate);
        Assert.Contains(d.Word, MascotDriver.ThinkingWords);
    }

    [Fact]
    public void OtherAgentsWorkWithoutWords()
    {
        var d = Make();
        d.Update(new[] { S.Make("a", SessionState.Tool, agent: "codex") });
        Assert.False(d.WordsRotate);
        Assert.Equal("", d.Word);
    }

    [Fact]
    public void CompactingIsAFixedWordForAnyAgent()
    {
        var d = Make();
        d.Update(new[] { S.Make("a", SessionState.Tool, agent: "codex", label: Session.CompactingLabel) });
        Assert.Equal("Compacting", d.Word);
        Assert.False(d.WordsRotate);
    }

    [Fact]
    public void WaitingRaisesAHandWithTheBadge()
    {
        var d = Make();
        var plan = d.Update(new[] { S.Make("a", SessionState.Permission) });
        Assert.Equal(MascotPlanKind.Waiting, plan.Kind);
        Assert.Equal(ClawdScene.Approve, plan.Scene);
        Assert.Equal(MascotDot.Amber, plan.Dot);
        plan = d.Update(new[] { S.Make("a", SessionState.Question) });
        Assert.Equal(ClawdScene.Ask, plan.Scene);
        Assert.Equal(MascotDot.Question, plan.Dot);
    }

    [Fact]
    public void AFinishedTurnHopsOnce()
    {
        var d = Make();
        d.Update(new[] { S.Make("a", SessionState.Thinking) });
        Assert.True(d.Update(new[] { S.Make("a", SessionState.Done) }).Hop);
        Assert.False(d.Update(new[] { S.Make("a", SessionState.Done) }).Hop);
    }

    [Fact]
    public void ReduceMotionAndDecayedFinishesDoNotHop()
    {
        var d = Make(reduceMotion: true);
        d.Update(new[] { S.Make("a", SessionState.Thinking) });
        Assert.False(d.Update(new[] { S.Make("a", SessionState.Done) }).Hop);
        var e = Make();
        e.Update(new[] { S.Make("a", SessionState.Thinking) });
        Assert.False(e.Update(new[] { S.Make("a", SessionState.Done) with { Decayed = true } }).Hop);
    }

    [Fact]
    public void AnErrorAfterWorkIsSadThenRedDot()
    {
        var d = Make();
        d.Update(new[] { S.Make("a", SessionState.Thinking) });
        var plan = d.Update(new[] { S.Make("a", SessionState.Error) });
        Assert.Equal(MascotDot.Red, plan.Dot);
        Assert.True(plan.Sad);
        Assert.False(plan.Hop);
        Assert.Equal(_now + ClawdScenes.SadFor, d.NextWake);
        _now += ClawdScenes.SadFor + 1;
        Assert.False(d.Render().Sad);
    }

    [Fact]
    public void ClawdFallsAsleepAfterAQuietSpell()
    {
        var d = Make();
        d.Update(new[] { S.Make("a", SessionState.Done) });
        Assert.False(d.Plan.Asleep);
        Assert.NotNull(d.NextWake);
        _now += ClawdScenes.SleepsAfter + 1;
        Assert.True(d.Render().Asleep);
    }

    [Fact]
    public void TwoAgentsSitSideBySideAndClaudeAnimates()
    {
        var d = Make();
        var plan = d.Update(new[]
        {
            S.Make("a", SessionState.Permission, agent: "codex"),
            S.Make("b", SessionState.Thinking, agent: "claude"),
            S.Make("c", SessionState.Tool, agent: "gemini"),
        });
        Assert.Equal(MascotPlanKind.Multi, plan.Kind);
        Assert.Equal("claude", plan.AnimatorId);
        Assert.Equal(3, plan.Parts.Count);
        Assert.Equal(MascotDot.Amber, plan.Parts[0].Dot);
        Assert.Single(plan.Parts, p => p.Animates);
        Assert.False(d.WordsRotate);
    }

    [Fact]
    public void TheSameReelKeyKeepsItsPlace()
    {
        var d = Make();
        var a = d.Update(new[] { S.Make("a", SessionState.Thinking, label: "one") });
        var b = d.Update(new[] { S.Make("a", SessionState.Tool, label: "two") });
        Assert.Equal(a.ReelKey, b.ReelKey);
    }
}

public class TerminalsTests
{
    [Fact]
    public void AncestryWalksToTheFirstHost()
    {
        var parents = new Dictionary<int, int> { [500] = 400, [400] = 300, [300] = 200, [200] = 4 };
        int? Parent(int pid) => parents.TryGetValue(pid, out var p) ? p : null;
        Assert.Equal(new[] { 500, 400, 300, 200 }, ProcessAncestry.Chain(500, Parent));
        Assert.Equal(300, ProcessAncestry.HostPid(500, Parent, pid => pid == 300));
        Assert.Null(ProcessAncestry.HostPid(500, Parent, _ => false));
    }

    [Fact]
    public void ACycleEndsTheWalk()
    {
        int? Parent(int pid) => pid == 10 ? 11 : 10;
        Assert.True(ProcessAncestry.Chain(10, Parent).Count <= ProcessAncestry.MaxDepth);
    }

    [Fact]
    public void NoWindowsHostAimsATab()
    {
        Assert.False(TerminalFocusRules.CanTargetTab("WindowsTerminal"));
        Assert.False(TerminalFocusRules.CanTargetTab("vscode"));
    }

    [Fact]
    public void EditorsOpenFolders()
    {
        Assert.True(TerminalFocusRules.OpensFolder("Code.exe"));
        Assert.True(TerminalFocusRules.OpensFolder("cursor.exe"));
        Assert.False(TerminalFocusRules.OpensFolder("WindowsTerminal.exe"));
        Assert.False(TerminalFocusRules.OpensFolder(null));
    }

    [Fact]
    public void TheGateWaitsForActivationButNotMidSequence()
    {
        Assert.Equal(KeystrokeGate.VerdictKind.Wait,
            KeystrokeGate.Decide(KeystrokeGate.Phase.Activating, false, KeystrokeGate.Modifiers.None, 0, 2).Kind);
        Assert.Equal(KeystrokeGate.VerdictKind.GiveUp,
            KeystrokeGate.Decide(KeystrokeGate.Phase.Activating, false, KeystrokeGate.Modifiers.None, 2, 2).Kind);
        Assert.Equal(KeystrokeGate.VerdictKind.GiveUp,
            KeystrokeGate.Decide(KeystrokeGate.Phase.MidSequence, false, KeystrokeGate.Modifiers.None, 0, 2).Kind);
        Assert.Equal(KeystrokeGate.VerdictKind.Send,
            KeystrokeGate.Decide(KeystrokeGate.Phase.MidSequence, true, KeystrokeGate.Modifiers.None, 0, 2).Kind);
    }

    [Fact]
    public void AHeldModifierIsNeverTypedThrough()
    {
        Assert.Equal(KeystrokeGate.VerdictKind.Wait,
            KeystrokeGate.Decide(KeystrokeGate.Phase.Activating, true, KeystrokeGate.Modifiers.Control, 0, 2).Kind);
        Assert.Equal(KeystrokeGate.VerdictKind.GiveUp,
            KeystrokeGate.Decide(KeystrokeGate.Phase.MidSequence, true, KeystrokeGate.Modifiers.Shift, 1, 0.6).Kind);
        Assert.Equal(KeystrokeGate.ActivationCeiling, KeystrokeGate.Deadline(0, 0));
        Assert.Equal(KeystrokeGate.ModifierCeiling, KeystrokeGate.Deadline(1, 0));
    }

    [Fact]
    public void ThePreferredTerminalFollowsWhatSessionsRunIn()
    {
        var wt = TerminalApp.Known.First(t => t.TermProgram == "WindowsTerminal");
        var preferred = TerminalApp.Preferred(new[] { S.Make("a", SessionState.Done, termProgram: "WindowsTerminal") },
            _ => true, null);
        Assert.Equal(wt.Exe, preferred.Exe);
    }
}

public class PresentationAndPrefsTests
{
    [Fact]
    public void PresentationRoundTrips()
    {
        var d = new MemoryPrefs();
        Assert.Equal(Presentations.Fallback, Presentations.Current(d));
        Assert.True(Presentations.SetCurrent(d, Presentation.Island));
        Assert.False(Presentations.SetCurrent(d, Presentation.Island));
        Assert.Equal(Presentation.Island, Presentations.Current(d));
        Assert.False(Presentation.Island.ShowsStatusItem());
        Assert.True(Presentation.Both.ShowsIsland() && Presentation.Both.ShowsStatusItem());
        foreach (var p in Presentations.All) Assert.Equal(p, Presentations.FromRaw(p.RawValue()));
    }

    [Fact]
    public void IslandScreenPinsAndFallsBack()
    {
        var d = new MemoryPrefs();
        Assert.IsType<IslandScreen.Choice.FollowsPointer>(IslandScreen.Read(d));
        IslandScreen.Write(d, new IslandScreen.Choice.Pinned("DISPLAY2"));
        var choice = IslandScreen.Read(d);
        var screens = new[] { "DISPLAY1", "DISPLAY2" };
        Assert.Equal("DISPLAY2", IslandScreen.Resolve(choice, screens, s => s, () => "DISPLAY1"));
        Assert.Equal("DISPLAY1", IslandScreen.Resolve(choice, new[] { "DISPLAY1" }, s => s, () => "DISPLAY1"));
        Assert.True(IslandScreen.PinnedDisplayMissing(choice, new[] { "DISPLAY1" }));
        Assert.False(IslandScreen.PinnedDisplayMissing(IslandScreen.Choice.Pointer, new[] { "DISPLAY1" }));
    }

    [Fact]
    public void DisplayTilesWrapRatherThanShrink()
    {
        Assert.Equal(1, DisplayPickerLayout.TilesPerRow(50));
        Assert.Equal(3, DisplayPickerLayout.TilesPerRow(3 * 104 + 2 * 10));
    }

    [Fact]
    public void VisibilityRules()
    {
        Assert.True(IslandVisibility.Shows(new IslandVisibility.Inputs { Presentation = Presentation.Island }));
        Assert.False(IslandVisibility.Shows(new IslandVisibility.Inputs { Presentation = Presentation.MenuBar }));
        Assert.False(IslandVisibility.Shows(new IslandVisibility.Inputs { HideWhenEmpty = true }));
        Assert.True(IslandVisibility.Shows(new IslandVisibility.Inputs { HideWhenEmpty = true, Peeking = true }));
        Assert.True(IslandVisibility.Shows(new IslandVisibility.Inputs { HideWhenEmpty = true, Flashing = true }));
        Assert.True(IslandVisibility.Shows(new IslandVisibility.Inputs { HideWhenAway = true, IdleSeconds = 1000, HasRequests = true }));
        Assert.False(IslandVisibility.Shows(new IslandVisibility.Inputs { HideWhenAway = true, IdleSeconds = 1000, HasSessions = true }));
        Assert.True(IslandVisibility.Shows(new IslandVisibility.Inputs { HideWhenAway = true, IdleSeconds = 10, HasSessions = true }));
    }
}

public class RowAndMenuTests
{
    [Fact]
    public void RowDotsFollowState()
    {
        Assert.Equal(RowDot.Waiting, SessionRowContent.For(S.Make("a", SessionState.Permission)).Dot);
        Assert.Equal(RowDot.Asking, SessionRowContent.For(S.Make("a", SessionState.Question)).Dot);
        Assert.Equal(RowDot.Working, SessionRowContent.For(S.Make("a", SessionState.Tool)).Dot);
        Assert.Equal(RowDot.Failed, SessionRowContent.For(S.Make("a", SessionState.Error)).Dot);
        Assert.Equal(RowDot.Quiet, SessionRowContent.For(S.Make("a", SessionState.Done)).Dot);
        Assert.Equal(RowDot.Ended, SessionRowContent.For(S.Make("a", SessionState.Done), ended: true).Dot);
    }

    [Fact]
    public void RowDetailSaysWhatItIsDoing()
    {
        Assert.Equal("needs approval", SessionRowContent.For(S.Make("a", SessionState.Permission, label: "Bash")).Detail);
        Assert.Equal("failed — boom", SessionRowContent.For(S.Make("a", SessionState.Error, label: "boom")).Detail);
        var done = S.Make("a", SessionState.Done) with { Recap = new string('x', 80) };
        Assert.Equal(new string('x', 60) + "…", SessionRowContent.For(done).Detail);
        Assert.Equal("repo, needs approval, CLAUDE", SessionRowContent.For(S.Make("a", SessionState.Permission) with { Ts = 0 }).PlainTitle);
    }

    [Fact]
    public void ButtonsAreSpokenWithoutTheirGlyph()
    {
        Assert.Equal("Allow", ApprovalButtons.Spoken("✓ Allow"));
        Assert.Equal("Terminal", ApprovalButtons.Spoken("⌨ Terminal"));
        Assert.Equal("Allow", ApprovalButtons.Spoken("Allow"));
    }

    [Fact]
    public void TheNativeStripOffersAlwaysOnlyWithARule()
    {
        Assert.Equal(new[] { "allow", "deny", "defer" }, ApprovalButtons.Native(false, null, "⌨ Terminal").Select(b => b.Behavior));
        var withRule = ApprovalButtons.Native(true, "Always allow npm", "⌨ Terminal", promoteAlways: true);
        Assert.Equal(new[] { "allow", "always", "deny", "defer" }, withRule.Select(b => b.Behavior));
        Assert.True(withRule[1].Bold);
        Assert.Equal("Answer in Terminal instead", withRule[3].ToolTip);
    }

    [Fact]
    public void WrappedBreaksOnWords()
    {
        Assert.Equal("aaa bbb\nccc", MenuModel.Wrapped("aaa bbb ccc", 7));
        Assert.Equal("", MenuModel.Wrapped("", 10));
    }

    [Fact]
    public void TheMenuListsAStripUnderAWaitingRow()
    {
        var s = S.Make("s1", SessionState.Permission);
        var r = S.Request("r.json", "s1");
        var menu = MenuModel.Build(new MenuModel.Inputs { Sessions = new[] { s }, Requests = new[] { r } });
        var rowIndex = menu.ToList().FindIndex(e => e is MenuEntry.SessionRow);
        Assert.IsType<MenuEntry.RequestLine>(menu[rowIndex + 1]);
        var buttons = Assert.Single(menu.OfType<MenuEntry.Buttons>());
        Assert.Equal(MenuModel.RequestKey(r), buttons.Tag);
        Assert.IsType<MenuEntry.App>(menu[^1]);
    }

    [Fact]
    public void CloudRowsGetNoApprovalAffordances()
    {
        var s = S.Make("c", SessionState.Permission, entrypoint: "cloud");
        var menu = MenuModel.Build(new MenuModel.Inputs { Sessions = new[] { s }, Requests = new[] { S.Request("r.json", "c") } });
        Assert.Empty(menu.OfType<MenuEntry.Strip>());
        Assert.Empty(menu.OfType<MenuEntry.KeystrokeButtons>());
    }

    [Fact]
    public void KeystrokeAgentsGetTheirStripAndOthersAnInfoSubmenu()
    {
        var codex = S.Make("x", SessionState.Permission, agent: "codex");
        var menu = MenuModel.Build(new MenuModel.Inputs { Sessions = new[] { codex } });
        Assert.Single(menu.OfType<MenuEntry.KeystrokeButtons>());
        var cursor = S.Make("y", SessionState.Permission, agent: "cursor", label: "Shell");
        menu = MenuModel.Build(new MenuModel.Inputs { Sessions = new[] { cursor } });
        var row = Assert.Single(menu.OfType<MenuEntry.SessionRow>());
        Assert.Equal("Waiting on: Shell", row.Keystroke!.Note);
        Assert.Null(row.Keystroke.ApproveTitle);
    }

    [Fact]
    public void ASimpleQuestionAnswersOnClickAndAComplexOnePointsAtTheIsland()
    {
        var s = S.Make("q", SessionState.Question);
        var simple = MenuModel.Build(new MenuModel.Inputs { Sessions = new[] { s }, Requests = new[] { S.Question("q.json", "q") } });
        Assert.Equal(2, simple.OfType<MenuEntry.QuestionOption>().Count());
        var multi = MenuModel.Build(new MenuModel.Inputs
        {
            Sessions = new[] { s }, Requests = new[] { S.Question("q.json", "q", count: 2) }, ShowsIsland = true,
        });
        Assert.Empty(multi.OfType<MenuEntry.QuestionOption>());
        Assert.Contains(multi.OfType<MenuEntry.RequestLine>(), l => l.Text == "2 questions — answer on the island");
        Assert.Single(multi.OfType<MenuEntry.QuestionEscape>());
    }

    [Fact]
    public void AnOpenMenuRebuildsOnGrowthAndMutesWhatWent()
    {
        var s = S.Make("s1", SessionState.Permission);
        var r = S.Request("r.json", "s1", ts: 1);
        var shown = MenuModel.Build(new MenuModel.Inputs { Sessions = new[] { s }, Requests = new[] { r } });
        var same = MenuModel.Refresh(shown, new[] { s }, new[] { r });
        Assert.NotNull(same);
        Assert.Empty(same!.Value.MutedTags);
        var answered = MenuModel.Refresh(shown, new[] { s }, Array.Empty<ApprovalRequest>());
        Assert.Contains(MenuModel.RequestKey(r), answered!.Value.MutedTags);
        // Replaced under the same name: a row not displayed — rebuild.
        Assert.Null(MenuModel.Refresh(shown, new[] { s }, new[] { S.Request("r.json", "s1", ts: 2) }));
        Assert.Null(MenuModel.Refresh(shown, new[] { s, S.Make("s2", SessionState.Done) }, new[] { r }));
        var ended = MenuModel.Refresh(shown, Array.Empty<Session>(), Array.Empty<ApprovalRequest>());
        Assert.Contains("s1", ended!.Value.EndedSessions);
    }

    [Fact]
    public void AnEmptyMenuSaysSo()
    {
        var menu = MenuModel.Build(new MenuModel.Inputs { FirstRun = true });
        Assert.Contains(menu.OfType<MenuEntry.Note>(), n => n.Text == EmptyState.Title(true));
    }

    [Fact]
    public void TheShortcutRowSaysItsKeys()
    {
        Assert.StartsWith("Ctrl+Alt+A allow", MenuModel.ShortcutToolTip(true, "Ctrl+Alt+A", "Ctrl+Alt+D"));
        Assert.StartsWith("Off", MenuModel.ShortcutToolTip(false, "", ""));
    }
}
