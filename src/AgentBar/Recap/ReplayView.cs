using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using AgentBar.Core.Recap;

namespace AgentBar.Recap;

/// The replay itself: plays once when it opens and stops at the flag. Space plays or
/// pauses, ←/→ step half a second, Esc closes, Ctrl+C copies the moment, a click
/// plays or pauses.
///
/// Its clock runs only while it plays, on `CompositionTarget.Rendering`, and is
/// unhooked the moment it stops, reaches the flag, or the view leaves the window.
/// Every frame is `ReplayRenderer.Draw` through `WpfCanvas`: the window and every
/// export are the same drawing.
public sealed class ReplayView : FrameworkElement
{
    private readonly Stopwatch watch = Stopwatch.StartNew();
    private double last;
    private bool hooked;

    public ReplayView()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        SnapsToDevicePixels = true;
        AutomationProperties.SetName(this, ReplayExportPlan.Spoken(null));
        Unloaded += (_, _) => Stop();
        // Ctrl+C copies the moment — bound here, nearer than the window's own Copy,
        // which copies the card.
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (_, e) =>
        {
            CopyRequested?.Invoke();
            e.Handled = true;
        }));
    }

    public Replay? Replay { get; private set; }
    public double T { get; private set; }
    public bool IsPlaying => hooked;

    /// Every tick, seek and key: the bar under it follows.
    public event Action? Ticked;
    /// Ctrl+C on the canvas.
    public event Action? CopyRequested;

    /// Windows' "Animation effects" off.
    private static bool ReduceMotion => !SystemParameters.ClientAreaAnimation;

    public void Load(Replay? r)
    {
        Stop();
        Replay = r;
        T = 0;
        AutomationProperties.SetName(this, ReplayExportPlan.Spoken(r));
        InvalidateVisual();
    }

    /// From `start`, or — under reduced motion — the moment at its end, still.
    public void Play(double? start = null)
    {
        if (Replay is not { } r) return;
        Stop();
        if (start is { } s) T = s;
        if (ReduceMotion && start is not null)
        {
            T = r.Duration;
            InvalidateVisual();
            return;
        }
        if (T >= r.Duration) T = 0;
        last = watch.Elapsed.TotalSeconds;
        CompositionTarget.Rendering += Tick;
        hooked = true;
    }

    public void Toggle()
    {
        if (IsPlaying) Stop();
        else Play();
    }

    public void Stop()
    {
        if (!hooked) return;
        CompositionTarget.Rendering -= Tick;
        hooked = false;
    }

    public void Seek(double to)
    {
        T = Math.Max(0, Math.Min(to, Replay?.Duration ?? 0));
        InvalidateVisual();
    }

    private void Tick(object? sender, EventArgs e)
    {
        if (Replay is not { } r) { Stop(); return; }
        var now = watch.Elapsed.TotalSeconds;
        // A hitch of more than a tenth of a second is taken as a tenth: no jumps.
        T += Math.Min(0.1, Math.Max(0, now - last));
        last = now;
        if (T >= r.Duration) { T = r.Duration; Stop(); }
        InvalidateVisual();
        Ticked?.Invoke();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var size = new SizeD(ActualWidth, ActualHeight);
        if (size.Width <= 0 || size.Height <= 0) return;
        var canvas = new WpfCanvas(dc, RecapImages.Resolver, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        try
        {
            if (Replay is { } r)
            {
                ReplayRenderer.Draw(canvas, T, r, size);
            }
            else
            {
                WrapStyle.Fill(canvas, new RectD(0, 0, size.Width, size.Height), WrapStyle.Paper);
                var u = Math.Min(size.Width, size.Height) / 1080;
                WrapStyle.Text(canvas, ReplayExportPlan.ReadingTurn, WrapStyle.Font(36 * u, Core.Recap.FontWeight.Regular),
                               WrapStyle.Secondary, 96 * u, size.Height * 0.4, size.Width - 192 * u);
            }
        }
        finally { canvas.Finish(); }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        Focus();
        Toggle();
        Ticked?.Invoke();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var plain = Keyboard.Modifiers == ModifierKeys.None;
        switch (e.Key)
        {
            case Key.Space when plain:
                Toggle();
                break;
            case Key.Left when plain:
                Stop();
                Seek(T - 0.5);
                break;
            case Key.Right when plain:
                Stop();
                Seek(T + 0.5);
                break;
            case Key.Escape:
                Window.GetWindow(this)?.Close();
                break;
            default:
                base.OnKeyDown(e);
                return;
        }
        e.Handled = true;
        Ticked?.Invoke();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new ReplayPeer(this);

    /// A screen reader meets the replay as one picture whose name says what the turn was.
    private sealed class ReplayPeer : FrameworkElementAutomationPeer
    {
        public ReplayPeer(ReplayView owner) : base(owner) { }
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;
        protected override string GetClassNameCore() => nameof(ReplayView);
        protected override bool IsKeyboardFocusableCore() => true;
    }
}
