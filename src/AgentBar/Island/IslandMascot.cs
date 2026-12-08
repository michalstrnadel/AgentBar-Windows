using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using AgentBar.Core.Mascot;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;
using AgentBar.Core.Usage;
using AgentBar.Rendering;
using AgentBar.Surfaces;
using Reaction = AgentBar.Core.Mascot.MascotPersonality.Pokes.Reaction;

namespace AgentBar.Island;

/// The island's mascot with a little life in it (macOS `IslandMascot`): Clawd's eyes
/// follow the pointer and blink, look toward the window of a session waiting on you,
/// he breathes while asleep and waves once at launch, a mark in the open panel reacts
/// when it is clicked, and a long task finishing gets a sparkle (a comeback, confetti)
/// in the pill. Island-only by construction — it decorates the frames `MascotRenderer`
/// hands the island's sink and owns the island's mark views; the tray's sink never
/// passes through here (CLAUDE.md, rule 2).
///
/// It keeps no timer running. The gaze, the blink and the breathing ride the
/// controller's existing 0.12 s pointer poll and do nothing but compare numbers when
/// there is nothing to draw; the squish, the dizzy beat and the sparkle are WPF
/// animations, gone when they finish. The one timer is the launch hello's, about a
/// second long, once per launch, stopped when the wave ends. The decisions are
/// `MascotPersonality`'s, the pixel work `MascotEyes`'.
///
/// The picture the sink hands over is already composed (`MascotImage.Compose`), so
/// which frame it shows is read off the renderer's plan, and a decorated frame is
/// composed again the same way.
public sealed class IslandMascot
{
    public static IslandMascot Shared { get; } = new();

    /// The renderer whose plan says what the pill shows. Set when the island starts.
    public MascotRenderer? Renderer { get; set; }

    private readonly MascotPersonality.Gaze _gaze = new();
    private readonly MascotPersonality.Blink _blink = new(Clock + 4);
    private readonly MascotPersonality.Celebrations _celebrations = new();
    private readonly Comeback _comebacks = new();
    private readonly Dictionary<string, MascotPersonality.Pokes> _pokes = new();
    private MascotPersonality.Pupil _pupil = MascotPersonality.Pupil.Ahead;
    private bool _closed;
    /// Any session working means the walk cycle owns the mark, and the walk's first
    /// frame IS the resting frame — decorating it would make the eyes jump once per stride.
    private bool _working;
    /// Someone waits on the person; the eyes may look even while another session
    /// works, because the pill then shows the raised hand.
    private bool _waiting;
    /// Once per launch, not per island: the island is stopped and started again when
    /// the presentation changes, and that is not a new launch.
    private static readonly MascotPersonality.Greeting Greeting = new();
    private int? _waveStep;
    private DispatcherTimer? _waveTimer;
    /// The frame of the sleep loop last handed out while the pill shows Clawd asleep;
    /// the poll compares against it to know when the next breath is due.
    private int? _sleepStep;
    /// How full Clawd's backpack is: the context of the Claude session the pill shows.
    private ContextGauge.Level _pack = ContextGauge.Level.Hidden;
    /// A finish hops the mark for a quarter of a second (`IconAnimator`); the frames of
    /// that hop are left as they are.
    private MascotPlan? _lastPlan;
    private double _hopUntil;

    /// What a session's work has earned in the pill on this tick.
    public enum Cue { None, Sparkle, Confetti }

    private static double Clock => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    /// The switch in Settings ▸ General, and never with Windows' animations off (the
    /// Reduce Motion equivalent).
    public static bool Plays => MascotPersonality.Plays(
        SurfacePrefs.Shared.GetBool(MascotPersonality.Prefs.Key) ?? false, !SystemParameters.ClientAreaAnimation);

    /// Store tick. Says whether the pill should sparkle or throw confetti — the caller
    /// still decides whether the pill is there to do it.
    public Cue Observe(IReadOnlyList<Session> sessions)
    {
        _working = sessions.Any(s => s.State.IsWorking());
        _waiting = sessions.Any(s => s.State.WaitsOnHuman());
        var live = sessions.Select(s => s.Id).ToHashSet();
        foreach (var gone in _pokes.Keys.Where(k => !live.Contains(k)).ToList()) _pokes.Remove(gone);
        // The first Claude session in the store's order is the one the mark shows.
        _pack = sessions.FirstOrDefault(s => s.AgentId == "claude") is { } c
            ? ContextGauge.LevelOf(c.ContextPercent, ContextTrend.Shared.ForecastFor(c))
            : ContextGauge.Level.Hidden;
        // Observed whether or not it plays, so switching it on mid-turn measures the
        // turn from when it actually started.
        var now = Clock;
        var fire = _celebrations.Observe(
            sessions.Select(s => new MascotPersonality.Celebrations.Sample(s.Id, s.State.ToMascot(), s.Decayed)), now);
        var earned = _comebacks.Observe(sessions.Select(s => new Comeback.Sample(s.Id, s.Signals.Comeback)), Session.UnixNow());
        if (!Plays) return Cue.None;
        // A comeback outranks a finish on the same tick: it is the rarer one.
        if (earned.Any(id => _celebrations.Allow(id, now))) return Cue.Confetti;
        return fire ? Cue.Sparkle : Cue.None;
    }

    /// Pointer poll. Every point is on screen in DIPs, y down. `mark` is the pill's
    /// mark, or null when the pill is not showing it (hidden, open, flashing) — then
    /// the eyes rest. `target` is the window of a session waiting on the person
    /// (`SessionWindow`): with the pointer not worth a look, the eyes go there
    /// instead. True when what the mark should look like changed.
    public bool Look((double X, double Y) pointer, (double X, double Y)? mark, (double X, double Y)? target = null)
    {
        // Asleep, he breathes on the same poll — no timer of his own.
        if (_sleepStep is { } step && mark is not null && Plays && Crab.Shared is { } crab
            && crab.SleepStep(Clock) != step)
            return true;
        var before = (_pupil, _closed);
        if (mark is { } m && Plays && (!_working || _waiting) && Crab.Shared is not null)
        {
            var now = Clock;
            var held = _pupil;
            // y up, as the decisions count it.
            _pupil = _gaze.Follow(pointer.X - m.X, m.Y - pointer.Y, pointer, now);
            if (_pupil == MascotPersonality.Pupil.Ahead && target is { } t)
                _pupil = MascotPersonality.Gaze.Toward(t.X - m.X, m.Y - t.Y, held);
            _closed = _blink.Closed(now);
        }
        else
        {
            Rest();
        }
        return before != (_pupil, _closed);
    }

    /// Eyes ahead and open, now — the pill is about to stop being the mascot's (a
    /// flash takes it over), and it should come back looking the way it left.
    public void Rest()
    {
        _gaze.Rest();
        _pupil = MascotPersonality.Pupil.Ahead;
        _closed = false;
    }

    /// The picture the island should draw in place of `composed`. Only Clawd's own
    /// frames are ever changed: the bare resting mark (eyes, the wave), the raised hand
    /// (eyes), asleep (breathing) — and any frame of his carries the backpack while the
    /// context is filling. Everything else passes through untouched.
    public ImageSource? Decorate(ImageSource? composed)
    {
        _sleepStep = null;
        if (composed is null || Renderer?.Driver.Plan is not { } plan) return composed;
        var now = Clock;
        if (!ReferenceEquals(plan, _lastPlan))
        {
            _lastPlan = plan;
            if (plan.Hop) _hopUntil = now + 0.35;
        }
        var hopping = now < _hopUntil;
        var clawd = plan.AgentId == "claude" && plan.Kind != MascotPlanKind.Multi;
        if (!clawd) return composed;
        var mono = IconColor.System(SurfacePrefs.Shared);
        BitmapSource? raw = null;
        if (Plays && Crab.Shared is { } crab)
        {
            if (plan.Kind == MascotPlanKind.Resting && plan.Asleep && !plan.Sad && crab.Sleeping(now) is { } sleeping)
            {
                _sleepStep = sleeping.Step;
                raw = sleeping.Frame;
            }
            else if (plan.Kind == MascotPlanKind.Waiting && plan.Scene is ClawdScene.Approve or ClawdScene.Ask)
            {
                if (_pupil != MascotPersonality.Pupil.Ahead || _closed)
                    raw = crab.HandVariant(plan.Scene.Value, _pupil, _closed);
            }
            else if (plan.Kind == MascotPlanKind.Resting && !plan.Asleep && !plan.Sad && !_working && !hopping)
            {
                // Mid-wave the wave owns the mark: the driver's frames and the pointer
                // poll both come through here, and either would put the resting frame back.
                if (_waveStep is { } w && crab.Wave() is { } frames && w < frames.Count) raw = frames[w];
                else if (_pupil != MascotPersonality.Pupil.Ahead || _closed) raw = crab.Variant(_pupil, _closed);
            }
        }
        var image = raw is null ? composed : MascotImage.Compose(raw, plan.Dot, mono);
        if (_pack == ContextGauge.Level.Hidden || hopping || FrameSize(plan, raw) is not { } size) return image;
        return Backpacked(image, size, mono);
    }

    /// The pixel size of the Clawd frame `plan` shows — what `IconAnimator` drew — so
    /// the backpack lands on his back inside the composed square.
    private (int W, int H)? FrameSize(MascotPlan plan, BitmapSource? raw)
    {
        if (raw is not null) return (raw.PixelWidth, raw.PixelHeight);
        ClawdScene? scene = plan.Kind switch
        {
            MascotPlanKind.Working => Renderer?.Driver.SceneFor("claude"),
            MascotPlanKind.Still => plan.Scene,
            MascotPlanKind.Waiting => plan.Scene,
            _ => plan.Asleep ? ClawdScene.Sleep : plan.Sad ? ClawdScene.Sad : null,
        };
        var sprite = SpriteCatalog.For("claude");
        BitmapSource? frame = scene is { } s && s != ClawdScene.Walk && s.Reel() is not null
            ? ArtCatalog.Get("clawd-scene", s.ArtKey(), 0)
            : (plan.Kind == MascotPlanKind.Working ? sprite.Loop.FirstOrDefault() : sprite.Resting) as BitmapSource;
        return frame is null ? null : (frame.PixelWidth, frame.PixelHeight);
    }

    private ImageSource Backpacked(ImageSource composed, (int W, int H) frame, bool mono)
    {
        if (composed is not BitmapSource bmp) return composed;
        var px = Pixels.Of(bmp);
        // Where `MascotImage.Compose` put the frame: scaled to fit, centred.
        double box = px.Width, scale = Math.Min(box / frame.W, box / frame.H);
        double w = frame.W * scale, h = frame.H * scale;
        var ink = mono ? Pixels.Argb(SystemColors.ControlLightLightColor) : (uint?)null;
        var packed = MascotEyes.Backpack(px, _pack, ((box - w) / 2, (px.Height - h) / 2, w, h), ink);
        return Pixels.ToBitmap(packed);
    }

    // MARK: - Hello

    /// The launch's one chance at a hello — see `MascotPersonality.Greeting`. Only
    /// Clawd's bare resting mark waves. True when the wave started; `redraw` is called
    /// for each frame and once more when it is over, and from then on nothing is left
    /// running.
    public bool Greet(bool pillVisible, bool collapsed, bool flashing, Action redraw)
    {
        var go = Greeting.Consider(Plays, pillVisible, collapsed, flashing, _working);
        if (!go || _waveTimer is not null || Renderer?.Driver.Plan is not { } plan
            || plan.Kind != MascotPlanKind.Resting || plan.AgentId != "claude" || plan.Asleep || plan.Sad
            || Crab.Shared?.Wave() is not { } frames)
            return false;
        _waveStep = 0;
        redraw();
        _waveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(MascotPersonality.Greeting.FrameLength) };
        _waveTimer.Tick += (_, _) =>
        {
            if (_waveStep is not { } step) { EndGreeting(); return; }
            if (step + 1 < frames.Count) _waveStep = step + 1;
            else EndGreeting();
            redraw();
        };
        _waveTimer.Start();
        return true;
    }

    /// Stop a wave where it is — the island is going away.
    public void EndGreeting()
    {
        _waveTimer?.Stop();
        _waveTimer = null;
        _waveStep = null;
    }

    // MARK: - Pokes

    /// Wire a row's mark for pokes, and pick up a reaction that was still playing on
    /// the row this one replaces — rows are rebuilt on every store tick, which while an
    /// agent works is about once a second.
    public void Attach(IslandMascotView view, string sessionId)
    {
        if (!Plays) { view.OnPoke = null; return; }
        view.OnPoke = () =>
        {
            if (!_pokes.TryGetValue(sessionId, out var p)) _pokes[sessionId] = p = new MascotPersonality.Pokes();
            return p.Poke(Clock);
        };
        if (_pokes.TryGetValue(sessionId, out var pokes) && pokes.Current(Clock) is { } playing)
            view.Play(playing.Reaction, playing.Elapsed);
    }

    /// Clawd's resting mark, where his eyes are, and every variant drawn so far. Nine
    /// pupils × open/shut is the most there can be, plus the hands' and the wave.
    private sealed class Crab
    {
        private static readonly Lazy<Crab?> Instance = new(Make);
        public static Crab? Shared => Instance.Value;

        private readonly PixelImage _rest;
        private readonly MascotEyes.Eyes _eyes;
        private readonly int _step;
        private readonly MascotEyes.Claw? _claw;
        private IReadOnlyList<BitmapSource>? _wave;
        private readonly IReadOnlyList<BitmapSource> _sleep;
        private readonly double _fps;
        private readonly Dictionary<string, BitmapSource> _cache = new();
        private readonly Dictionary<ClawdScene, (PixelImage Px, MascotEyes.Eyes? Eyes)> _hands = new();

        private Crab(PixelImage rest, MascotEyes.Eyes eyes, IReadOnlyList<BitmapSource> sleep, double fps)
        {
            _rest = rest;
            _eyes = eyes;
            _step = MascotEyes.StepFor(rest);
            _claw = MascotEyes.FindClaw(rest);
            _sleep = sleep;
            _fps = fps;
        }

        private static Crab? Make()
        {
            var sprite = SpriteCatalog.For("claude");
            if (sprite.Resting is not BitmapSource resting) return null;
            var px = Pixels.Of(resting);
            if (MascotEyes.Find(px) is not { } eyes) return null;
            // The sleep loop as `IconAnimator` would play it: the reel's rhythm, pose by pose.
            var sleep = new List<BitmapSource>();
            if (ClawdScene.Sleep.Reel() is { } reel)
                for (var i = 0; i < reel.Rhythm.Count; i++)
                    if (ArtCatalog.Get("clawd-scene", ClawdScene.Sleep.ArtKey(), ClawdScene.Sleep.PoseAt(i) ?? 0) is { } f)
                        sleep.Add(f);
            return new Crab(px, eyes, sleep, Math.Max(1, sprite.Fps));
        }

        public BitmapSource Variant(MascotPersonality.Pupil pupil, bool closed)
        {
            var key = $"{pupil.Dx}|{pupil.Dy}|{closed}";
            if (_cache.TryGetValue(key, out var hit)) return hit;
            var made = Pixels.ToBitmap(MascotEyes.Redraw(_rest, _eyes, pupil, closed, _step));
            _cache[key] = made;
            return made;
        }

        /// A raised-hand still with its eyes moved; null when its eyes cannot be found,
        /// and then it is left as drawn.
        public BitmapSource? HandVariant(ClawdScene scene, MascotPersonality.Pupil pupil, bool closed)
        {
            if (!_hands.TryGetValue(scene, out var hand))
            {
                var still = ArtCatalog.Get("clawd-scene", scene.ArtKey(), 0);
                var px = still is null ? null : Pixels.Of(still);
                hand = (px!, px is null ? null : MascotEyes.Find(px));
                _hands[scene] = hand;
            }
            if (hand.Eyes is not { } eyes) return null;
            var key = $"{scene}|{pupil.Dx}|{pupil.Dy}|{closed}";
            if (_cache.TryGetValue(key, out var hit)) return hit;
            var made = Pixels.ToBitmap(MascotEyes.Redraw(hand.Px, eyes, pupil, closed, MascotEyes.StepFor(hand.Px)));
            _cache[key] = made;
            return made;
        }

        /// The hello, drawn once. Null when no claw was found — then there is no wave,
        /// and nothing else changes.
        public IReadOnlyList<BitmapSource>? Wave()
        {
            if (_wave is not null) return _wave;
            if (_claw is null || MascotEyes.WaveFrames(_rest, _claw) is not { } frames) return null;
            _wave = frames.Select(Pixels.ToBitmap).ToList();
            return _wave;
        }

        /// Which frame of the sleep loop plays at `time`.
        public int? SleepStep(double time) => _sleep.Count == 0 ? null : (int)(time * _fps) % _sleep.Count;

        public (BitmapSource Frame, int Step)? Sleeping(double time) =>
            SleepStep(time) is { } step ? (_sleep[step], step) : null;
    }
}

/// WPF bitmaps to and from Core's `PixelImage` (BGRA, straight alpha).
internal static class Pixels
{
    public static PixelImage Of(BitmapSource source)
    {
        var bmp = source.Format == PixelFormats.Bgra32 ? source : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var img = new PixelImage(bmp.PixelWidth, bmp.PixelHeight);
        bmp.CopyPixels(img.Bgra, bmp.PixelWidth * 4, 0);
        return img;
    }

    public static BitmapSource ToBitmap(PixelImage img)
    {
        var bmp = BitmapSource.Create(img.Width, img.Height, 96, 96, PixelFormats.Bgra32, null, img.Bgra, img.Width * 4);
        bmp.Freeze();
        return bmp;
    }

    public static uint Argb(Color c) => (uint)(c.A << 24 | c.R << 16 | c.G << 8 | c.B);
}

/// A mark on the island that can move without being redrawn (macOS
/// `IslandMascotView`): the image sits under a transform anchored at its feet, so a
/// squish squashes towards the floor and a wobble rocks on it, and an overlay above it
/// holds the stars. Draws exactly what an `Image` did when nothing is playing.
///
/// With `OnPoke` set it takes the click for itself — the mark is something to poke,
/// not a second way to jump to the session, and the rest of the row still jumps.
/// Without it (personality off, animations off) the click goes on to the row as it
/// always did.
public sealed class IslandMascotView : Grid
{
    private static readonly Color Gold = Color.FromRgb(0xFF, 0xDB, 0x66);

    private readonly Image _image = new();
    private readonly Canvas _overlay = new() { IsHitTestVisible = false, ClipToBounds = false };
    private readonly ScaleTransform _scale = new();
    private readonly RotateTransform _rotate = new();
    private readonly TranslateTransform _move = new();
    /// A reaction handed over before this view had a size — kept as the moment it
    /// started, so it resumes at the right point once laid out.
    private (Reaction Reaction, DateTime Since)? _pending;

    public Func<Reaction?>? OnPoke { get; set; }

    public IslandMascotView()
    {
        _image.RenderTransformOrigin = new Point(0.5, 1);
        _image.RenderTransform = new TransformGroup { Children = { _scale, _rotate, _move } };
        Children.Add(_image);
        Children.Add(_overlay);
        MouseLeftButtonDown += (_, e) => { if (OnPoke is not null) e.Handled = true; };
        MouseLeftButtonUp += (_, e) =>
        {
            if (OnPoke is null) return;
            e.Handled = true;
            if (OnPoke() is { } r) Play(r, 0);
        };
        SizeChanged += (_, _) =>
        {
            if (_pending is not { } p || ActualWidth <= 0) return;
            _pending = null;
            var elapsed = (DateTime.UtcNow - p.Since).TotalSeconds;
            if (elapsed < MascotPersonality.Pokes.Length(p.Reaction)) Play(p.Reaction, elapsed);
        };
    }

    public ImageSource? Source
    {
        get => _image.Source;
        set { _image.Source = value; FitImage(); }
    }

    /// The mark's height in points (macOS draws the mark at its own size, centred in
    /// the box, `.scaleNone`): the width follows the picture, so a wide sprite keeps
    /// its scale and spills past a narrow box instead of shrinking into a sliver.
    /// NaN fills the box as before.
    public double MarkHeight
    {
        get => _markHeight;
        set { _markHeight = value; FitImage(); }
    }
    private double _markHeight = double.NaN;

    private void FitImage()
    {
        if (double.IsNaN(_markHeight) || _image.Source is not BitmapSource b || b.PixelHeight == 0)
        {
            _image.Width = _image.Height = double.NaN;
            _image.Margin = new Thickness(0);
            _image.Stretch = Stretch.Uniform;
            return;
        }
        var h = _markHeight;
        var w = Math.Round(h * b.PixelWidth / b.PixelHeight);
        // A cap on the width (the pill's, where several agents' marks stand side by
        // side) shrinks the whole picture rather than letting it push the words out.
        if (!double.IsInfinity(MaxWidth) && w > MaxWidth) { h = Math.Round(h * MaxWidth / w); w = MaxWidth; }
        _image.Stretch = Stretch.Fill;
        _image.Height = h;
        _image.Width = w;
        _image.HorizontalAlignment = HorizontalAlignment.Center;
        _image.VerticalAlignment = VerticalAlignment.Center;
        // Negative side margins let it overhang a narrower box without the layout
        // clip cutting it off.
        var spill = double.IsNaN(Width) ? 0 : Math.Min(0, (Width - w) / 2);
        _image.Margin = new Thickness(spill, 0, spill, 0);
    }

    /// How wide the mark is drawn, in points (0 with no picture).
    public double MarkWidth => double.IsNaN(_image.Width) ? (double.IsNaN(Width) ? 0 : Width) : _image.Width;

    private Rect Mark => new(0, 0, ActualWidth, ActualHeight);

    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    private static DoubleAnimationUsingKeyFrames Keys(double length, double[] values, double[] times, double begin = 0)
    {
        var a = new DoubleAnimationUsingKeyFrames { Duration = S(length), BeginTime = S(begin) };
        for (var i = 0; i < values.Length; i++)
            a.KeyFrames.Add(new LinearDoubleKeyFrame(values[i], KeyTime.FromPercent(times[i])));
        return a;
    }

    private static double[] Even(int n) => Enumerable.Range(0, n).Select(i => (double)i / (n - 1)).ToArray();

    // MARK: - Pokes

    /// Start a reaction `elapsed` seconds in — 0 for a fresh poke, more for one carried
    /// over from the row this view replaced. A view with no size yet holds it and
    /// starts it once laid out: the stars are placed from where the mark sits.
    public void Play(Reaction reaction, double elapsed)
    {
        if (ActualWidth <= 0)
        {
            _pending = (reaction, DateTime.UtcNow - S(elapsed));
            return;
        }
        var length = MascotPersonality.Pokes.Length(reaction);
        var begin = -elapsed;
        if (reaction == Reaction.Squish)
        {
            var times = new[] { 0, 0.2, 0.5, 0.75, 1 };
            _scale.BeginAnimation(ScaleTransform.ScaleXProperty, Keys(length, new[] { 1, 1.18, 0.9, 1.04, 1 }, times, begin));
            _scale.BeginAnimation(ScaleTransform.ScaleYProperty, Keys(length, new[] { 1, 0.78, 1.12, 0.97, 1 }, times, begin));
        }
        else
        {
            var degrees = new[] { 0, 0.22, -0.22, 0.16, -0.16, 0.08, 0 }.Select(r => r * 180 / Math.PI).ToArray();
            _rotate.BeginAnimation(RotateTransform.AngleProperty, Keys(length, degrees, Even(7), begin));
            OrbitStars(begin, length);
        }
    }

    /// Two little stars circling over its head — the cartoon's own shorthand for
    /// dizzy. A flattened ring, so the orbit reads as going round, not up and down.
    private void OrbitStars(double begin, double length)
    {
        var mark = Mark;
        var spin = new RotateTransform(0, 8, 8);
        var spinner = new Canvas { Width = 16, Height = 16, RenderTransform = spin };
        foreach (var dx in new[] { -6.0, 6.0 })
            spinner.Children.Add(Star(4, Gold, 8 + dx, 8));
        var ring = new Canvas
        {
            Width = 16, Height = 16, Opacity = 0, Children = { spinner },
            RenderTransform = new ScaleTransform(1, 0.35, 8, 8),
        };
        Canvas.SetLeft(ring, mark.Width / 2 - 8);
        Canvas.SetTop(ring, -15);
        _overlay.Children.Add(ring);
        spin.BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(0, -720, S(length)) { BeginTime = S(begin) });
        var fade = Keys(length, new[] { 0, 1, 1, 0.0 }, new[] { 0, 0.15, 0.75, 1 }, begin);
        ring.BeginAnimation(OpacityProperty, fade);
        After(Math.Max(0, begin + length) + 0.05, () => _overlay.Children.Remove(ring));
    }

    private void After(double seconds, Action then)
    {
        var t = new DispatcherTimer { Interval = S(seconds) };
        t.Tick += (_, _) => { t.Stop(); then(); };
        t.Start();
    }

    // MARK: - Arrivals and finishes

    /// A new request just arrived: the mascot comes in from the side with it and
    /// lands, a hop and a settle — the pill saying "this one is new" without opening
    /// anything.
    public void CarryIn()
    {
        if (ActualWidth <= 0) return;
        // Eased out, like the macOS group: each segment decelerates into its key.
        var slide = new DoubleAnimationUsingKeyFrames { Duration = S(0.45) };
        foreach (var (value, at) in new[] { (16.0, 0.0), (-2.0, 0.7), (0.0, 1.0) })
            slide.KeyFrames.Add(new EasingDoubleKeyFrame(value, KeyTime.FromPercent(at), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        var hop = Keys(0.45, new[] { 0, -5, 0, -1.5, 0 }, new[] { 0, 0.35, 0.7, 0.85, 1 });
        _move.BeginAnimation(TranslateTransform.XProperty, slide);
        _move.BeginAnimation(TranslateTransform.YProperty, hop);
    }

    /// The finish, in the pill: a few stars blink up around the mark and are gone
    /// inside a second. No hop of its own — the renderer already hops the mark on every
    /// finish, and a second hop stacked on that one would jump it out of the pill.
    public void Celebrate()
    {
        var mark = Mark;
        if (mark.Width <= 0) return;
        // Around the head and shoulders, staggered so they read as twinkling rather
        // than as one flash.
        var spots = new (double X, double Y, double Size, double Delay)[]
        {
            (mark.Left - 3, mark.Top + 2, 5, 0.00),
            (mark.Right + 3, mark.Top + 1, 6, 0.12),
            (mark.Right + 5, mark.Height / 2 + 2, 4, 0.26),
            (mark.Left - 5, mark.Height / 2 + 3, 4, 0.38),
        };
        var stars = new List<UIElement>();
        foreach (var spot in spots)
        {
            var star = Star(spot.Size, Gold, spot.X, spot.Y);
            star.Opacity = 0;
            var grow = new ScaleTransform(0.2, 0.2, spot.X, spot.Y);
            star.RenderTransform = grow;
            _overlay.Children.Add(star);
            var scale = Keys(0.55, new[] { 0.2, 1.15, 0.5 }, new[] { 0, 0.5, 1 }, spot.Delay);
            grow.BeginAnimation(ScaleTransform.ScaleXProperty, scale);
            grow.BeginAnimation(ScaleTransform.ScaleYProperty, scale);
            star.BeginAnimation(OpacityProperty, Keys(0.55, new[] { 0, 1, 0.0 }, new[] { 0, 0.5, 1 }, spot.Delay));
            stars.Add(star);
        }
        After(1.0, () => { foreach (var s in stars) _overlay.Children.Remove(s); });
    }

    /// The comeback (`Comeback`): Clawd hops, and two dozen flat 2-point squares in his
    /// own colours burst up from the mark and fall past it, gone in 0.9 s. Plain
    /// shapes, nothing glowing — the sparkle's way, a little bigger, because this one
    /// was earned.
    public const double ConfettiLength = 0.9;
    public const int ConfettiPieces = 24;

    public void Confetti()
    {
        var mark = Mark;
        if (mark.Width <= 0) return;
        _move.BeginAnimation(TranslateTransform.YProperty,
            Keys(0.5, new[] { 0, -5, 0, -2, 0.0 }, new[] { 0, 0.3, 0.6, 0.8, 1 }));
        uint[] palette = { 0xd77757, 0xf5c542, 0x8ab4f8, 0x3fa34d, 0xf2f2f2 };
        var pieces = new List<UIElement>();
        for (var i = 0; i < ConfettiPieces; i++)
        {
            // Spread evenly across a fan rather than at random: the same burst every
            // time, and no two pieces on top of each other.
            var t = (double)i / (ConfettiPieces - 1);
            var dx = (t - 0.5) * 2 * (mark.Width * 0.9 + 6);
            double rise = 4 + (i * 7) % 6, fall = 6 + (i * 5) % 8;
            var rgb = palette[i % palette.Length];
            var piece = new Rectangle
            {
                Width = 2, Height = 2, Opacity = 0,
                Fill = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)),
            };
            double sx = mark.Width / 2, sy = 2;
            var delay = (i % 4) * 0.03;
            var x = new DoubleAnimationUsingKeyFrames { Duration = S(ConfettiLength), BeginTime = S(delay) };
            x.KeyFrames.Add(new LinearDoubleKeyFrame(sx, KeyTime.FromPercent(0)));
            x.KeyFrames.Add(new EasingDoubleKeyFrame(sx + dx * 0.55, KeyTime.FromPercent(0.35), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
            x.KeyFrames.Add(new EasingDoubleKeyFrame(sx + dx, KeyTime.FromPercent(1), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
            var y = new DoubleAnimationUsingKeyFrames { Duration = S(ConfettiLength), BeginTime = S(delay) };
            y.KeyFrames.Add(new LinearDoubleKeyFrame(sy, KeyTime.FromPercent(0)));
            y.KeyFrames.Add(new EasingDoubleKeyFrame(sy - rise, KeyTime.FromPercent(0.35), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
            y.KeyFrames.Add(new EasingDoubleKeyFrame(mark.Height * 0.6 + fall, KeyTime.FromPercent(1), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
            var opacity = Keys(ConfettiLength, new[] { 1, 1, 0.0 }, new[] { 0, 0.7, 1 }, delay);
            Canvas.SetLeft(piece, sx);
            Canvas.SetTop(piece, sy);
            _overlay.Children.Add(piece);
            piece.BeginAnimation(Canvas.LeftProperty, x);
            piece.BeginAnimation(Canvas.TopProperty, y);
            piece.BeginAnimation(OpacityProperty, opacity);
            pieces.Add(piece);
        }
        After(ConfettiLength + 0.2, () => { foreach (var p in pieces) _overlay.Children.Remove(p); });
    }

    /// A four-pointed star: a plus whose arms taper, which at four to six points is
    /// what reads as a twinkle rather than a blob. Centred on (`x`, `y`).
    private static Path Star(double size, Color color, double x, double y)
    {
        double r = size / 2, w = Math.Max(0.6, size / 6);
        var points = new[]
        {
            new Point(0, -r), new Point(w, -w), new Point(r, 0), new Point(w, w),
            new Point(0, r), new Point(-w, w), new Point(-r, 0), new Point(-w, -w),
        }.Select(p => new Point(p.X + x, p.Y + y)).ToList();
        var figure = new PathFigure { StartPoint = points[0], IsClosed = true, IsFilled = true };
        figure.Segments.Add(new PolyLineSegment(points.Skip(1), true));
        return new Path { Data = new PathGeometry(new[] { figure }), Fill = new SolidColorBrush(color) };
    }
}
