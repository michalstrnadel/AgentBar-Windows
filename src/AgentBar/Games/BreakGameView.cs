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

/// The break game on screen: draws `BreakGame`, feeds it the keys, and runs its clock
/// — only while it is being played. Paused, closed or yielded, nothing ticks.
///
/// Left, the playfield; right, a narrow column with the score, the best, the wave,
/// the ships left, the tokens caught, and how to play. Everything is pixels from
/// `BreakGameArt` (art/break/*.png), drawn without smoothing.
public sealed class BreakGameView : IslandGameView
{
    public static readonly double FieldWidth = BreakGame.Width;
    public static readonly double ColumnX = FieldWidth + 14;

    public BreakGame Game = new((ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    private bool _left, _right;
    public bool NewHigh;
    private bool _recorded;
    private readonly IPrefsStore _prefs;

    // Pictures, from the embedded art; `pixel` is points per art pixel, as on macOS.
    private static BitmapSource? Ship => ArtCatalog.Get("break", "ship");
    private static IReadOnlyList<BitmapSource> BugFrames(BreakGame.Kind k) => ArtCatalog.Frames("break", k.ToString().ToLowerInvariant());
    private static IReadOnlyList<BitmapSource> Bursts => ArtCatalog.Frames("break", "burst");
    private static BitmapSource? TokenArt => ArtCatalog.Get("break", "token");

    /// Fixed once: the same sky every game, drifting unless motion is reduced.
    private static readonly (double X, double Y, double B)[] Stars = MakeStars();

    private static (double, double, double)[] MakeStars()
    {
        var r = new SplitMix64(7);
        return Enumerable.Range(0, 46)
            .Select(_ => (r.Unit() * FieldWidth, r.Unit() * BreakGame.Height, 0.25 + r.Unit() * 0.6)).ToArray();
    }

    private static Rect CloseRect => new(ColumnX, 10, 96, 22); // y up

    public BreakGameView(IPrefsStore? prefs = null)
        : base("Space Bugs: a small shooting game. Arrows move, Space fires, Escape closes.")
    {
        _prefs = prefs ?? new MemoryPrefs();
    }

    public override int Score => Game.Score;

    // MARK: - The clock

    protected override void OnPaused()
    {
        _left = false; _right = false;
        Game.Keys = default;
    }

    protected override void Tick(double dt)
    {
        if (Demo) Autopilot();
        Game.Keys = new BreakGame.Input(_left, _right);
        var ev = Game.Step(dt);
        if (ev.GameOver && !_recorded)
        {
            _recorded = true;
            NewHigh = BreakGame.Prefs.Record(Game.Score, _prefs);
            GameSounds.Play(GameSound.Over);
        }
        else if (ev.LostLife) GameSounds.Play(GameSound.Lost);
        else if (ev.Token) GameSounds.Play(GameSound.Token);
        else if (ev.Hits > 0) GameSounds.Play(GameSound.Hit);
    }

    /// The demo, and the offscreen render: the game plays itself.
    public void Autopilot()
    {
        if (Game.CurrentPhase == BreakGame.Phase.Ready) Game.Fire();
        var target = Game.Enemies.Count == 0 ? Game.PlayerX
            : Game.Enemies.MinBy(e => Math.Abs(e.X - Game.PlayerX)).X;
        _left = target < Game.PlayerX - 4;
        _right = target > Game.PlayerX + 4;
        if ((int)(Game.Clock * 10) % 3 == 0) Game.Fire();
    }

    /// Four moments side by side — the title, play, paused, game over — drawn
    /// offscreen to a PNG. No window, no keys.
    public static bool RenderForVerification(string path)
    {
        var d = new MemoryPrefs();
        BreakGameView View(Action<BreakGameView> setup)
        {
            var v = new BreakGameView(d) { Game = new BreakGame(42) };
            setup(v);
            return v;
        }
        void Run(BreakGameView v, double seconds)
        {
            for (var i = 0; i < (int)(seconds * 60); i++)
            {
                v.Autopilot();
                v.Game.Keys = new BreakGame.Input(v._left, v._right);
                v.Game.Step(1.0 / 60);
            }
        }
        return RenderStrip(path, new IslandGameView[]
        {
            View(_ => { }),
            View(v => Run(v, 7)),
            View(v => { Run(v, 4); v.Paused = true; }),
            View(v => { Run(v, 3); v.Game.Score = 4_370; v.Game.CurrentPhase = BreakGame.Phase.Over; v.NewHigh = true; }),
        });
    }

    // MARK: - Keys

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var k = e.Key;
        if (IsLeft(k)) _left = true;
        else if (IsRight(k)) _right = true;
        else if (k == Key.Space)
        {
            if (Paused) { OnWantsKeys?.Invoke(); Resume(); } else Game.Fire();
        }
        else if (IsReturn(k))
        {
            if (Game.CurrentPhase == BreakGame.Phase.Over) { NewHigh = false; _recorded = false; Game.Restart(); }
        }
        else if (k == Key.P)
        {
            if (Paused) Resume(); else Pause();
        }
        else if (k == Key.Escape) OnClose?.Invoke();
        else { base.OnKeyDown(e); return; }
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (IsLeft(e.Key)) _left = false;
        else if (IsRight(e.Key)) _right = false;
        else { base.OnKeyUp(e); return; }
        e.Handled = true;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        var p = YUp(e);
        e.Handled = true;
        if (CloseRect.Contains(p)) { OnClose?.Invoke(); return; }
        Focus();
        OnWantsKeys?.Invoke();
        if (Paused) Resume();
    }

    // MARK: - Drawing

    protected override void OnRender(DrawingContext dc)
    {
        var c = new PixelCanvas(dc, IslandSize.Height);
        // Its own black, not the island's: the column must read the same wherever
        // the view is drawn, offscreen included.
        c.Fill(0, 0, IslandSize.Width, IslandSize.Height, Brushes.Black);
        DrawField(c);
        DrawColumn(c);
    }

    private void DrawField(PixelCanvas c)
    {
        var fh = BreakGame.Height;
        c.PushClipRounded(0, 0, FieldWidth, fh, 8);
        c.Fill(0, 0, FieldWidth, fh, Paint.White(0.02));

        var drift = ReduceMotion ? 0 : Game.Clock * 18;
        foreach (var s in Stars)
        {
            var y = (s.Y - drift) % fh;
            c.Fill(s.X, y < 0 ? y + fh : y, 1, 1, Paint.White(1, Math.Round(s.B, 2)));
        }

        var beat = (int)(Game.Clock * 2.5) % 2;
        foreach (var e in Game.Enemies)
        {
            var frames = BugFrames(e.Kind);
            if (frames.Count == 0) continue;
            Centre(c, frames[beat % frames.Count], 2, e.X, e.Y);
        }
        foreach (var t in Game.DroppedTokens) Centre(c, TokenArt, 1.5, t.X, t.Y);
        foreach (var s in Game.Shots) c.Fill(s.X - 1, s.Y - 4, 2, 8, 0xf5c542);
        foreach (var s in Game.EnemyShots) c.Fill(s.X - 1, s.Y - 4, 2, 8, 0xe5534b);
        // Blinking while shielded, gone while it comes back.
        var blinkOff = Game.Shield > 0 && (int)(Game.Shield * 8) % 2 == 0;
        if (Game.Respawn == 0 && Game.CurrentPhase != BreakGame.Phase.Over && !blinkOff)
            Centre(c, Ship, 2, Game.PlayerX, BreakGame.PlayerY);
        var bursts = Bursts;
        if (bursts.Count > 0)
            foreach (var b in Game.Bursts)
                Centre(c, bursts[Math.Min(b.Age < 0.2 ? 0 : 1, bursts.Count - 1)], 3, b.X, b.Y, b.Big ? 1.5 : 1);
        c.Pop();

        var mid = FieldWidth / 2;
        var h = fh;
        switch (Game.CurrentPhase.Kind)
        {
            case BreakGame.PhaseKind.Ready:
                PixelFont.Banner(c, "SPACE BUGS", h * 0.42, 3, Paint.Rgb(0xd77757), mid);
                PixelFont.Banner(c, "SPACE TO START", h * 0.42 - 28, 2, Brushes.White, mid);
                break;
            case BreakGame.PhaseKind.Intro:
                PixelFont.Banner(c, $"WAVE {Game.Wave}", h * 0.42, 3, Paint.Rgb(0xf5c542), mid);
                break;
            case BreakGame.PhaseKind.Over:
                PixelFont.Banner(c, "GAME OVER", h * 0.5, 3, Paint.Rgb(0xe5534b), mid);
                PixelFont.Banner(c, $"{Game.Score}", h * 0.5 - 28, 2, Brushes.White, mid);
                if (NewHigh) PixelFont.Banner(c, "NEW HIGH SCORE!", h * 0.5 - 50, 2, Paint.Rgb(0xf5c542), mid);
                PixelFont.Banner(c, "RETURN PLAY AGAIN", h * 0.5 - 80, 1.5, Paint.White(0.6), mid);
                PixelFont.Banner(c, "ESC CLOSE", h * 0.5 - 96, 1.5, Paint.White(0.6), mid);
                break;
        }
        if (Paused)
        {
            c.Fill(0, 0, FieldWidth, h, Paint.White(0, 0.55));
            PixelFont.Banner(c, "PAUSED", h * 0.5, 3, Brushes.White, mid);
            PixelFont.Banner(c, "CLICK OR SPACE TO PLAY", h * 0.5 - 26, 1.5, Paint.White(0.7), mid);
        }
    }

    private void DrawColumn(PixelCanvas c)
    {
        var x = ColumnX;
        var y = BreakGame.Height - 30;
        var dim = Paint.White(0.5);
        void Stat(string label, string value, Brush color)
        {
            PixelFont.Text(c, label, x, y, 1.5, dim);
            y -= 22;
            PixelFont.Text(c, value, x, y, 3, color);
            y -= 30;
        }
        Stat("SCORE", $"{Game.Score}", Paint.Rgb(0xf5c542));
        Stat("HI", $"{Math.Max(BreakGame.Prefs.HighScore(_prefs), Game.Score)}", Brushes.White);
        Stat("WAVE", $"{Game.Wave}", Brushes.White);
        PixelFont.Text(c, "SHIPS", x, y, 1.5, dim);
        y -= 18;
        var mini = Ship;
        if (mini is not null)
            for (var i = 0; i < Math.Max(Game.Lives, 0); i++)
                c.Image(mini, x + i * 16, y - 2, 11, 7);
        y -= 26;
        Stat("TOKENS", $"{Game.Tokens}", Paint.Rgb(0xf08a2b));

        double hy = 92;
        foreach (var line in new[] { "< > MOVE", "SPACE FIRE", "P PAUSE", "ESC CLOSE" })
        {
            PixelFont.Text(c, line, x, hy, 1.5, Paint.White(0.42));
            hy -= 14;
        }
        var r = CloseRect;
        c.StrokeRounded(r.X + 0.5, r.Y + 0.5, r.Width - 1, r.Height - 1, 5, Paint.White(0.35), 1);
        var w = PixelFont.Width("CLOSE", 1.5);
        PixelFont.Text(c, "CLOSE", r.X + r.Width / 2 - w / 2, r.Y + r.Height / 2 - 4, 1.5, Paint.White(0.8));
    }

    // MARK: - Pieces

    /// `img` (one pixel per art pixel) at `pixel` points to a pixel, centred on (x, y).
    internal static void Centre(PixelCanvas c, BitmapSource? img, double pixel, double x, double y, double scale = 1)
    {
        if (img is null) return;
        double w = img.PixelWidth * pixel * scale, h = img.PixelHeight * pixel * scale;
        c.Image(img, Math.Round(x - w / 2, MidpointRounding.AwayFromZero), Math.Round(y - h / 2, MidpointRounding.AwayFromZero), w, h);
    }
}
