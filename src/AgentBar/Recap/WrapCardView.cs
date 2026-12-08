using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using AgentBar.Core.Recap;

namespace AgentBar.Recap;

/// The card: it builds when the window opens and then holds. A click — or Space —
/// builds it again; Esc and Ctrl+C bubble to the window (close, copy).
///
/// The clock (`WrapCardClock`) runs only while the card builds — about two and a half
/// seconds — on `CompositionTarget.Rendering`, and is unhooked the moment it is done,
/// stopped, or the window closes. Under reduced motion (Windows' "Animation effects"
/// off: `SystemParameters.ClientAreaAnimation`) the card shows finished at once.
public sealed class WrapCardView : FrameworkElement
{
    private readonly WrapCardClock clock = new();
    private readonly Stopwatch watch = Stopwatch.StartNew();
    private double last;
    private bool hooked;

    public WrapCardView()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        SnapsToDevicePixels = true;
        AutomationProperties.SetName(this, WrapExportPlan.Spoken(Wrap));
        Unloaded += (_, _) => Stop();
    }

    public DayWrap Wrap { get; private set; } = DayWrap.Placeholder(WrapRange.Today);

    public bool IsBuilding => clock.Building;

    private static bool ReduceMotion => !SystemParameters.ClientAreaAnimation;

    public void Load(DayWrap w)
    {
        Wrap = w;
        AutomationProperties.SetName(this, WrapExportPlan.Spoken(w));
        InvalidateVisual();
    }

    /// Builds the card from nothing — or, under reduced motion, shows it finished.
    public void Build()
    {
        Stop();
        clock.Build(ReduceMotion);
        if (clock.Building)
        {
            last = watch.Elapsed.TotalSeconds;
            Hook();
        }
        InvalidateVisual();
    }

    /// The finished card, at once.
    public void Finish()
    {
        Stop();
        clock.Finish();
        InvalidateVisual();
    }

    public void Stop()
    {
        clock.Stop();
        Unhook();
    }

    private void Hook()
    {
        if (hooked) return;
        CompositionTarget.Rendering += Tick;
        hooked = true;
    }

    private void Unhook()
    {
        if (!hooked) return;
        CompositionTarget.Rendering -= Tick;
        hooked = false;
    }

    private void Tick(object? sender, EventArgs e)
    {
        var now = watch.Elapsed.TotalSeconds;
        var redraw = clock.Advance(now - last);
        last = now;
        if (!clock.Building) Unhook();
        if (redraw) InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var size = new SizeD(ActualWidth, ActualHeight);
        if (size.Width <= 0 || size.Height <= 0) return;
        var canvas = new WpfCanvas(dc, RecapImages.Resolver, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        try { WrapRenderer.Draw(canvas, clock.Seconds, Wrap, size, still: clock.Finished); }
        finally { canvas.Finish(); }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        Focus();
        Build();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.None)
        {
            Build();
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new CardPeer(this);

    /// A screen reader meets the card as one picture whose name is its facts.
    private sealed class CardPeer : FrameworkElementAutomationPeer
    {
        public CardPeer(WrapCardView owner) : base(owner) { }
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;
        protected override string GetClassNameCore() => nameof(WrapCardView);
        protected override bool IsKeyboardFocusableCore() => true;
    }
}
