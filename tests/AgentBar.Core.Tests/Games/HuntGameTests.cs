using AgentBar.Core.Games;
using static AgentBar.Core.Games.HuntGame;
using Kind = AgentBar.Core.Games.BreakGame.Kind;

namespace AgentBar.Core.Tests.Games;

/// Bug Hunt, played frame by frame. Like Take a break, the model has no clock and
/// no chance of its own, so each of these is the same game every run.
public class HuntGameTests
{
    /// A game with its first flight in the air.
    private static HuntGame Flying(ulong seed = 1, Mode mode = Mode.A)
    {
        var g = new HuntGame(seed);
        g.Start(mode);
        Run(g, IntroTime + BannerTime + 0.1);
        Assert.Equal(Phase.Flight, g.CurrentPhase);
        return g;
    }

    private static Events Run(HuntGame g, double seconds)
    {
        var all = new Events();
        for (var i = 0; i < (int)(seconds * 60); i++)
        {
            var e = g.Step(1.0 / 60);
            all.Fell |= e.Fell;
            all.FlyAway |= e.FlyAway;
            all.Laugh |= e.Laugh;
            all.Retrieve |= e.Retrieve;
            all.RoundPassed |= e.RoundPassed;
            all.Perfect |= e.Perfect;
            all.GameOver |= e.GameOver;
        }
        return all;
    }

    [Fact]
    public void ARoundOpensWithClawdThenTheBanner()
    {
        var g = new HuntGame(1);
        Assert.Equal(Phase.Title, g.CurrentPhase);
        g.Start(Mode.A);
        Assert.Equal(PhaseKind.Intro, g.CurrentPhase.Kind);
        g.SkipIntro();
        Assert.Equal(PhaseKind.Banner, g.CurrentPhase.Kind);
        Run(g, BannerTime + 0.05);
        Assert.Equal(Phase.Flight, g.CurrentPhase);
        Assert.Single(g.Bugs);
        Assert.Equal(ShotsPerFlight, g.ShotsLeft);
    }

    [Fact]
    public void AShotOnTheBugHitsAndScoresByKind()
    {
        var g = Flying();
        var b = g.Bugs[0];
        var ev = g.Shoot(b.X + 3, b.Y - 3);
        Assert.True(ev.Shot && ev.Hits == 1);
        Assert.Equal(Points(b.Kind, 1), g.Score);
        Assert.Equal(BugState.Hit(0), g.Bugs[0].State);
        Assert.Equal(2, g.ShotsLeft);
    }

    [Fact]
    public void ThreeMissesAndItFliesAwayAndAFourthShotIsRefused()
    {
        var g = Flying();
        for (var i = 0; i < 3; i++) Assert.Equal(0, g.Shoot(1, Height - 1).Hits);
        Assert.Equal(0, g.ShotsLeft);
        Assert.Equal(BugState.Escaping, g.Bugs[0].State);
        Assert.True(g.SkyAlarmed);
        Assert.False(g.Shoot(g.Bugs[0].X, g.Bugs[0].Y).Shot);
        var ev = Run(g, 4);
        Assert.True(ev.Laugh);
        Assert.Equal(Result.Miss, g.Results[0]);
    }

    [Fact]
    public void RunningOutOfTimeIsAFlyAwayToo()
    {
        var g = Flying(seed: 4);
        var ev = Run(g, FlightTime + 0.1);
        Assert.True(ev.FlyAway);
        Assert.All(g.Bugs, b => Assert.False(b.IsFlying));
    }

    [Fact]
    public void AHitFreezesFallsAndClawdHoldsItUp()
    {
        var g = Flying(seed: 2);
        var b = g.Bugs[0];
        g.Shoot(b.X, b.Y);
        Run(g, FreezeTime * 0.5);
        Assert.Equal(BugStateKind.Hit, g.Bugs[0].State.Kind);
        Assert.Equal(b.X, g.Bugs[0].X);
        var ev = Run(g, 4);
        Assert.True(ev.Fell && ev.Retrieve);
        if (g.CurrentPhase.Kind == PhaseKind.Retrieve)
            Assert.Equal(new[] { b.Kind }, g.CurrentPhase.Kinds);
        else
            Assert.Equal(Phase.Flight, g.CurrentPhase);
        Assert.Equal(Result.Hit, g.Results[0]);
    }

    [Fact]
    public void PointsNeededAndBonusesFollowTheRoundBands()
    {
        Assert.Equal(500, Points(Kind.Drone, 1));
        Assert.Equal(1000, Points(Kind.Wasp, 5));
        Assert.Equal(2400, Points(Kind.Boss, 6));
        Assert.Equal(1000, Points(Kind.Drone, 11));
        Assert.Equal(new[] { 6, 6, 7, 8, 9, 10 }, new[] { 1, 10, 11, 13, 15, 20 }.Select(Needed));
        Assert.Equal(10_000, PerfectBonus(3));
        Assert.Equal(30_000, PerfectBonus(21));
        Assert.True(Speed(Kind.Drone, 5, Mode.A) > Speed(Kind.Drone, 1, Mode.A));
        Assert.Equal(Speed(Kind.Drone, 99, Mode.A), Speed(Kind.Drone, 200, Mode.A));
    }

    /// The end of a round, reached the way play reaches it: the last flight's laugh runs out.
    private static (HuntGame, Events) EndRound(int hits)
    {
        var g = Flying();
        g.Bugs = new();
        g.Results = Enumerable.Range(0, BugsPerRound).Select(i => i < hits ? Result.Hit : Result.Miss).ToList();
        g.Slot = BugsPerRound;
        g.CurrentPhase = Phase.Laugh(0);
        var ev = Run(g, LaughTime + 0.1);
        return (g, ev);
    }

    [Fact]
    public void EnoughHitsPassTheRoundAndTooFewEndTheGame()
    {
        var (pass, ev) = EndRound(6);
        Assert.True(ev.RoundPassed);
        Run(pass, RoundEndTime + 0.1);
        Assert.Equal(2, pass.Round);
        Assert.Equal(PhaseKind.Banner, pass.CurrentPhase.Kind);
        Assert.All(pass.Results, r => Assert.Equal(Result.Pending, r));

        var (fail, _) = EndRound(5);
        var over = Run(fail, RoundEndTime + 0.1);
        Assert.True(over.GameOver);
        Assert.Equal(Phase.Over, fail.CurrentPhase);
    }

    [Fact]
    public void TenOutOfTenIsPerfectWithItsBonus()
    {
        var (g, _) = EndRound(10);
        var before = g.Score;
        var ev = Run(g, RoundEndTime + 0.1);
        Assert.True(ev.Perfect);
        Assert.Equal(before + PerfectBonus(1), g.Score);
        Run(g, PerfectTime + 0.1);
        Assert.Equal(2, g.Round);
    }

    [Fact]
    public void GameBFliesPairsThatShareThreeShots()
    {
        var g = Flying(mode: Mode.B);
        Assert.Equal(2, g.Bugs.Count);
        var a = g.Bugs[0];
        g.Shoot(a.X, a.Y);
        g.Shoot(1, Height - 1);
        Assert.Equal(1, g.ShotsLeft);
        g.Shoot(1, Height - 1);
        Assert.Equal(0, g.ShotsLeft);
        Run(g, 6);
        Assert.Equal(2, g.Slot);
        Assert.True(g.Results[0] == Result.Hit && g.Results[1] == Result.Miss);
    }

    [Fact]
    public void BugsStayInTheSkyAndBounce()
    {
        var g = Flying(seed: 9);
        var bounced = false;
        var start = g.Bugs[0].Vx;
        for (var i = 0; i < (int)(FlightTime * 60) - 10; i++)
        {
            g.Step(1.0 / 60);
            foreach (var b in g.Bugs.Where(b => b.IsFlying))
            {
                Assert.True(b.X >= BugSize.W / 2 && b.X <= Width - BugSize.W / 2);
                Assert.True(b.Y <= Height);
                if (Math.Sign(b.Vx) != Math.Sign(start)) bounced = true;
            }
        }
        Assert.True(bounced);
    }

    [Fact]
    public void TheSameSeedHuntsTheSameGame()
    {
        HuntGame a = Flying(seed: 77), b = Flying(seed: 77);
        Run(a, 3);
        Run(b, 3);
        Assert.Equal(a.Bugs, b.Bugs);
        Assert.Equal(a.Score, b.Score);
    }

    [Fact]
    public void AHugeOrNegativeStepIsClamped()
    {
        var g = Flying();
        var before = g.Clock;
        g.Step(-5);
        Assert.Equal(before, g.Clock);
        g.Step(30);
        Assert.True(g.Clock <= before + 0.05 + 1e-9);
    }

    [Fact]
    public void EachGameKeepsItsOwnHighScore()
    {
        var d = new MemoryPrefs();
        Assert.True(HuntGame.Prefs.Record(4_000, Mode.A, d));
        Assert.False(HuntGame.Prefs.Record(3_000, Mode.A, d));
        Assert.Equal(0, HuntGame.Prefs.HighScore(Mode.B, d));
        Assert.True(HuntGame.Prefs.Record(1_000, Mode.B, d));
        Assert.Equal(4_000, HuntGame.Prefs.HighScore(Mode.A, d));
    }

    // MARK: - The art and the words

    [Fact]
    public void EveryPictureIsRectangularAndInThePalette()
    {
        foreach (var art in HuntGameArt.All)
        {
            Assert.True(PixelArt.IsRectangular(art), $"ragged: {art}");
            foreach (var ch in art.Replace("\r", ""))
                if (ch != '\n' && ch != '.') Assert.True(HuntGameArt.Palette.ContainsKey(ch), $"no colour for {ch}");
            Assert.NotNull(HuntGameArt.Image(art));
        }
    }

    [Fact]
    public void TheFontCoversEverythingTheHuntSays()
    {
        var said = "BUG HUNT GAME A 1 BUG B 2 BUGS TOP SCORE A= CLICK A GAME OR PRESS 1 OR 2 ROUND FLY AWAY "
            + "PERFECT!! GAME OVER NEW HIGH SCORE! RETURN PLAY AGAIN ESC CLOSE PAUSED SPACE TO R= SHOT HIT 0123456789";
        foreach (var ch in said.Where(c => c != ' '))
            Assert.True(BreakGameArt.Cells(ch).Count > 0, $"{ch} is blank");
    }

    [Fact]
    public void FlippingMirrorsOrTurnsUpsideDown()
    {
        var art = "ab.\ncd.";
        Assert.Equal(".ba\n.dc", HuntGameArt.Flipped(art));
        Assert.Equal("cd.\nab.", HuntGameArt.Flipped(art, horizontally: false));
        Assert.Equal("v.V", HuntGameArt.Colour("b.B", Kind.Drone));
    }
}
