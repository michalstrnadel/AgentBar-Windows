using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AgentBar.Core.Games;

namespace AgentBar.Games;

/// What a game asks to hear. Whoever owns sound (SoundCenter on macOS) subscribes;
/// with nobody subscribed the games are silent, which is also the default there.
public static class GameSounds
{
    public static event Action<GameSound>? Requested;
    internal static void Play(GameSound sound) => Requested?.Invoke(sound);
}

/// The furniture every break view shares, so the contract (`IIslandGame`, CLAUDE.md
/// rule 2) is kept in one place:
/// - a `FrameworkElement` of the island's size that draws itself in `OnRender`;
/// - its clock is a `GameClock` driven by `CompositionTarget.Rendering`, subscribed
///   only while it runs — closed, paused or yielded, nothing ticks;
/// - it takes the keyboard (`Focusable`) and gives it back on Esc or Close;
/// - it pauses the moment its window is deactivated (the panel losing the key).
public abstract class IslandGameView : FrameworkElement, IIslandGame
{
    public static readonly Size IslandSize = new(GameChoices.Size.Width, GameChoices.Size.Height);

    /// `breakGameDemo` on macOS: the game plays itself, so nobody has to send keys
    /// into a session to see it played. Here an environment variable, set by hand.
    public static bool Demo { get; } = Environment.GetEnvironmentVariable("AGENTBAR_GAME_DEMO") == "1";

    protected readonly GameClock Clock = new();
    private bool _subscribed;
    private Window? _window;

    /// Paused by a click elsewhere, by `P`, or because work came in.
    public bool Paused { get; protected set; }

    public abstract int Score { get; }
    /// Esc, or the view's Close: the island takes it from here.
    public Action? OnClose { get; set; }
    /// The view was clicked while paused: it wants the keyboard back.
    public Action? OnWantsKeys { get; set; }

    protected IslandGameView(string accessibleName)
    {
        Width = IslandSize.Width;
        Height = IslandSize.Height;
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        SnapsToDevicePixels = true;
        // Pixel art scaled up stays pixels.
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
        AutomationProperties.SetName(this, accessibleName);
        Loaded += (_, _) => Watch(Window.GetWindow(this));
        Unloaded += (_, _) => { Watch(null); Stop(); };
    }

    protected override Size MeasureOverride(Size availableSize) => IslandSize;

    protected static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    /// Windows' "Show animations in Windows" off: the Reduce Motion equivalent.
    protected static bool ReduceMotion => !SystemParameters.ClientAreaAnimation;

    // MARK: - The clock

    public virtual void Resume()
    {
        Paused = false;
        Clock.Resume(Now);
        if (!_subscribed)
        {
            CompositionTarget.Rendering += OnRendering;
            _subscribed = true;
        }
        InvalidateVisual();
    }

    public virtual void Pause()
    {
        if (Paused || Demo) return;
        Paused = true;
        Clock.Pause();
        Unsubscribe();
        OnPaused();
        InvalidateVisual();
    }

    /// Something new waits on the person: the island pauses the break and keeps it
    /// for later, exactly as a click elsewhere would.
    public virtual void Yield()
    {
        Paused = true;
        Clock.Yield();
        Unsubscribe();
        OnPaused();
        InvalidateVisual();
    }

    public virtual void Stop()
    {
        Clock.Stop();
        Unsubscribe();
    }

    /// Keys held when the clock stopped are let go.
    protected virtual void OnPaused() { }

    /// One frame of `dt` seconds, never 0.
    protected abstract void Tick(double dt);

    private void OnRendering(object? sender, EventArgs e)
    {
        var dt = Clock.Advance(Now);
        if (dt <= 0) return;
        Tick(dt);
        InvalidateVisual();
    }

    private void Unsubscribe()
    {
        if (!_subscribed) return;
        CompositionTarget.Rendering -= OnRendering;
        _subscribed = false;
    }

    private void Watch(Window? window)
    {
        if (_window is not null) _window.Deactivated -= OnDeactivated;
        _window = window;
        if (_window is not null) _window.Deactivated += OnDeactivated;
    }

    /// A click anywhere else takes the keyboard from the panel: the game pauses,
    /// never running where nobody is looking.
    private void OnDeactivated(object? sender, EventArgs e) => Pause();

    // MARK: - Input helpers

    /// Where the pointer is, in the view's y-up points.
    protected Point YUp(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        return new Point(p.X, IslandSize.Height - p.Y);
    }

    protected static bool IsLeft(Key k) => k is Key.Left or Key.A;
    protected static bool IsRight(Key k) => k is Key.Right or Key.D;
    protected static bool IsReturn(Key k) => k is Key.Return or Key.Enter;

    // MARK: - Offscreen

    /// `views` side by side on black, `gap` apart, written as a PNG: how a game is
    /// looked at without a panel over anybody's screen (`--render-break-game`).
    protected static bool RenderStrip(string path, IslandGameView[] views, double gap = 16)
    {
        try
        {
            var w = (IslandSize.Width + gap) * views.Length - gap;
            var h = IslandSize.Height;
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, w, h));
            }
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(w * 2), (int)Math.Ceiling(h * 2), 192, 192, PixelFormats.Pbgra32);
            rtb.Render(visual);
            for (var i = 0; i < views.Length; i++)
            {
                var v = views[i];
                // Arranged at its place in the strip: RenderTargetBitmap draws a
                // visual at its own offset.
                v.Measure(IslandSize);
                v.Arrange(new Rect(new Point(i * (IslandSize.Width + gap), 0), IslandSize));
                v.UpdateLayout();
                rtb.Render(v);
            }
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var f = File.Create(path);
            enc.Save(f);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
