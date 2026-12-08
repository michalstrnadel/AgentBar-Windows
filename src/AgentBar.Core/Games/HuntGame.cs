namespace AgentBar.Core.Games;

/// **Bug Hunt**: the island's second game, played by the rules of the old light-gun
/// hunting game. The pictures, the name and the sounds are ours: the bugs from
/// Space Bugs are the quarry, and a dog of our own does the fetching.
///
/// A round is ten bugs, one at a time (Game A) or in pairs (Game B). Each flight
/// gets three shots. A hit bug freezes, falls into the grass, and the dog holds it
/// up. A bug that outlives the shots, or the clock, flies away and the dog laughs.
/// Hit enough of the ten and the next round comes faster; hit all ten for a
/// bonus; fall short and the game is over.
///
/// Like `BreakGame` this is the whole game as a value. Time comes in as `dt`,
/// chance from a seeded generator, and shots as points in the field, so a test
/// can play it frame by frame. `HuntGameView` draws it.
///
/// Coordinates are points in the field, origin bottom-left, y up.
public sealed class HuntGame
{
    // MARK: - Shape of the field

    public const double Width = 432;
    public const double Height = 470;
    /// Top of the dirt strip that carries the scoreboard.
    public const double GroundTop = 56;
    /// Top of the tall grass: bugs rise from behind it and fall back into it.
    public const double GrassTop = 112;
    public static readonly (double W, double H) BugSize = (42.0, 30.0);
    /// How far outside a bug's box a shot still counts.
    public const double HitSlack = 5;

    public const int ShotsPerFlight = 3;
    public const int BugsPerRound = 10;
    /// Seconds in the air before a bug gives up on you and leaves.
    public const double FlightTime = 5.5;
    public const double FreezeTime = 0.5;
    public const double FallSpeed = 170;
    public const double EscapeSpeed = 240;
    public const double IntroTime = 2.6;
    public const double BannerTime = 1.3;
    public const double RetrieveTime = 1.6;
    public const double LaughTime = 1.6;
    public const double RoundEndTime = 2.2;
    public const double PerfectTime = 2.4;

    // MARK: - Things on the field

    public enum Mode { A = 1, B = 2 }

    public static int BugsPerFlight(Mode mode) => (int)mode;

    public enum BugStateKind
    {
        /// In the air; `Value` seconds until it changes heading.
        Flying,
        /// Just hit: frozen where the shot found it, `Value` seconds ago.
        Hit,
        Falling,
        /// Leaving straight up: out of shots, or out of time.
        Escaping,
        /// In the grass (`Caught`), or off the top: done with.
        Gone,
    }

    public readonly record struct BugState(BugStateKind Kind, double Value = 0, bool Caught = false)
    {
        public static BugState Flying(double turnIn) => new(BugStateKind.Flying, turnIn);
        public static BugState Hit(double age) => new(BugStateKind.Hit, age);
        public static readonly BugState Falling = new(BugStateKind.Falling);
        public static readonly BugState Escaping = new(BugStateKind.Escaping);
        public static BugState Gone(bool caught) => new(BugStateKind.Gone, 0, caught);
    }

    public record struct Bug(BreakGame.Kind Kind, double X, double Y, double Vx, double Vy, BugState State,
                             bool Risen = false)
    {
        public readonly bool IsFlying => State.Kind == BugStateKind.Flying;
    }

    public enum Result { Pending, Hit, Miss }

    public enum PhaseKind
    {
        /// The title: pick Game A or B.
        Title,
        /// The dog walks in, sniffs, and jumps into the grass.
        Intro,
        Banner,
        Flight,
        /// The dog holds up what was caught, at `X`.
        Retrieve,
        Laugh,
        /// The hit bar sorts itself, then the verdict.
        RoundEnd,
        Perfect,
        Over,
    }

    public readonly record struct Phase(PhaseKind Kind, double T = 0, double X = 0,
                                        IReadOnlyList<BreakGame.Kind>? Kinds = null, bool Passed = false)
    {
        public static readonly Phase Title = new(PhaseKind.Title);
        public static readonly Phase Flight = new(PhaseKind.Flight);
        public static readonly Phase Over = new(PhaseKind.Over);
        public static Phase Intro(double t) => new(PhaseKind.Intro, t);
        public static Phase Banner(double t) => new(PhaseKind.Banner, t);
        public static Phase Retrieve(double t, double x, IReadOnlyList<BreakGame.Kind> kinds) => new(PhaseKind.Retrieve, t, x, kinds);
        public static Phase Laugh(double t) => new(PhaseKind.Laugh, t);
        public static Phase RoundEnd(double t, bool passed) => new(PhaseKind.RoundEnd, t, Passed: passed);
        public static Phase Perfect(double t) => new(PhaseKind.Perfect, t);

        public bool Equals(Phase other)
            => Kind == other.Kind && T == other.T && X == other.X && Passed == other.Passed
               && (Kinds ?? Array.Empty<BreakGame.Kind>()).SequenceEqual(other.Kinds ?? Array.Empty<BreakGame.Kind>());

        public override int GetHashCode() => HashCode.Combine(Kind, T, X, Passed);
    }

    /// What happened in one step (or one shot), for sound and nothing else.
    public record struct Events
    {
        public bool Shot;
        public int Hits;
        public bool Fell;
        public bool FlyAway;
        public bool Laugh;
        public bool Retrieve;
        public bool RoundPassed;
        public bool Perfect;
        public bool GameOver;
    }

    // MARK: - State

    public Phase CurrentPhase = Phase.Title;
    public Mode GameMode = Mode.A;
    public int Round = 1;
    public int Score;
    public List<Bug> Bugs = new();
    public int ShotsLeft = ShotsPerFlight;
    /// Seconds this flight has been in the air.
    public double FlightClock;
    /// One slot per bug of the round, filled as each flight ends.
    public List<Result> Results = Pending();
    /// The first slot of the flight in the air.
    public int Slot;
    public double Clock;
    private SplitMix64 _rng;

    public HuntGame(ulong seed) { _rng = new SplitMix64(seed); }

    private static List<Result> Pending() => Enumerable.Repeat(Result.Pending, BugsPerRound).ToList();

    public int HitsThisRound => Results.Count(r => r == Result.Hit);

    /// The sky turns while something flies away, and while the dog laughs about it.
    public bool SkyAlarmed
        => CurrentPhase.Kind == PhaseKind.Laugh || Bugs.Any(b => b.State.Kind == BugStateKind.Escaping);

    // MARK: - Rules as numbers

    /// Hits out of ten a round needs.
    public static int Needed(int round) => round switch
    {
        <= 10 => 6,
        <= 12 => 7,
        <= 14 => 8,
        <= 19 => 9,
        _ => 10,
    };

    private static readonly Dictionary<BreakGame.Kind, int[]> BasePoints = new()
    {
        [BreakGame.Kind.Drone] = new[] { 500, 800, 1000 },
        [BreakGame.Kind.Wasp] = new[] { 1000, 1600, 2000 },
        [BreakGame.Kind.Boss] = new[] { 1500, 2400, 3000 },
    };

    public static int Points(BreakGame.Kind kind, int round)
    {
        var band = round <= 5 ? 0 : round <= 10 ? 1 : 2;
        return BasePoints[kind][band];
    }

    public static int PerfectBonus(int round) => round switch
    {
        <= 10 => 10_000,
        <= 15 => 15_000,
        <= 20 => 20_000,
        _ => 30_000,
    };

    /// Points a second for a bug of `kind` in `round` — faster every round, capped.
    public static double Speed(BreakGame.Kind kind, int round, Mode mode)
    {
        var k = kind == BreakGame.Kind.Drone ? 1 : kind == BreakGame.Kind.Wasp ? 1.22 : 1.45;
        var r = Math.Min(1 + 0.07 * (round - 1), 2.1);
        return 140 * k * r * (mode == Mode.B ? 0.9 : 1);
    }

    // MARK: - Starting

    /// From the title (or after a game over): straight to the dog's walk-in.
    public void Start(Mode mode)
    {
        GameMode = mode;
        Round = 1;
        Score = 0;
        Bugs = new();
        Results = Pending();
        Slot = 0;
        CurrentPhase = Phase.Intro(0);
    }

    /// Return after a game over: the same game again.
    public void Restart() => Start(GameMode);

    /// A click during the walk-in skips it.
    public void SkipIntro()
    {
        if (CurrentPhase.Kind == PhaseKind.Intro) CurrentPhase = Phase.Banner(0);
    }

    private void LaunchFlight()
    {
        var bugs = new List<Bug>();
        for (var i = 0; i < BugsPerFlight(GameMode); i++)
        {
            var kind = PickKind();
            var x = 70 + _rng.Unit() * (Width - 140);
            var angle = 0.6 + _rng.Unit() * 0.55; // radians above horizontal
            var dir = (i == 1 ? -1.0 : 1.0) * (_rng.Unit() < 0.5 ? -1.0 : 1.0);
            var s = Speed(kind, Round, GameMode);
            bugs.Add(new Bug(kind, x, GrassTop - 18, Math.Cos(angle) * s * dir, Math.Sin(angle) * s,
                             BugState.Flying(TurnDelay())));
        }
        Bugs = bugs;
        ShotsLeft = ShotsPerFlight;
        FlightClock = 0;
        CurrentPhase = Phase.Flight;
    }

    private BreakGame.Kind PickKind()
    {
        var boss = Math.Min(0.1 + 0.03 * (Round - 1), 0.4);
        var r = _rng.Unit();
        return r < boss ? BreakGame.Kind.Boss : r < boss + 0.3 ? BreakGame.Kind.Wasp : BreakGame.Kind.Drone;
    }

    private double TurnDelay() => 0.6 + _rng.Unit() * 1.0;

    // MARK: - Shooting

    /// A shot at (x, y). Spent only while bugs are in the air; it hits the nearest
    /// flying bug whose box (plus a little slack) holds the point.
    public Events Shoot(double x, double y)
    {
        var ev = new Events();
        if (CurrentPhase.Kind != PhaseKind.Flight || ShotsLeft <= 0 || !Bugs.Any(b => b.IsFlying)) return ev;
        ShotsLeft -= 1;
        ev.Shot = true;
        var target = -1;
        var best = double.PositiveInfinity;
        for (var i = 0; i < Bugs.Count; i++)
        {
            var b = Bugs[i];
            if (!b.IsFlying) continue;
            if (Math.Abs(b.X - x) > BugSize.W / 2 + HitSlack || Math.Abs(b.Y - y) > BugSize.H / 2 + HitSlack) continue;
            var d = Hypot(b.X - x, b.Y - y);
            if (d < best) { best = d; target = i; }
        }
        if (target >= 0)
        {
            Bugs[target] = Bugs[target] with { State = BugState.Hit(0) };
            Score += Points(Bugs[target].Kind, Round);
            ev.Hits = 1;
        }
        // Out of shots with something still flying: it leaves now.
        if (ShotsLeft == 0) EscapeAll(ref ev);
        return ev;
    }

    private void EscapeAll(ref Events ev)
    {
        var any = false;
        for (var i = 0; i < Bugs.Count; i++)
        {
            if (!Bugs[i].IsFlying) continue;
            Bugs[i] = Bugs[i] with { State = BugState.Escaping };
            any = true;
        }
        if (any) ev.FlyAway = true;
    }

    // MARK: - Time

    public Events Step(double raw)
    {
        var ev = new Events();
        var dt = Math.Min(Math.Max(raw, 0), 0.05);
        if (!(dt > 0)) return ev;
        Clock += dt;
        var p = CurrentPhase;
        switch (p.Kind)
        {
            case PhaseKind.Title:
            case PhaseKind.Over:
                break;
            case PhaseKind.Intro:
                CurrentPhase = p.T + dt >= IntroTime ? Phase.Banner(0) : Phase.Intro(p.T + dt);
                break;
            case PhaseKind.Banner:
                if (p.T + dt >= BannerTime) LaunchFlight(); else CurrentPhase = Phase.Banner(p.T + dt);
                break;
            case PhaseKind.Flight:
                FlightClock += dt;
                if (FlightClock >= FlightTime) EscapeAll(ref ev);
                MoveBugs(dt, ref ev);
                if (Bugs.All(b => b.State.Kind == BugStateKind.Gone)) EndFlight(ref ev);
                break;
            case PhaseKind.Retrieve:
                if (p.T + dt >= RetrieveTime) NextFlight(ref ev);
                else CurrentPhase = Phase.Retrieve(p.T + dt, p.X, p.Kinds ?? Array.Empty<BreakGame.Kind>());
                break;
            case PhaseKind.Laugh:
                if (p.T + dt >= LaughTime) NextFlight(ref ev); else CurrentPhase = Phase.Laugh(p.T + dt);
                break;
            case PhaseKind.RoundEnd:
                if (p.T + dt < RoundEndTime)
                {
                    CurrentPhase = Phase.RoundEnd(p.T + dt, p.Passed);
                }
                else if (!p.Passed)
                {
                    CurrentPhase = Phase.Over;
                    ev.GameOver = true;
                }
                else if (HitsThisRound == BugsPerRound)
                {
                    Score += PerfectBonus(Round);
                    CurrentPhase = Phase.Perfect(0);
                    ev.Perfect = true;
                }
                else
                {
                    NextRound();
                }
                break;
            case PhaseKind.Perfect:
                if (p.T + dt >= PerfectTime) NextRound(); else CurrentPhase = Phase.Perfect(p.T + dt);
                break;
        }
        return ev;
    }

    private void MoveBugs(double dt, ref Events ev)
    {
        double halfW = BugSize.W / 2, halfH = BugSize.H / 2;
        for (var i = 0; i < Bugs.Count; i++)
        {
            var b = Bugs[i];
            switch (b.State.Kind)
            {
                case BugStateKind.Flying:
                {
                    var turnIn = b.State.Value;
                    b.X += b.Vx * dt;
                    b.Y += b.Vy * dt;
                    if (b.Y > GrassTop + halfH) b.Risen = true;
                    if (b.X < halfW) { b.X = halfW; b.Vx = Math.Abs(b.Vx); }
                    if (b.X > Width - halfW) { b.X = Width - halfW; b.Vx = -Math.Abs(b.Vx); }
                    if (b.Y > Height - halfH - 6) { b.Y = Height - halfH - 6; b.Vy = -Math.Abs(b.Vy); }
                    if (b.Risen && b.Y < GrassTop + halfH) { b.Y = GrassTop + halfH; b.Vy = Math.Abs(b.Vy); }
                    if (turnIn - dt <= 0)
                    {
                        // A new heading at the same speed: never flat, never straight up.
                        var s = Hypot(b.Vx, b.Vy);
                        var angle = 0.35 + _rng.Unit() * 0.8;
                        // Low in the sky it tends to climb, high up to dive: the whole sky gets used.
                        var climb = b.Y < (GrassTop + Height) / 2 ? 0.7 : 0.35;
                        var up = b.Risen ? (_rng.Unit() < climb ? 1.0 : -1.0) : 1.0;
                        var heading = b.Vx < 0 ? -1.0 : 1.0;
                        var side = _rng.Unit() < 0.35 ? -heading : heading;
                        b.Vx = Math.Cos(angle) * s * side;
                        b.Vy = Math.Sin(angle) * s * up;
                        b.State = BugState.Flying(TurnDelay());
                    }
                    else
                    {
                        b.State = BugState.Flying(turnIn - dt);
                    }
                    break;
                }
                case BugStateKind.Hit:
                    b.State = b.State.Value + dt >= FreezeTime ? BugState.Falling : BugState.Hit(b.State.Value + dt);
                    break;
                case BugStateKind.Falling:
                    b.Y -= FallSpeed * dt;
                    if (b.Y < GrassTop - 18)
                    {
                        b.State = BugState.Gone(caught: true);
                        ev.Fell = true;
                    }
                    break;
                case BugStateKind.Escaping:
                    b.Y += EscapeSpeed * dt;
                    if (b.Y > Height + 30) b.State = BugState.Gone(caught: false);
                    break;
            }
            Bugs[i] = b;
        }
    }

    private void EndFlight(ref Events ev)
    {
        var caught = new List<BreakGame.Kind>();
        var lastX = Width / 2;
        for (var k = 0; k < Bugs.Count && Slot + k < Results.Count; k++)
        {
            var b = Bugs[k];
            var hit = b.State == BugState.Gone(caught: true);
            Results[Slot + k] = hit ? Result.Hit : Result.Miss;
            if (hit)
            {
                caught.Add(b.Kind);
                lastX = b.X;
            }
        }
        Slot += Bugs.Count;
        Bugs = new();
        if (caught.Count == 0)
        {
            CurrentPhase = Phase.Laugh(0);
            ev.Laugh = true;
        }
        else
        {
            CurrentPhase = Phase.Retrieve(0, Math.Min(Math.Max(lastX, 40), Width - 40), caught);
            ev.Retrieve = true;
        }
    }

    private void NextFlight(ref Events ev)
    {
        if (Slot >= BugsPerRound)
        {
            var passed = HitsThisRound >= Needed(Round);
            CurrentPhase = Phase.RoundEnd(0, passed);
            if (passed) ev.RoundPassed = true;
        }
        else
        {
            LaunchFlight();
        }
    }

    private void NextRound()
    {
        Round += 1;
        Results = Pending();
        Slot = 0;
        CurrentPhase = Phase.Banner(0);
    }

    private static double Hypot(double a, double b) => Math.Sqrt(a * a + b * b);

    // MARK: - The high score, one per game

    public static class Prefs
    {
        public static string Key(Mode mode) => mode == Mode.A ? "huntHighScoreA" : "huntHighScoreB";
        public static int HighScore(Mode mode, IPrefsStore d) => d.GetInt(Key(mode)) ?? 0;

        /// Records `score` if it beats the one kept for `mode`; true when it did.
        public static bool Record(int score, Mode mode, IPrefsStore d)
        {
            if (score <= HighScore(mode, d)) return false;
            d.SetInt(Key(mode), score);
            return true;
        }
    }
}
