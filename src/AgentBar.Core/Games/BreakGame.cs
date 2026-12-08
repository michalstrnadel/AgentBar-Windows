namespace AgentBar.Core.Games;

/// **Space Bugs**, one of Take a break's two games: a small Galaxian-like shooter
/// that runs inside the island when the person asks for it from the island's ⋯ menu
/// — and steps aside the moment an agent needs them (`Yields(before:now:)`). Clawd
/// is the ship; the formation is bugs.
///
/// This is the whole game as a value: state, `Step(dt)`, nothing else. No WPF, no
/// clock and no randomness of its own — time comes in as `dt` and chance from a
/// seeded generator — so a test can play it frame by frame and know what happens.
/// `BreakGameView` draws it and feeds it keys; the island host decides when it is
/// on screen.
///
/// Coordinates are points in the playfield, origin bottom-left, y up.
public sealed class BreakGame
{
    // MARK: - Shape of the field

    public const double Width = 296;
    public const double Height = 470;
    public const int Columns = 8;
    public const double CellWidth = 32;
    public const double CellHeight = 24;
    public const double FormationTop = Height - 56;
    public const double Sway = 16;

    public const double PlayerY = 26;
    public static readonly (double W, double H) PlayerSize = (22.0, 14.0);
    public static readonly (double W, double H) EnemySize = (20.0, 14.0);
    public static readonly (double W, double H) ShotSize = (2.0, 8.0);
    public static readonly (double W, double H) TokenSize = (10.0, 10.0);

    public const double PlayerSpeed = 170;
    public const double ShotSpeed = 380;
    public const int MaxShots = 2;
    public const int StartLives = 3;
    public const double RespawnDelay = 1.2;
    public const double Invulnerable = 1.6;
    public const double WaveIntro = 1.6;
    public const double TokenChance = 0.25;
    public const int TokenValue = 100;

    // MARK: - Things on the field

    public enum Kind { Drone, Wasp, Boss }

    /// Points in formation; a diver is worth twice as much.
    public static int Points(Kind kind) => kind switch
    {
        Kind.Drone => 30,
        Kind.Wasp => 50,
        _ => 80,
    };

    public enum MotionKind { Formation, Diving, Returning }

    /// In formation; swooping down towards where the ship was, `Age` seconds in;
    /// or off the bottom, coming back in from the top to its slot.
    public readonly record struct Motion(MotionKind Kind, double Age = 0, double FromX = 0, double FromY = 0,
                                         double Side = 0, IReadOnlyList<double>? FiresAt = null)
    {
        public static readonly Motion Formation = new(MotionKind.Formation);
        public static readonly Motion Returning = new(MotionKind.Returning);
        public static Motion Diving(double age, double fromX, double fromY, double side, IReadOnlyList<double> firesAt)
            => new(MotionKind.Diving, age, fromX, fromY, side, firesAt);

        public bool IsDiving => Kind == MotionKind.Diving;

        public bool Equals(Motion other)
            => Kind == other.Kind && Age == other.Age && FromX == other.FromX && FromY == other.FromY
               && Side == other.Side
               && (FiresAt ?? Array.Empty<double>()).SequenceEqual(other.FiresAt ?? Array.Empty<double>());

        public override int GetHashCode() => HashCode.Combine(Kind, Age, FromX, FromY, Side);
    }

    public record struct Enemy(int Id, Kind Kind, int Row, int Column, double X, double Y, Motion Motion);

    public record struct Shot(double X, double Y, double Vy);

    public record struct Token(double X, double Y);

    public record struct Burst(double X, double Y, double Age = 0, bool Big = false);

    public enum PhaseKind
    {
        /// Before the first shot: the title over the formation.
        Ready,
        Playing,
        /// The banner between waves.
        Intro,
        Over,
    }

    public readonly record struct Phase(PhaseKind Kind, double Left = 0)
    {
        public static readonly Phase Ready = new(PhaseKind.Ready);
        public static readonly Phase Playing = new(PhaseKind.Playing);
        public static readonly Phase Over = new(PhaseKind.Over);
        public static Phase Intro(double left) => new(PhaseKind.Intro, left);
    }

    /// What `Step` was told the keys are doing.
    public record struct Input(bool Left = false, bool Right = false);

    /// What happened in one step, for sound and nothing else.
    public record struct Events
    {
        public int Hits;
        public bool LostLife;
        public bool GameOver;
        public bool Token;
        public bool WaveCleared;
    }

    // MARK: - State

    public Phase CurrentPhase = Phase.Ready;
    public int Wave = 1;
    public int Score;
    public int Lives = StartLives;
    public int Tokens;
    public double PlayerX = Width / 2;
    /// Seconds until the ship is back after a hit; 0 while it is on the field.
    public double Respawn;
    /// Seconds the ship cannot be hit for after it came back.
    public double Shield;
    public List<Enemy> Enemies;
    public List<Shot> Shots = new();
    public List<Shot> EnemyShots = new();
    public List<Token> DroppedTokens = new();
    public List<Burst> Bursts = new();
    /// Seconds since the wave began: drives the formation's sway.
    public double Clock;
    public double DiveIn = 2.5;
    public Input Keys;
    public SplitMix64 Rng;

    public BreakGame(ulong seed = 0x5eed)
    {
        Rng = new SplitMix64(seed);
        Enemies = Formation();
    }

    // MARK: - Difficulty

    /// How much harder each wave is, capped so wave 12 is not a wall.
    public double Pace => Math.Min(1 + (Wave - 1) * 0.15, 2.2);
    public double SwaySpeed => 1.1 * Pace;
    public double DiveGap => Math.Max(0.9, 3.0 / Pace);
    public double DiveSpeed => 120 * Pace;
    public double EnemyShotSpeed => 190 * Math.Min(Pace, 1.8);
    public int DiversAtOnce => Wave >= 3 ? 2 : 1;

    // MARK: - The formation

    /// Four rows: four bosses in the middle of the top one, then wasps, then two of
    /// drones — Galaxian's colour bands.
    public static List<Enemy> Formation()
    {
        var output = new List<Enemy>();
        var id = 0;
        for (var row = 0; row < 4; row++)
        {
            var kind = row == 0 ? Kind.Boss : row == 1 ? Kind.Wasp : Kind.Drone;
            for (var column = 0; column < Columns; column++)
            {
                if (row == 0 && column is < 2 or > 5) continue;
                var (x, y) = Slot(row, column, 0);
                output.Add(new Enemy(id, kind, row, column, x, y, Motion.Formation));
                id++;
            }
        }
        return output;
    }

    /// Where a slot is at a moment: the grid, centred, swaying side to side.
    public static (double X, double Y) Slot(int row, int column, double clock, double swaySpeed = 1.1)
    {
        var left = (Width - Columns * CellWidth) / 2 + CellWidth / 2;
        var offset = Math.Sin(clock * swaySpeed) * Sway;
        return (left + column * CellWidth + offset, FormationTop - row * CellHeight);
    }

    // MARK: - Commands

    /// Space: the first press starts the game; after that, a shot if one is free.
    public void Fire()
    {
        switch (CurrentPhase.Kind)
        {
            case PhaseKind.Ready:
                CurrentPhase = Phase.Playing;
                break;
            case PhaseKind.Playing:
                if (Respawn != 0 || Shots.Count >= MaxShots) return;
                Shots.Add(new Shot(PlayerX, PlayerY + PlayerSize.H / 2, ShotSpeed));
                break;
        }
    }

    /// Return on the game-over screen: a fresh game, same generator.
    public void Restart()
    {
        var fresh = new BreakGame();
        CurrentPhase = Phase.Playing;
        Wave = fresh.Wave;
        Score = fresh.Score;
        Lives = fresh.Lives;
        Tokens = fresh.Tokens;
        PlayerX = fresh.PlayerX;
        Respawn = fresh.Respawn;
        Shield = fresh.Shield;
        Enemies = fresh.Enemies;
        Shots = new();
        EnemyShots = new();
        DroppedTokens = new();
        Bursts = new();
        Clock = fresh.Clock;
        DiveIn = fresh.DiveIn;
        Keys = default;
        // Rng kept: the dice are the one thing that carries over.
    }

    // MARK: - Time

    public Events Step(double raw)
    {
        var ev = new Events();
        var dt = Math.Min(Math.Max(raw, 0), 0.05);
        if (!(dt > 0)) return ev;
        Bursts = Bursts.Select(b => b with { Age = b.Age + dt }).Where(b => b.Age < 0.4).ToList();
        switch (CurrentPhase.Kind)
        {
            case PhaseKind.Ready:
            case PhaseKind.Over:
                Clock += dt;
                SettleFormation();
                return ev;
            case PhaseKind.Intro:
                Clock += dt;
                SettleFormation();
                var left = CurrentPhase.Left;
                CurrentPhase = left - dt <= 0 ? Phase.Playing : Phase.Intro(left - dt);
                return ev;
        }
        Clock += dt;
        MoveShip(dt);
        MoveShots(dt);
        MoveEnemies(dt);
        ScheduleDives(dt);
        MoveTokens(dt, ref ev);
        Collide(ref ev);
        if (Enemies.Count == 0)
        {
            ev.WaveCleared = true;
            Wave += 1;
            Enemies = Formation();
            Shots = new();
            EnemyShots = new();
            Clock = 0;
            DiveIn = 2.0;
            CurrentPhase = Phase.Intro(WaveIntro);
        }
        return ev;
    }

    private void MoveShip(double dt)
    {
        if (Respawn > 0)
        {
            Respawn = Math.Max(0, Respawn - dt);
            if (Respawn == 0) { Shield = Invulnerable; PlayerX = Width / 2; }
            return;
        }
        Shield = Math.Max(0, Shield - dt);
        var dir = (Keys.Right ? 1.0 : 0) - (Keys.Left ? 1.0 : 0);
        var half = PlayerSize.W / 2;
        PlayerX = Math.Min(Math.Max(PlayerX + dir * PlayerSpeed * dt, half), Width - half);
    }

    private void MoveShots(double dt)
    {
        Shots = Shots.Select(s => s with { Y = s.Y + s.Vy * dt }).Where(s => s.Y < Height + 10).ToList();
        EnemyShots = EnemyShots.Select(s => s with { Y = s.Y + s.Vy * dt }).Where(s => s.Y > -10).ToList();
    }

    private void SettleFormation()
    {
        for (var i = 0; i < Enemies.Count; i++)
        {
            var e = Enemies[i];
            if (e.Motion.Kind != MotionKind.Formation) continue;
            var (x, y) = Slot(e.Row, e.Column, Clock, SwaySpeed);
            Enemies[i] = e with { X = x, Y = y };
        }
    }

    private void MoveEnemies(double dt)
    {
        for (var i = 0; i < Enemies.Count; i++)
        {
            var e = Enemies[i];
            var (sx, sy) = Slot(e.Row, e.Column, Clock, SwaySpeed);
            switch (e.Motion.Kind)
            {
                case MotionKind.Formation:
                    e.X = sx;
                    e.Y = sy;
                    break;
                case MotionKind.Diving:
                {
                    var m = e.Motion;
                    var firesAt = (m.FiresAt ?? Array.Empty<double>()).ToList();
                    var a = m.Age + dt;
                    // A swoop: out to one side, then down across the field.
                    e.X = Math.Min(Math.Max(m.FromX + m.Side * 70 * Math.Sin(a * 2.2), 8), Width - 8);
                    e.Y = m.FromY - DiveSpeed * a + 30 * Math.Sin(Math.Min(a, 0.7) * Math.PI / 0.7);
                    if (firesAt.Count > 0 && a >= firesAt[0])
                    {
                        firesAt.RemoveAt(0);
                        EnemyShots.Add(new Shot(e.X, e.Y - EnemySize.H / 2, -EnemyShotSpeed));
                    }
                    if (e.Y < -20)
                    {
                        e.Motion = Motion.Returning;
                        e.Y = Height + 20;
                        e.X = sx;
                    }
                    else
                    {
                        e.Motion = Motion.Diving(a, m.FromX, m.FromY, m.Side, firesAt);
                    }
                    break;
                }
                case MotionKind.Returning:
                {
                    var dy = sy - e.Y;
                    var step = 160 * dt;
                    if (Math.Abs(dy) <= step)
                    {
                        e.Motion = Motion.Formation;
                        e.X = sx;
                        e.Y = sy;
                    }
                    else
                    {
                        e.Y += dy > 0 ? step : -step;
                        e.X += (sx - e.X) * Math.Min(1, dt * 4);
                    }
                    break;
                }
            }
            Enemies[i] = e;
        }
    }

    private void ScheduleDives(double dt)
    {
        DiveIn -= dt;
        if (DiveIn > 0) return;
        DiveIn = DiveGap * (0.7 + 0.6 * Rng.Unit());
        var idle = Enumerable.Range(0, Enemies.Count).Where(i => Enemies[i].Motion.Kind == MotionKind.Formation).ToList();
        if (idle.Count == 0) return;
        for (var n = 0; n < Math.Min(DiversAtOnce, idle.Count); n++)
        {
            var candidates = Enumerable.Range(0, Enemies.Count)
                .Where(i => Enemies[i].Motion.Kind == MotionKind.Formation).ToList();
            if (candidates.Count == 0) break;
            var i = candidates[(int)(Rng.Unit() * candidates.Count) % candidates.Count];
            var side = Enemies[i].X < PlayerX ? 1.0 : -1.0;
            var shots = 1 + (Rng.Unit() < 0.4 ? 1 : 0);
            var times = new List<double>(shots);
            for (var s = 0; s < shots; s++) times.Add(0.5 + s * 0.55 + Rng.Unit() * 0.3);
            Enemies[i] = Enemies[i] with { Motion = Motion.Diving(0, Enemies[i].X, Enemies[i].Y, side, times) };
        }
    }

    private void MoveTokens(double dt, ref Events ev)
    {
        DroppedTokens = DroppedTokens.Select(t => t with { Y = t.Y - 90 * dt }).Where(t => t.Y > -10).ToList();
        if (Respawn != 0) return;
        var caught = DroppedTokens.Where(t => Overlaps(t.X, t.Y, TokenSize, PlayerX, PlayerY, PlayerSize)).ToList();
        if (caught.Count == 0) return;
        DroppedTokens.RemoveAll(t => caught.Contains(t));
        Tokens += caught.Count;
        Score += caught.Count * TokenValue;
        ev.Token = true;
    }

    private void Collide(ref Events ev)
    {
        // Our shots against the bugs.
        var spent = new HashSet<int>();
        var killed = new HashSet<int>();
        for (var si = 0; si < Shots.Count; si++)
        {
            var s = Shots[si];
            foreach (var e in Enemies)
            {
                if (killed.Contains(e.Id)) continue;
                if (!Overlaps(s.X, s.Y, ShotSize, e.X, e.Y, EnemySize)) continue;
                spent.Add(si);
                killed.Add(e.Id);
                var diving = e.Motion.IsDiving;
                Score += Points(e.Kind) * (diving ? 2 : 1);
                Bursts.Add(new Burst(e.X, e.Y));
                ev.Hits += 1;
                if (diving && Rng.Unit() < TokenChance) DroppedTokens.Add(new Token(e.X, e.Y));
                break;
            }
        }
        Shots = Shots.Where((_, i) => !spent.Contains(i)).ToList();
        Enemies.RemoveAll(e => killed.Contains(e.Id));

        // Theirs, and the divers themselves, against the ship.
        if (Respawn != 0 || Shield != 0) return;
        var hitByShot = EnemyShots.FindIndex(s => Overlaps(s.X, s.Y, ShotSize, PlayerX, PlayerY, PlayerSize));
        var rammed = Enemies.FindIndex(e => Overlaps(e.X, e.Y, EnemySize, PlayerX, PlayerY, PlayerSize));
        if (hitByShot < 0 && rammed < 0) return;
        if (hitByShot >= 0) EnemyShots.RemoveAt(hitByShot);
        if (rammed >= 0)
        {
            Bursts.Add(new Burst(Enemies[rammed].X, Enemies[rammed].Y));
            Enemies.RemoveAt(rammed);
        }
        Bursts.Add(new Burst(PlayerX, PlayerY, Big: true));
        Lives -= 1;
        ev.LostLife = true;
        if (Lives <= 0)
        {
            Lives = 0;
            CurrentPhase = Phase.Over;
            ev.GameOver = true;
        }
        else
        {
            Respawn = RespawnDelay;
            EnemyShots = new();
        }
    }

    public static bool Overlaps(double ax, double ay, (double W, double H) a, double bx, double by, (double W, double H) b)
        => Math.Abs(ax - bx) * 2 < a.W + b.W && Math.Abs(ay - by) * 2 < a.H + b.H;

    // MARK: - Yielding to work

    /// Whether something that waits on the person turned up since `before` was
    /// taken: a request, or a session asking. Only something **new** — what was
    /// already waiting when the break began was the person's to leave for later.
    public static bool Yields(IReadOnlySet<string> before, IReadOnlySet<string> now)
        => now.Any(k => !before.Contains(k));

    // MARK: - The high score

    public static class Prefs
    {
        public const string Key = "breakGameHighScore";
        public static int HighScore(IPrefsStore d) => d.GetInt(Key) ?? 0;

        /// Records `score` if it beats the one kept; true when it did.
        public static bool Record(int score, IPrefsStore d)
        {
            if (score <= HighScore(d)) return false;
            d.SetInt(Key, score);
            return true;
        }
    }
}
