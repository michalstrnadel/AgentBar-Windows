using AgentBar.Core.Games;
using static AgentBar.Core.Games.BreakGame;

namespace AgentBar.Core.Tests.Games;

/// Take a break, played frame by frame. The model has no clock and no chance of
/// its own, so every one of these is the same game every run.
public class BreakGameTests
{
    private static BreakGame Playing(ulong seed = 1)
    {
        var g = new BreakGame(seed);
        g.Fire();                       // the first Space starts it
        Assert.Equal(Phase.Playing, g.CurrentPhase);
        Assert.Empty(g.Shots);
        return g;
    }

    private static Events Run(BreakGame g, double seconds)
    {
        var all = new Events();
        for (var i = 0; i < (int)(seconds * 60); i++)
        {
            var e = g.Step(1.0 / 60);
            all.Hits += e.Hits;
            all.LostLife |= e.LostLife;
            all.GameOver |= e.GameOver;
            all.WaveCleared |= e.WaveCleared;
        }
        return all;
    }

    [Fact]
    public void TheFormationIsGalaxiansBands()
    {
        var f = Formation();
        Assert.Equal(4 + 8 + 8 + 8, f.Count);
        Assert.Equal(new[] { 2, 3, 4, 5 }, f.Where(e => e.Kind == Kind.Boss).Select(e => e.Column));
        Assert.Equal(f.Count, f.Select(e => e.Id).Distinct().Count());
        foreach (var e in f)
        {
            Assert.True(e.X > 0 && e.X < Width);
            Assert.True(e.Y < Height && e.Y > Height / 2);
        }
    }

    [Fact]
    public void AShotThatHitsScoresAndIsSpent()
    {
        var g = Playing();
        g.DiveIn = 999;
        var target = g.Enemies.First(e => e.Kind == Kind.Drone && e.Row == 3);
        g.PlayerX = target.X;
        g.Clock = 0;
        g.Shots = new() { new Shot(target.X, target.Y - 4, ShotSpeed) };
        // Hold the sway still for the one frame: the slot is where it was.
        var e = g.Step(0.001);
        Assert.Equal(1, e.Hits);
        Assert.Equal(Points(Kind.Drone), g.Score);
        Assert.Empty(g.Shots);
        Assert.DoesNotContain(g.Enemies, x => x.Id == target.Id);
    }

    [Fact]
    public void ADiverIsWorthTwice()
    {
        var g = Playing();
        g.DiveIn = 999;
        var i = g.Enemies.FindIndex(e => e.Kind == Kind.Wasp);
        g.Enemies[i] = g.Enemies[i] with { Motion = Motion.Diving(0, 150, 200, 1, Array.Empty<double>()), X = 150, Y = 200 };
        g.Shots = new() { new Shot(150, 200, 0) };
        g.Step(0.0001);
        Assert.Equal(Points(Kind.Wasp) * 2, g.Score);
    }

    [Fact]
    public void OnlyTwoShotsAtOnce()
    {
        var g = Playing();
        g.Fire(); g.Fire(); g.Fire();
        Assert.Equal(MaxShots, g.Shots.Count);
    }

    [Fact]
    public void AHitCostsALifeAndTheLastOneEndsIt()
    {
        var g = Playing();
        g.DiveIn = 999;
        g.EnemyShots = new() { new Shot(g.PlayerX, PlayerY, 0) };
        var e = g.Step(0.001);
        Assert.True(e.LostLife);
        Assert.Equal(StartLives - 1, g.Lives);
        Assert.True(g.Respawn > 0);
        // While it is gone it cannot be hit again, nor fire.
        g.EnemyShots = new() { new Shot(Width / 2, PlayerY, 0) };
        g.Fire();
        Assert.Empty(g.Shots);
        Assert.False(g.Step(0.01).LostLife);
        g.Lives = 1;
        g.Respawn = 0;
        g.Shield = 0;
        g.EnemyShots = new() { new Shot(g.PlayerX, PlayerY, 0) };
        var over = g.Step(0.001);
        Assert.True(over.GameOver);
        Assert.Equal(Phase.Over, g.CurrentPhase);
        Assert.Equal(0, g.Lives);
    }

    [Fact]
    public void AClearedWaveBringsAFasterOne()
    {
        var g = Playing();
        var pace = g.Pace;
        g.Enemies = new();
        var e = g.Step(0.01);
        Assert.True(e.WaveCleared);
        Assert.Equal(2, g.Wave);
        Assert.True(g.Pace > pace);
        Assert.Equal(Formation().Count, g.Enemies.Count);
        Assert.Equal(PhaseKind.Intro, g.CurrentPhase.Kind);
        Run(g, WaveIntro + 0.1);
        Assert.Equal(Phase.Playing, g.CurrentPhase);
    }

    [Fact]
    public void DiversLeaveAndComeBack()
    {
        var g = Playing(seed: 9);
        g.DiveIn = 0;
        g.Step(0.01);
        Assert.Contains(g.Enemies, e => e.Motion.IsDiving);
        // Out of the way of the divers, so nothing ends the run early.
        g.Shield = 999;
        Run(g, 12);
        Assert.All(g.Enemies, e => Assert.True(Enum.IsDefined(e.Motion.Kind)));
    }

    /// A whole game with nobody at the keys ends, and never runs anything off the field.
    [Fact]
    public void AnIdleGameEndsAndStaysOnTheField()
    {
        var g = Playing(seed: 3);
        var ev = Run(g, 240);
        Assert.True(ev.GameOver);
        Assert.Equal(Phase.Over, g.CurrentPhase);
        Assert.True(g.PlayerX >= PlayerSize.W / 2 && g.PlayerX <= Width - PlayerSize.W / 2);
    }

    [Fact]
    public void TheShipStaysInsideTheWalls()
    {
        var g = Playing();
        g.DiveIn = 999;
        g.Keys = new Input(Left: true);
        Run(g, 3);
        Assert.Equal(PlayerSize.W / 2, g.PlayerX);
        g.Keys = new Input(Right: true);
        Run(g, 3);
        Assert.Equal(Width - PlayerSize.W / 2, g.PlayerX);
    }

    [Fact]
    public void AHugeOrNegativeStepIsClamped()
    {
        var g = Playing();
        g.DiveIn = 999;
        var before = g.Clock;
        g.Step(-5);
        Assert.Equal(before, g.Clock);
        g.Step(30);                     // a laptop waking: one frame's worth, not thirty seconds
        Assert.True(g.Clock <= before + 0.05 + 1e-9);
    }

    [Fact]
    public void ATokenCaughtScoresAHundred()
    {
        var g = Playing();
        g.DiveIn = 999;
        g.DroppedTokens = new() { new Token(g.PlayerX, PlayerY) };
        var e = g.Step(0.001);
        Assert.True(e.Token);
        Assert.Equal(1, g.Tokens);
        Assert.Equal(TokenValue, g.Score);
    }

    [Fact]
    public void RestartKeepsNothingButTheDice()
    {
        var g = Playing();
        g.Score = 999;
        g.Wave = 4;
        g.CurrentPhase = Phase.Over;
        var dice = g.Rng;
        g.Restart();
        Assert.True(g.Score == 0 && g.Wave == 1 && g.Lives == StartLives);
        Assert.Equal(Phase.Playing, g.CurrentPhase);
        Assert.Equal(dice, g.Rng);
    }

    [Fact]
    public void TheSameSeedPlaysTheSameGame()
    {
        BreakGame a = Playing(seed: 77), b = Playing(seed: 77);
        Run(a, 20);
        Run(b, 20);
        Assert.Equal(a.Score, b.Score);
        Assert.Equal(a.Enemies, b.Enemies);
        Assert.Equal(a.Lives, b.Lives);
    }

    // MARK: - Yielding

    [Fact]
    public void OnlySomethingNewMakesItStepAside()
    {
        var before = new HashSet<string> { "req:a", "ses:x" };
        Assert.False(Yields(before, before));
        Assert.False(Yields(before, new HashSet<string> { "req:a" }));       // one answered
        Assert.True(Yields(before, new HashSet<string>(before) { "req:b" }));
        Assert.True(Yields(new HashSet<string>(), new HashSet<string> { "ses:y" }));
    }

    // MARK: - The high score

    [Fact]
    public void TheHighScoreIsKeptOnlyWhenBeaten()
    {
        var d = new MemoryPrefs();
        Assert.Equal(0, BreakGame.Prefs.HighScore(d));
        Assert.True(BreakGame.Prefs.Record(500, d));
        Assert.False(BreakGame.Prefs.Record(400, d));
        Assert.False(BreakGame.Prefs.Record(500, d));
        Assert.Equal(500, BreakGame.Prefs.HighScore(d));
    }

    // MARK: - The art

    [Fact]
    public void EveryPictureIsRectangularAndInThePalette()
    {
        var arts = new List<string> { BreakGameArt.Ship, BreakGameArt.Token };
        arts.AddRange(BreakGameArt.Burst);
        arts.AddRange(BreakGameArt.Bugs.Values.SelectMany(v => v));
        Assert.Equal(Enum.GetValues<Kind>().Length, BreakGameArt.Bugs.Count);
        foreach (var art in arts)
        {
            Assert.True(PixelArt.IsRectangular(art), $"ragged: {art}");
            foreach (var ch in art.Replace("\r", ""))
                if (ch != '\n' && ch != '.') Assert.True(BreakGameArt.Palette.ContainsKey(ch), $"no colour for {ch}");
            Assert.NotNull(BreakGameArt.Image(art));
        }
    }

    [Fact]
    public void TheFontCoversEverythingTheGameSays()
    {
        foreach (var (k, g) in BreakGameArt.Glyphs) Assert.True(g.Length == 15, $"{k}");
        var said = "TAKE A BREAK SPACE TO START WAVE GAME OVER NEW HIGH SCORE! RETURN PLAY AGAIN "
            + "ESC CLOSE PAUSED CLICK OR SPACE TO PLAY SCORE HI SHIPS TOKENS < > MOVE FIRE P 0123456789";
        foreach (var ch in said.Where(c => c != ' '))
            Assert.True(BreakGameArt.Cells(ch).Count > 0, $"{ch} is blank");
    }

    [Fact]
    public void ScoresReadWithAThinSpace()
    {
        Assert.Equal("1 230", GameChoices.Grouped(1230));
        Assert.Equal("7", GameChoices.Grouped(7));
        Assert.Equal("1 234 567", GameChoices.Grouped(1_234_567));
    }

    [Fact]
    public void TextWidthIsThreeColumnsAndAGapPerCharacter()
    {
        Assert.Equal(0, BreakGameArt.TextWidth("", 2));
        Assert.Equal(3 * 2, BreakGameArt.TextWidth("A", 2));
        Assert.Equal((5 * 4 - 1) * 1.5, BreakGameArt.TextWidth("CLOSE", 1.5));
    }
}
