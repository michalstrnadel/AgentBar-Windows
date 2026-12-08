using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using AgentBar.Core.Recap;

namespace AgentBar.Recap;

/// Wrapped in Your Day's window: the slides play through once when the year is
/// opened and stop on the summary. A click or → goes to the next slide, ← back one,
/// Space plays it again from the start, Esc closes, Ctrl+C copies the summary.
///
/// It lives inside a window the person opened, and its clock runs only while it
/// plays — about half a minute, once. With "Show animations in Windows" off (the
/// Reduce Motion equivalent) nothing moves: each slide is shown finished and the
/// arrows step through them.
public sealed class WrappedView : FrameworkElement
{
    public Wrapped Wrap { get; private set; } = Wrapped.Placeholder();
    private double t;
    private double last;
    private bool subscribed;

    /// Ctrl+C: the window copies the summary card.
    public Action? OnCopy { get; set; }

    public WrappedView()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        SnapsToDevicePixels = true;
        AutomationProperties.SetName(this, WrappedRenderer.Spoken(Wrap));
        Unloaded += (_, _) => Stop();
    }

    private static bool ReduceMotion => !SystemParameters.ClientAreaAnimation;
    private static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
    private int Count => WrappedRenderer.Slides(Wrap).Count;
    /// Where the sequence stops: the summary, fully in.
    private double End => Math.Max(0, Count - 1) * WrappedRenderer.SlideSeconds + WrappedRenderer.SlideSeconds;
    public bool IsPlaying => subscribed;
    public int Slide => WrappedRenderer.Index(t, Count);

    public void Load(Wrapped w)
    {
        Wrap = w;
        AutomationProperties.SetName(this, WrappedRenderer.Spoken(w));
        InvalidateVisual();
    }

    /// From the first slide.
    public void Play() => Go(0, !ReduceMotion);

    public void Stop()
    {
        if (!subscribed) return;
        CompositionTarget.Rendering -= OnRendering;
        subscribed = false;
    }

    /// Slide `i`, settled — or, playing, from the moment it is in and on from there.
    private void Go(int i, bool playing)
    {
        Stop();
        i = Math.Max(0, Math.Min(Count - 1, i));
        // Settled: every element of the slide is in, and the next has not started.
        t = playing ? (i == 0 ? 0 : i * WrappedRenderer.SlideSeconds)
            : i * WrappedRenderer.SlideSeconds + WrappedRenderer.SlideSeconds - WrappedRenderer.Transition - 0.01;
        if (playing)
        {
            last = Now;
            CompositionTarget.Rendering += OnRendering;
            subscribed = true;
        }
        InvalidateVisual();
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var now = Now;
        t += Math.Min(0.1, now - last);
        last = now;
        if (t >= End - 0.01)
        {
            t = End - 0.01;
            Stop();
        }
        InvalidateVisual();
    }

    public void Next()
    {
        if (Slide >= Count - 1) { Play(); return; }
        Go(Slide + 1, !ReduceMotion && IsPlaying);
    }

    public void Previous() => Go(Slide - 1, false);

    protected override void OnRender(DrawingContext dc)
    {
        var size = new SizeD(ActualWidth, ActualHeight);
        if (size.Width <= 0 || size.Height <= 0) return;
        var canvas = new WpfCanvas(dc, RecapImages.Resolver, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        try { WrappedRenderer.Draw(canvas, t, Wrap, size); }
        finally { canvas.Finish(); }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        Focus();
        Next();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Right: Next(); break;
            case Key.Left: Previous(); break;
            case Key.Space: Play(); break;
            case Key.Escape: Window.GetWindow(this)?.Close(); break;
            case Key.C when (Keyboard.Modifiers & ModifierKeys.Control) != 0: OnCopy?.Invoke(); break;
            default: base.OnKeyDown(e); return;
        }
        e.Handled = true;
    }
}
