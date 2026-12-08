using AgentBar.Core.Games;
using AgentBar.Core.Mascot;
using P = AgentBar.Core.Mascot.MascotPersonality;
using S = AgentBar.Core.Mascot.MascotPersonality.Celebrations.Sample;

namespace AgentBar.Core.Tests.Mascot;

/// The island mascot's small signs of life. Everything here runs against the pure
/// decisions with the clock passed in; nothing touches a panel or a timer.
/// (The eye and claw searches on the real sprite — MascotEyes — are not ported
/// here; they belong with the icon renderer.)
public class MascotPersonalityTests
{
    // MARK: - Switch

    [Fact]
    public void ReduceMotionWinsOverTheSwitch()
    {
        Assert.True(P.Plays(enabled: true, reduceMotion: false));
        Assert.False(P.Plays(enabled: true, reduceMotion: true));
        Assert.False(P.Plays(enabled: false, reduceMotion: false));
    }

    // MARK: - Gaze

    /// A moving pointer: each call lands somewhere new, so boredom never kicks in.
    private static P.Pupil Look(P.Gaze g, double dx, double dy, double now)
        => g.Follow(dx, dy, (dx + now, dy), now);

    [Fact]
    public void EyesTurnTowardThePointer()
    {
        var g = new P.Gaze();
        Assert.Equal(new P.Pupil(1, 0), Look(g, 200, 0, 0));
        Assert.Equal(new P.Pupil(-1, 0), Look(g, -200, 0, 1));
        // Below and to the right — the usual place for a pointer under the pill.
        Assert.Equal(new P.Pupil(1, -1), Look(g, 100, -100, 2));
        Assert.Equal(new P.Pupil(0, -1), Look(g, 0, -150, 3));
    }

    [Fact]
    public void FarAwayLooksAhead()
    {
        var g = new P.Gaze();
        Assert.Equal(P.Pupil.Ahead, Look(g, 1000, -400, 0));
        Assert.Equal(new P.Pupil(1, 0), Look(g, 200, 0, 1));
        // Following: a little past `Reach` still holds, past `ReleaseReach` lets go.
        Assert.Equal(new P.Pupil(1, 0), Look(g, P.Gaze.Reach + 20, 0, 2));
        Assert.Equal(P.Pupil.Ahead, Look(g, P.Gaze.ReleaseReach + 1, 0, 3));
    }

    [Fact]
    public void HysteresisHoldsAnAxisNearItsBoundary()
    {
        // 0.35 is between release (0.28) and engage (0.45): it cannot turn an eye
        // that is ahead, and it does not bring back one that already turned.
        Assert.Equal(0, P.Gaze.Step(0.35, 0));
        Assert.Equal(1, P.Gaze.Step(0.35, 1));
        Assert.Equal(-1, P.Gaze.Step(-0.35, -1));
        Assert.Equal(0, P.Gaze.Step(0.2, 1));
        Assert.Equal(1, P.Gaze.Step(0.5, 0));
        // Swinging straight across needs the full engage on the other side.
        Assert.Equal(0, P.Gaze.Step(-0.35, 1));
    }

    [Fact]
    public void PointerOnTheMarkHoldsTheEyes()
    {
        var g = new P.Gaze();
        Assert.Equal(new P.Pupil(1, 0), Look(g, 200, 0, 0));
        Assert.Equal(new P.Pupil(1, 0), Look(g, -2, 1, 1));
    }

    [Fact]
    public void AStillPointerIsForgottenAfterAWhile()
    {
        var g = new P.Gaze();
        Assert.Equal(new P.Pupil(1, 0), g.Follow(200, 0, (10, 10), 0));
        Assert.Equal(new P.Pupil(1, 0), g.Follow(200, 0, (10, 10), P.Gaze.BoredAfter - 0.5));
        Assert.Equal(P.Pupil.Ahead, g.Follow(200, 0, (10, 10), P.Gaze.BoredAfter + 0.5));
        // It moves again: interesting again.
        Assert.Equal(new P.Pupil(1, 0), g.Follow(200, 0, (11, 10), P.Gaze.BoredAfter + 1));
    }

    [Fact]
    public void RestingStartsFresh()
    {
        var g = new P.Gaze();
        Look(g, 200, 0, 0);
        g.Rest();
        Assert.Equal(P.Pupil.Ahead, g.Pupil);
    }

    [Fact]
    public void LookingAtAWindowUsesTheSameHysteresis()
    {
        Assert.Equal(new P.Pupil(1, 0), P.Gaze.Toward(500, 0, P.Pupil.Ahead));
        Assert.Equal(new P.Pupil(1, 1), P.Gaze.Toward(3, 3, new P.Pupil(1, 1)));  // on top: holds
        Assert.Equal(new P.Pupil(-1, -1), P.Gaze.Toward(-900, -900, P.Pupil.Ahead));
    }

    // MARK: - Blink

    [Fact]
    public void BlinksBrieflyThenWaitsForTheNextGap()
    {
        var b = new P.Blink(firstAt: 4);
        Assert.False(b.Closed(3.9, () => 5));
        Assert.True(b.Closed(4.0, () => 5));
        // One poll later (0.12 s) it is still shut; two polls later it is open.
        Assert.True(b.Closed(4.12, () => 5));
        Assert.False(b.Closed(4.24, () => 5));
        Assert.Equal(9, b.NextAt);
        Assert.False(b.Closed(8.9, () => 5));
        Assert.True(b.Closed(9.0, () => 5));
    }

    [Fact]
    public void ARandomGapStaysInItsRange()
    {
        var b = new P.Blink(firstAt: 0);
        Assert.True(b.Closed(0));
        Assert.InRange(b.NextAt, P.Blink.Gaps.Min, P.Blink.Gaps.Max);
    }

    // MARK: - Celebration

    [Fact]
    public void ALongTurnFinishingCelebratesOnce()
    {
        var c = new P.Celebrations();
        Assert.False(c.Observe(new[] { new S("a", MascotState.Thinking) }, 0));
        Assert.False(c.Observe(new[] { new S("a", MascotState.Tool) }, 60));
        Assert.True(c.Observe(new[] { new S("a", MascotState.Done) }, 120));
        // Staying done is not another finish.
        Assert.False(c.Observe(new[] { new S("a", MascotState.Done) }, 121));
    }

    [Fact]
    public void AQuickReplyDoesNotCelebrate()
    {
        var c = new P.Celebrations();
        c.Observe(new[] { new S("a", MascotState.Thinking) }, 0);
        Assert.False(c.Observe(new[] { new S("a", MascotState.Done) }, 8));
    }

    /// The fifty-turn conversation: every turn long enough, one sparkle per
    /// cooldown rather than one per turn.
    [Fact]
    public void AConversationOfLongTurnsIsThrottledPerSession()
    {
        var c = new P.Celebrations();
        var fired = 0;
        double t = 0;
        for (var i = 0; i < 50; i++)
        {
            c.Observe(new[] { new S("a", MascotState.Thinking) }, t);
            t += P.Celebrations.MinWork + 10;
            if (c.Observe(new[] { new S("a", MascotState.Done) }, t)) fired++;
            t += 5;
        }
        var ceiling = (int)(t / P.Celebrations.PerSession) + 1;
        Assert.True(fired >= 1);
        Assert.True(fired <= ceiling);
        Assert.True(fired < 10);
    }

    [Fact]
    public void WaitsOnTheUserStayInsideTheTurn()
    {
        var c = new P.Celebrations();
        c.Observe(new[] { new S("a", MascotState.Tool) }, 0);
        c.Observe(new[] { new S("a", MascotState.Permission) }, 20);
        c.Observe(new[] { new S("a", MascotState.Tool) }, 100);
        Assert.True(c.Observe(new[] { new S("a", MascotState.Done) }, 105));
    }

    [Fact]
    public void AGuessedFinishOrAFirstSightingIsNotAFinish()
    {
        var c = new P.Celebrations();
        c.Observe(new[] { new S("a", MascotState.Thinking) }, 0);
        Assert.False(c.Observe(new[] { new S("a", MascotState.Done, Decayed: true) }, 200));
        // Already done the first time it is seen.
        Assert.False(c.Observe(new[] { new S("b", MascotState.Done) }, 300));
        // An error ends the turn without a sparkle, and the next turn starts over.
        c.Observe(new[] { new S("c", MascotState.Thinking) }, 300);
        c.Observe(new[] { new S("c", MascotState.Error) }, 500);
        c.Observe(new[] { new S("c", MascotState.Thinking) }, 510);
        Assert.False(c.Observe(new[] { new S("c", MascotState.Done) }, 520));
    }

    [Fact]
    public void TwoSessionsFinishingTogetherMakeOneSparkle()
    {
        var c = new P.Celebrations();
        c.Observe(new[] { new S("a", MascotState.Thinking), new S("b", MascotState.Thinking) }, 0);
        Assert.True(c.Observe(new[] { new S("a", MascotState.Done), new S("b", MascotState.Tool) }, 200));
        Assert.False(c.Observe(new[] { new S("a", MascotState.Done), new S("b", MascotState.Done) }, 205));
    }

    [Fact]
    public void AGoneSessionTakesItsCooldownWithIt()
    {
        var c = new P.Celebrations();
        c.Observe(new[] { new S("a", MascotState.Thinking) }, 0);
        Assert.True(c.Observe(new[] { new S("a", MascotState.Done) }, 100));
        c.Observe(Array.Empty<S>(), 110);
        c.Observe(new[] { new S("a", MascotState.Thinking) }, 120);
        Assert.True(c.Observe(new[] { new S("a", MascotState.Done) }, 240));
    }

    [Fact]
    public void AComebackAsksTheSameThrottle()
    {
        var c = new P.Celebrations();
        Assert.True(c.Allow("a", 0));
        Assert.False(c.Allow("b", 5));                          // within AnySession of another
        Assert.True(c.Allow("b", P.Celebrations.AnySession));
        Assert.False(c.Allow("a", P.Celebrations.PerSession - 1));
        Assert.True(c.Allow("a", P.Celebrations.PerSession));
    }

    // MARK: - Pokes

    [Fact]
    public void OnePokeSquishesAndAFlurryGetsDizzy()
    {
        var p = new P.Pokes();
        Assert.Equal(P.Pokes.Reaction.Squish, p.Poke(0));
        Assert.Equal(P.Pokes.Reaction.Squish, p.Poke(0.3));
        Assert.Equal(P.Pokes.Reaction.Dizzy, p.Poke(0.6));
        // While dizzy, more pokes are swallowed.
        Assert.Null(p.Poke(0.9));
        Assert.Equal(P.Pokes.Reaction.Dizzy, p.Current(0.9)?.Reaction);
        // Over: a fresh poke is a squish again, not the tail of the last flurry.
        Assert.Equal(P.Pokes.Reaction.Squish, p.Poke(2.0));
    }

    [Fact]
    public void SlowPokesNeverGetDizzy()
    {
        var p = new P.Pokes();
        for (var i = 0; i < 6; i++) Assert.Equal(P.Pokes.Reaction.Squish, p.Poke(i * 1.5));
    }

    [Fact]
    public void AReactionCanBeResumedPartWay()
    {
        var p = new P.Pokes();
        p.Poke(10);
        var now = p.Current(10.1);
        Assert.Equal(P.Pokes.Reaction.Squish, now?.Reaction);
        Assert.True(Math.Abs((now?.Elapsed ?? 0) - 0.1) < 1e-9);
        Assert.Null(p.Current(10 + P.Pokes.Length(P.Pokes.Reaction.Squish) + 0.01));
    }

    // MARK: - Greeting

    [Fact]
    public void GreetsOnlyFromAQuietCollapsedPillThatIsUp()
    {
        Assert.True(P.Greeting.ShouldGreet(true, true, false, false, false));
        Assert.False(P.Greeting.ShouldGreet(false, true, false, false, false));
        Assert.False(P.Greeting.ShouldGreet(true, false, false, false, false));
        Assert.False(P.Greeting.ShouldGreet(true, true, true, false, false));
        Assert.False(P.Greeting.ShouldGreet(true, true, false, true, false));
        Assert.False(P.Greeting.ShouldGreet(true, true, false, false, true));
    }

    [Fact]
    public void GreetsOncePerLaunch()
    {
        var g = new P.Greeting();
        Assert.True(g.Consider(plays: true, pillVisible: true, collapsed: true, flashing: false, working: false));
        Assert.False(g.Consider(plays: true, pillVisible: true, collapsed: true, flashing: false, working: false));
    }

    /// A pill that starts hidden spends the hello: the later peek is not a launch.
    [Fact]
    public void AHiddenStartSkipsTheHelloForTheLaunch()
    {
        var g = new P.Greeting();
        Assert.False(g.Consider(plays: true, pillVisible: false, collapsed: true, flashing: false, working: false));
        Assert.True(g.Asked);
        Assert.False(g.Consider(plays: true, pillVisible: true, collapsed: true, flashing: false, working: false));
    }

    /// Switch off or Reduce Motion on: no wave, and none saved up for later.
    [Fact]
    public void NoHelloWithoutThePersonality()
    {
        foreach (var (enabled, reduce) in new[] { (false, false), (true, true), (false, true) })
        {
            var g = new P.Greeting();
            Assert.False(g.Consider(P.Plays(enabled, reduce), true, true, false, false));
            Assert.False(g.Consider(true, true, true, false, false));
        }
    }

    // MARK: - Who gets it switched on

    [Fact]
    public void ANewInstallMeetsTheMascot()
    {
        var d = new MemoryPrefs();
        Assert.True(P.Prefs.SeedForNewInstall(d, domain: null));
        Assert.True(P.Prefs.Enabled(d));
        Assert.True(P.Prefs.SeedForNewInstall(new MemoryPrefs(), domain: Array.Empty<string>()));
    }

    /// Someone who had AgentBar before relies on a click on the mark jumping to the
    /// session; switching the personality on for them would change that unasked.
    [Fact]
    public void AnExistingInstallKeepsWhatItHad()
    {
        var d = new MemoryPrefs();
        Assert.False(P.Prefs.SeedForNewInstall(d, domain: new[] { "presentation" }));
        Assert.False(P.Prefs.Enabled(d));
    }

    [Fact]
    public void AChoiceAlreadyMadeIsNeverOverwritten()
    {
        var d = new MemoryPrefs();
        P.Prefs.SetEnabled(d, false);
        Assert.False(P.Prefs.SeedForNewInstall(d, domain: null));
        Assert.False(P.Prefs.Enabled(d));
    }

    [Fact]
    public void StatesReadTheProtocolsWords()
    {
        Assert.Equal(MascotState.Permission, MascotStates.Parse("permission"));
        Assert.Null(MascotStates.Parse("napping"));
        Assert.True(MascotState.Tool.IsWorking());
        Assert.True(MascotState.Question.WaitsOnHuman());
        Assert.True(MascotState.Idle.IsFinished());
        Assert.False(MascotState.Permission.IsFinished());
    }
}
