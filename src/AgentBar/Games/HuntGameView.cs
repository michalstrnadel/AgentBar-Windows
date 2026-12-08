using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AgentBar.Core.Games;
using AgentBar.Rendering;

namespace AgentBar.Games;

/// Bug Hunt on screen: draws `HuntGame`, turns clicks into shots, and runs its
/// clock only while it is played. Paused, closed or yielded, nothing ticks.
///
/// The field fills the island: sky, a tree, the tall grass the bugs rise out of
/// and the dog pops up from, and a dirt strip with the scoreboard (round and shells,
/// the hit bar, the score). Aim with the mouse (a crosshair over the field) or
/// with the arrows and Space; P pauses, Esc closes.
public sealed class HuntGameView : IslandGameView
{
    public HuntGame Game = new((ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    public bool NewHigh;
    /// Where the sight is: the pointer, or wherever the arrows moved it (y up).
    public Point Aim = new(HuntGame.Width / 2, 300);
    /// The arrows were used last: draw a sight, since the pointer is not it.
    public bool KeyAim;
    private readonly HashSet<Key> _keys = new();
    private bool _recorded;
    private readonly List<(double X, double Y, double Age)> _puffs = new();
    private double _autoCooldown;
    private readonly IPrefsStore _prefs;

    public override int Score => Game.Score;

    // MARK: - Pictures (art/hunt/*.png and art/break/*.png), and the points per art pixel each is drawn at

    private static BitmapSource? Fly(BreakGame.Kind k, int i) => ArtCatalog.Get("hunt", $"fly-{k.ToString().ToLowerInvariant()}", i);
    /// Seen from the front when a shot freezes it: Space Bugs' first wing beat.
    private static BitmapSource? Front(BreakGame.Kind k) => ArtCatalog.Get("break", k.ToString().ToLowerInvariant());
    private static BitmapSource? Hold(int i) => ArtCatalog.Get("hunt", "dogHold", i);
    private static BitmapSource? Laugh(int i) => ArtCatalog.Get("hunt", "dogLaugh", i);
    private static BitmapSource? Walk(int i) => ArtCatalog.Get("hunt", "dogWalk", i);
    private static BitmapSource? Sniff => ArtCatalog.Get("hunt", "dogSniff");
    private static BitmapSource? Tree => ArtCatalog.Get("hunt", "tree");
    private static BitmapSource? Bush => ArtCatalog.Get("hunt", "bush");
    private static BitmapSource? GrassEdge => ArtCatalog.Get("hunt", "grassEdge");
    private static BitmapSource? IconWhite => ArtCatalog.Get("hunt", "icon");
    private static BitmapSource? IconRed => ArtCatalog.Get("hunt", "iconRed");
    private static BitmapSource? Shell => ArtCatalog.Get("hunt", "shell");
    private static BitmapSource? Puff => ArtCatalog.Get("break", "burst");

    // MARK: - Hit areas (y up)

    private static Rect CloseRect => new(HuntGame.Width - 74, HuntGame.Height - 30, 64, 20);
    private static Rect TitleRect(HuntGame.Mode mode) => new(96, mode == HuntGame.Mode.A ? 250 : 216, 240, 28);

    public HuntGameView(IPrefsStore? prefs = null)
        : base("Bug Hunt: shoot the bugs as they fly. Aim with the pointer or the arrows, click or Space to shoot, Escape closes.")
    {
        _prefs = prefs ?? new MemoryPrefs();
    }

    // MARK: - The clock

    protected override void OnPaused() => _keys.Clear();

    protected override void Tick(double dt)
    {
        dt = Math.Min(dt, 0.05);
        if (Demo) Autopilot(dt);
        Advance(dt);
    }

    /// One frame: the sight, the game, the puffs, and the sounds for what happened.
    public void Advance(double dt)
    {
        var speed = 300 * dt;
        if (_keys.Contains(Key.Left)) Aim.X -= speed;
        if (_keys.Contains(Key.Right)) Aim.X += speed;
        if (_keys.Contains(Key.Up)) Aim.Y += speed;
        if (_keys.Contains(Key.Down)) Aim.Y -= speed;
        Aim.X = Math.Clamp(Aim.X, 0, HuntGame.Width);
        Aim.Y = Math.Clamp(Aim.Y, HuntGame.GroundTop, HuntGame.Height);
        for (var i = _puffs.Count - 1; i >= 0; i--)
        {
            var p = _puffs[i];
            if (p.Age + dt < 0.18) _puffs[i] = (p.X, p.Y, p.Age + dt); else _puffs.RemoveAt(i);
        }
        Play(Game.Step(dt));
    }

    private void Play(HuntGame.Events ev)
    {
        if (ev.GameOver && !_recorded)
        {
            _recorded = true;
            NewHigh = HuntGame.Prefs.Record(Game.Score, Game.GameMode, _prefs);
            GameSounds.Play(GameSound.Over);
        }
        else if (ev.Perfect) GameSounds.Play(GameSound.Perfect);
        else if (ev.RoundPassed) GameSounds.Play(GameSound.RoundClear);
        else if (ev.Hits > 0) GameSounds.Play(GameSound.Fall);
        else if (ev.FlyAway) GameSounds.Play(GameSound.FlyAway);
        else if (ev.Laugh) GameSounds.Play(GameSound.Laugh);
        else if (ev.Retrieve) GameSounds.Play(GameSound.Retrieve);
        else if (ev.Fell) GameSounds.Play(GameSound.Thump);
        else if (ev.Shot) GameSounds.Play(GameSound.Shot);
    }

    private void ShootAt(Point p)
    {
        if (Game.CurrentPhase.Kind != HuntGame.PhaseKind.Flight || Game.ShotsLeft <= 0) return;
        var ev = Game.Shoot(p.X, p.Y);
        if (ev.Shot) _puffs.Add((p.X, p.Y, 0));
        Play(ev);
        InvalidateVisual();
    }

    /// The demo, and the offscreen renders: the game plays itself — a hunter that
    /// tracks the nearest bug a little late and sometimes misses.
    public void Autopilot(double dt)
    {
        switch (Game.CurrentPhase.Kind)
        {
            case HuntGame.PhaseKind.Title:
                Game.Start(HuntGame.Mode.A);
                break;
            case HuntGame.PhaseKind.Flight:
            {
                _autoCooldown -= dt;
                var flying = Game.Bugs.Where(b => b.IsFlying).ToList();
                if (flying.Count == 0) return;
                var target = flying.MinBy(b => Hypot(b.X - Aim.X, b.Y - Aim.Y));
                var wobble = Math.Sin(Game.Clock * 5.3) * 14;
                double tx = target.X + wobble, ty = target.Y + Math.Cos(Game.Clock * 4.1) * 8;
                var d = Hypot(tx - Aim.X, ty - Aim.Y);
                var step = Math.Min(d, 330 * dt);
                if (d > 0)
                {
                    Aim.X += (tx - Aim.X) / d * step;
                    Aim.Y += (ty - Aim.Y) / d * step;
                }
                KeyAim = true;
                if (d < 10 && _autoCooldown <= 0 && Game.FlightClock > 1.4)
                {
                    _autoCooldown = 0.5;
                    ShootAt(Aim);
                }
                break;
            }
        }
    }

    // MARK: - Input

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var k = e.Key;
        switch (k)
        {
            case Key.Left or Key.Right or Key.Up or Key.Down:
                _keys.Add(k);
                KeyAim = true;
                break;
            case Key.Space:
                if (Paused) { OnWantsKeys?.Invoke(); Resume(); }
                else if (Game.CurrentPhase == HuntGame.Phase.Title) Begin(HuntGame.Mode.A);
                else if (Game.CurrentPhase.Kind == HuntGame.PhaseKind.Intro) Game.SkipIntro();
                else ShootAt(Aim);
                break;
            case Key.D1 or Key.NumPad1:
                if (Game.CurrentPhase == HuntGame.Phase.Title) Begin(HuntGame.Mode.A);
                break;
            case Key.D2 or Key.NumPad2:
                if (Game.CurrentPhase == HuntGame.Phase.Title) Begin(HuntGame.Mode.B);
                break;
            case Key.Return:
                if (Game.CurrentPhase == HuntGame.Phase.Over) { NewHigh = false; _recorded = false; Game.Restart(); }
                break;
            case Key.P:
                if (Paused) Resume(); else Pause();
                break;
            case Key.Escape:
                OnClose?.Invoke();
                break;
            default:
                base.OnKeyDown(e);
                return;
        }
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down) { _keys.Remove(e.Key); e.Handled = true; }
        else base.OnKeyUp(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = YUp(e);
        // A crosshair over the field, the arrow over the scoreboard.
        Cursor = p.Y > HuntGame.GroundTop ? Cursors.Cross : Cursors.Arrow;
        if (p.Y > HuntGame.GroundTop)
        {
            Aim = p;
            KeyAim = false;
        }
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        var p = YUp(e);
        e.Handled = true;
        if (CloseRect.Contains(p)) { OnClose?.Invoke(); return; }
        Focus();
        OnWantsKeys?.Invoke();
        if (Paused) { Resume(); return; }
        switch (Game.CurrentPhase.Kind)
        {
            case HuntGame.PhaseKind.Title:
                if (TitleRect(HuntGame.Mode.A).Contains(p)) Begin(HuntGame.Mode.A);
                else if (TitleRect(HuntGame.Mode.B).Contains(p)) Begin(HuntGame.Mode.B);
                break;
            case HuntGame.PhaseKind.Intro:
                Game.SkipIntro();
                break;
            case HuntGame.PhaseKind.Flight when p.Y > HuntGame.GroundTop:
                Aim = p;
                KeyAim = false;
                ShootAt(p);
                break;
        }
    }

    private void Begin(HuntGame.Mode mode)
    {
        NewHigh = false;
        _recorded = false;
        Game.Start(mode);
        InvalidateVisual();
    }

    // MARK: - Drawing

    protected override void OnRender(DrawingContext dc)
    {
        var c = new PixelCanvas(dc, IslandSize.Height);
        double w = HuntGame.Width, h = HuntGame.Height;
        c.PushClipRounded(0, 0, w, h, 8);
        c.Fill(0, 0, w, h, Game.SkyAlarmed ? HuntGameArt.SkyAlarmed : HuntGameArt.Sky);
        Place(c, Tree, 6, 2, HuntGame.GrassTop - 40);

        DrawBugs(c);
        DrawDog(c, front: false);
        DrawGrass(c);
        DrawDog(c, front: true);
        foreach (var p in _puffs) BreakGameView.Centre(c, Puff, 2, p.X, p.Y, 1 + p.Age * 3);
        DrawBoard(c);
        if (KeyAim && Game.CurrentPhase == HuntGame.Phase.Flight) DrawSight(c);
        DrawClose(c);
        DrawOverlays(c, w / 2, h);
        c.Pop();
    }

    private void DrawBugs(PixelCanvas c)
    {
        foreach (var b in Game.Bugs)
        {
            switch (b.State.Kind)
            {
                case HuntGame.BugStateKind.Flying:
                case HuntGame.BugStateKind.Escaping:
                {
                    var escaping = b.State.Kind == HuntGame.BugStateKind.Escaping;
                    var rate = escaping ? 18.0 : 11.0;
                    var frame = new[] { 0, 1, 2, 1 }[(int)(Game.Clock * rate) % 4];
                    var img = Fly(b.Kind, frame);
                    // Facing left: the right-facing picture, mirrored.
                    if (b.Vx < 0 && !escaping)
                    {
                        c.PushMirror(Math.Round(b.X));
                        BreakGameView.Centre(c, img, 3, Math.Round(b.X), b.Y);
                        c.Pop();
                    }
                    else
                    {
                        BreakGameView.Centre(c, img, 3, b.X, b.Y);
                    }
                    break;
                }
                case HuntGame.BugStateKind.Hit:
                    BreakGameView.Centre(c, Front(b.Kind), 3.6, b.X, b.Y);
                    break;
                case HuntGame.BugStateKind.Falling:
                {
                    // Upside down, and spinning on the way down: the picture flips side to side.
                    var flip = (int)(Game.Clock * 12) % 2 == 0;
                    UpsideDown(c, Front(b.Kind), 3.6, b.X, b.Y, mirror: flip);
                    break;
                }
            }
        }
    }

    /// `img` turned upside down (the art flipped top to bottom), centred on (x, y).
    private static void UpsideDown(PixelCanvas c, BitmapSource? img, double pixel, double x, double y, bool mirror = false,
                                   bool bottomAligned = false)
    {
        if (img is null) return;
        double w = img.PixelWidth * pixel, h = img.PixelHeight * pixel;
        var left = Math.Round(x - w / 2);
        var by = bottomAligned ? Math.Round(y) : Math.Round(y - h / 2);
        var r = c.R(left, by, w, h);
        c.Dc.PushTransform(new ScaleTransform(mirror ? -1 : 1, -1, r.X + r.Width / 2, r.Y + r.Height / 2));
        c.Dc.DrawImage(img, r);
        c.Dc.Pop();
    }

    /// The dog: in front of the grass while he walks in, behind it when he pops up.
    private void DrawDog(PixelCanvas c, bool front)
    {
        var grass = HuntGame.GrassTop;
        var p = Game.CurrentPhase;
        switch (p.Kind)
        {
            case HuntGame.PhaseKind.Intro:
            {
                var t = p.T;
                double walkEnd = 1.3, sniffEnd = 1.9;
                var groundY = HuntGame.GroundTop + 6;
                if (t < walkEnd && front)
                {
                    var x = -30 + t / walkEnd * 210;
                    Bottom(c, Walk((int)(t * 7) % 2), 3.5, x, groundY);
                }
                else if (t < sniffEnd && front)
                {
                    var bob = (int)(t * 6) % 2 == 0 ? 0 : 2;
                    Bottom(c, Sniff, 3.5, 180, groundY - bob);
                }
                else if (t >= sniffEnd)
                {
                    // The jump: up in front of the grass, down behind it.
                    var k = (t - sniffEnd) / (HuntGame.IntroTime - sniffEnd);
                    var y = groundY + Math.Sin(k * Math.PI) * 70 - Math.Max(0, k - 0.5) * 80;
                    var falling = k > 0.5;
                    if (falling != front) Bottom(c, Walk(0), 3.5, 180 + k * 30, y);
                }
                break;
            }
            case HuntGame.PhaseKind.Retrieve when !front:
            {
                var y = grass - 64 + PopUp(p.T, HuntGame.RetrieveTime) * 50;
                var kinds = p.Kinds ?? Array.Empty<BreakGame.Kind>();
                var img = Hold(kinds.Count > 1 ? 1 : 0);
                if (img is null) return;
                Bottom(c, img, 4, p.X, y);
                // Held up by the raised paws (one, or both for two).
                var paws = kinds.Count == 1 ? new[] { 38.0 } : new[] { -42.0, 38.0 };
                for (var i = 0; i < Math.Min(2, kinds.Count); i++)
                    UpsideDown(c, Front(kinds[i]), 2.8, p.X + paws[i], y + 62, bottomAligned: true);
                break;
            }
            case HuntGame.PhaseKind.Laugh when !front:
            {
                var y = grass - 64 + PopUp(p.T, HuntGame.LaughTime) * 50;
                var frame = (int)(p.T * 8) % 2;
                Bottom(c, Laugh(frame), 4, HuntGame.Width / 2, y + frame * 2);
                break;
            }
            case HuntGame.PhaseKind.Over when !front:
            {
                var frame = (int)(Game.Clock * 8) % 2;
                Bottom(c, Laugh(frame), 4, HuntGame.Width / 2, grass - 14 + frame * 2);
                break;
            }
        }
    }

    /// 0 → 1 → 0 over `length`: up quickly, hold, down quickly.
    private static double PopUp(double t, double length)
    {
        const double edge = 0.3;
        if (t < edge) return t / edge;
        if (t > length - edge) return Math.Max(0, (length - t) / edge);
        return 1;
    }

    private void DrawGrass(PixelCanvas c)
    {
        var top = HuntGame.GrassTop;
        c.Fill(0, HuntGame.GroundTop, HuntGame.Width, top - 20 - HuntGame.GroundTop, HuntGameArt.Grass);
        var edge = GrassEdge;
        if (edge is not null)
        {
            double tw = edge.PixelWidth * 3, th = edge.PixelHeight * 3;
            for (double x = 0; x < HuntGame.Width; x += tw) c.Image(edge, x, top - th, tw, th);
        }
        Place(c, Bush, 4, HuntGame.Width - 104, top - 14);
    }

    private void DrawBoard(PixelCanvas c)
    {
        var gt = HuntGame.GroundTop;
        c.Fill(0, 0, HuntGame.Width, gt, HuntGameArt.Dirt);
        c.Fill(0, gt - 3, HuntGame.Width, 3, HuntGameArt.DirtDark);

        void Box(double x, double y, double w, double h) => c.FillRounded(x, y, w, h, 4, Paint.White(0, 0.82));
        var label = Paint.Rgb(0x8cd959); // sRGB (0.55, 0.85, 0.35)
        // Round and shells.
        Box(8, 8, 76, 38);
        PixelFont.Text(c, $"R={Game.Round}", 14, 32, 2, label);
        for (var i = 0; i < HuntGame.ShotsPerFlight && i < Game.ShotsLeft; i++) Place(c, Shell, 2, 16 + i * 12, 12);
        PixelFont.Text(c, "SHOT", 52, 14, 1.5, label);
        // The hit bar: sorted at the round's end, the hits to the left.
        Box(92, 8, 222, 38);
        PixelFont.Text(c, "HIT", 98, 32, 2, label);
        var shown = Game.Results.ToList();
        var blinkHits = false;
        if (Game.CurrentPhase.Kind == HuntGame.PhaseKind.RoundEnd)
        {
            var t = Game.CurrentPhase.T;
            if (t > 0.6) shown = shown.Where(r => r == HuntGame.Result.Hit).Concat(shown.Where(r => r != HuntGame.Result.Hit)).ToList();
            blinkHits = t > 0.6 && (int)(t * 6) % 2 == 0;
        }
        var inFlight = Game.CurrentPhase == HuntGame.Phase.Flight;
        for (var i = 0; i < shown.Count; i++)
        {
            var x = 98 + i * 21.0;
            var flightSlot = inFlight && i >= Game.Slot && i < Game.Slot + HuntGame.BugsPerFlight(Game.GameMode);
            if (flightSlot && (int)(Game.Clock * 4) % 2 == 0) continue;
            var red = shown[i] == HuntGame.Result.Hit && !blinkHits;
            Place(c, red ? IconRed : IconWhite, 2, x, 13);
        }
        // Under the bar: how many this round needs.
        for (var i = 0; i < HuntGame.Needed(Game.Round); i++) c.Fill(98 + i * 21.0, 10, 14, 2, 0x6aa8ff);
        // The score.
        Box(322, 8, 102, 38);
        var digits = Math.Min(Game.Score, 999_999).ToString("000000");
        PixelFont.Text(c, digits, 330, 28, 2.5, Brushes.White);
        PixelFont.Text(c, "SCORE", 330, 13, 1.5, label);
    }

    private void DrawSight(PixelCanvas c)
    {
        double x = Math.Round(Aim.X, MidpointRounding.AwayFromZero), y = Math.Round(Aim.Y, MidpointRounding.AwayFromZero);
        foreach (var (dx, dy, w, h) in new[] { (-11.0, -1.0, 7.0, 2.0), (4.0, -1.0, 7.0, 2.0), (-1.0, -11.0, 2.0, 7.0), (-1.0, 4.0, 2.0, 7.0) })
            c.Fill(x + dx, y + dy, w, h, Brushes.White);
        c.StrokeEllipse(x - 8, y - 8, 16, 16, Brushes.White, 1.5);
    }

    private static void DrawClose(PixelCanvas c)
    {
        var r = CloseRect;
        c.FillRounded(r.X, r.Y, r.Width, r.Height, 4, Paint.White(0, 0.45));
        PixelFont.Banner(c, "CLOSE", r.Y + r.Height / 2 - 4, 1.5, Brushes.White, r.X + r.Width / 2);
    }

    private static void Panel(PixelCanvas c, double x, double y, double w, double h)
        => c.FillRounded(x, y, w, h, 6, Paint.White(0, 0.78));

    private void DrawOverlays(PixelCanvas c, double mid, double h)
    {
        var amber = Paint.Rgb(0xf5c542);
        var orange = Paint.Rgb(0xd77757);
        var dim = Paint.White(0.7);
        switch (Game.CurrentPhase.Kind)
        {
            case HuntGame.PhaseKind.Title:
                Panel(c, 56, 140, 320, 250);
                PixelFont.Banner(c, "BUG HUNT", 340, 5, orange, mid);
                foreach (var mode in new[] { HuntGame.Mode.A, HuntGame.Mode.B })
                {
                    var r = TitleRect(mode);
                    var text = mode == HuntGame.Mode.A ? "GAME A  1 BUG" : "GAME B  2 BUGS";
                    PixelFont.Banner(c, text, r.Y + r.Height / 2 - 5, 2.5, Brushes.White, mid);
                }
                int topA = HuntGame.Prefs.HighScore(HuntGame.Mode.A, _prefs), topB = HuntGame.Prefs.HighScore(HuntGame.Mode.B, _prefs);
                PixelFont.Banner(c, $"TOP SCORE A={topA}  B={topB}", 184, 1.5, Paint.Rgb(0x8fd14f), mid);
                PixelFont.Banner(c, "CLICK A GAME OR PRESS 1 OR 2", 160, 1.5, dim, mid);
                break;
            case HuntGame.PhaseKind.Banner:
                Panel(c, mid - 80, 270, 160, 56);
                PixelFont.Banner(c, "ROUND", 304, 2.5, Brushes.White, mid);
                PixelFont.Banner(c, $"{Game.Round}", 280, 3, amber, mid);
                break;
            case HuntGame.PhaseKind.Flight when Game.SkyAlarmed:
                Panel(c, mid - 80, 280, 160, 34);
                PixelFont.Banner(c, "FLY AWAY", 292, 2.5, Brushes.White, mid);
                break;
            case HuntGame.PhaseKind.Perfect:
                Panel(c, mid - 110, 260, 220, 66);
                PixelFont.Banner(c, "PERFECT!!", 300, 3, amber, mid);
                PixelFont.Banner(c, $"{HuntGame.PerfectBonus(Game.Round)}", 272, 2.5, Brushes.White, mid);
                break;
            case HuntGame.PhaseKind.Over:
                Panel(c, mid - 120, 220, 240, 140);
                PixelFont.Banner(c, "GAME OVER", 326, 3, Paint.Rgb(0xe5534b), mid);
                PixelFont.Banner(c, $"{Game.Score}", 298, 2.5, Brushes.White, mid);
                if (NewHigh) PixelFont.Banner(c, "NEW HIGH SCORE!", 274, 2, amber, mid);
                PixelFont.Banner(c, "RETURN PLAY AGAIN", 248, 1.5, dim, mid);
                PixelFont.Banner(c, "ESC CLOSE", 232, 1.5, dim, mid);
                break;
        }
        if (Paused)
        {
            c.Fill(0, 0, HuntGame.Width, h, Paint.White(0, 0.55));
            PixelFont.Banner(c, "PAUSED", h * 0.5, 3, Brushes.White, mid);
            PixelFont.Banner(c, "CLICK OR SPACE TO PLAY", h * 0.5 - 26, 1.5, dim, mid);
        }
    }

    // MARK: - Pieces

    /// Bottom-centred on (x, y).
    private static void Bottom(PixelCanvas c, BitmapSource? img, double pixel, double x, double y)
    {
        if (img is null) return;
        double w = img.PixelWidth * pixel, h = img.PixelHeight * pixel;
        c.Image(img, Math.Round(x - w / 2, MidpointRounding.AwayFromZero), Math.Round(y, MidpointRounding.AwayFromZero), w, h);
    }

    /// Bottom-left at (x, y).
    private static void Place(PixelCanvas c, BitmapSource? img, double pixel, double x, double y)
    {
        if (img is null) return;
        c.Image(img, x, y, img.PixelWidth * pixel, img.PixelHeight * pixel);
    }

    private static double Hypot(double a, double b) => Math.Sqrt(a * a + b * b);

    // MARK: - Looking at it without a panel

    /// Seven moments side by side — the title, the dog's walk-in, a flight, a hit,
    /// the dog holding the catch, a fly-away laugh, and game over — drawn offscreen.
    public static bool RenderForVerification(string path)
    {
        var d = new MemoryPrefs();
        HuntGameView View(Action<HuntGameView> setup)
        {
            var v = new HuntGameView(d) { Game = new HuntGame(7) };
            setup(v);
            v.KeyAim = true;
            return v;
        }
        void Run(HuntGameView v, Func<HuntGame, bool> done, double limit = 60)
        {
            var t = 0.0;
            while (!done(v.Game) && t < limit)
            {
                v.Autopilot(1.0 / 60);
                v.Advance(1.0 / 60);
                t += 1.0 / 60;
            }
        }
        return RenderStrip(path, new IslandGameView[]
        {
            View(_ => { }),
            View(v => { v.Game.Start(HuntGame.Mode.A); for (var i = 0; i < 50; i++) v.Advance(1.0 / 60); }),
            View(v => { v.Game.Start(HuntGame.Mode.B); Run(v, g => g.CurrentPhase == HuntGame.Phase.Flight && g.FlightClock > 0.9); }),
            View(v =>
            {
                v.Game.Start(HuntGame.Mode.A);
                Run(v, g => g.CurrentPhase == HuntGame.Phase.Flight && g.FlightClock > 0.7);
                if (v.Game.Bugs.Count > 0) v.Game.Shoot(v.Game.Bugs[0].X, v.Game.Bugs[0].Y);
                v.Advance(0.2);
            }),
            View(v => Run(v, g => g.CurrentPhase.Kind == HuntGame.PhaseKind.Retrieve && g.CurrentPhase.T > 0.6)),
            View(v =>
            {
                v.Game.Start(HuntGame.Mode.A);
                Run(v, g => g.CurrentPhase == HuntGame.Phase.Flight && g.FlightClock > 0.5);
                for (var i = 0; i < 3; i++) v.Game.Shoot(1, 460);
                v.Advance(0.4);
            }),
            View(v => { v.Game.Start(HuntGame.Mode.A); v.Game.Score = 12_400; v.Game.CurrentPhase = HuntGame.Phase.Over; v.NewHigh = true; }),
        });
    }
}
