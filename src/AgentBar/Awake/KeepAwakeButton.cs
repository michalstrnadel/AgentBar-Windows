using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using AgentBar.Core.Awake;
using AgentBar.Surfaces;

namespace AgentBar.Awake;

/// The cup in the island's footer. A click turns Keep PC Awake on with the last choice,
/// or off; a right-click, Shift+F10 / the menu key, or holding the button opens the list
/// of modes. Whenever it will stop by itself — a timed choice, or the five minutes after
/// the agents finish — the time left counts down beside it, so a glance at the island
/// answers "how long has it got". A Button runs its own click logic on mouse-up, which
/// leaves no clean way to tell a hold from a click, so this is a small control that
/// reads the mouse itself.
public sealed class KeepAwakeButton : UserControl
{
    public static readonly TimeSpan HoldDelay = TimeSpan.FromSeconds(0.45);

    public event Action? Clicked;
    /// Open the list of modes, anchored to this control.
    public event Action<FrameworkElement>? MenuRequested;

    private readonly TextBlock countdown = new()
    {
        FontSize = 11,
        FontWeight = FontWeights.SemiBold,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(1, 0, 2, 0),
    };
    private readonly DateTimeOffset? end;
    private readonly SecondTicker ticker;
    // The press outlives the control. The island rebuilds its footer whenever a store
    // ticks — about once a second while an agent works — so the cup that saw the mouse go
    // down is often not the cup that sees it come up, and a press kept on the instance made
    // a plain click do nothing (a right-click, which needs only the up, still worked).
    private static DispatcherTimer? holdTimer;
    private static bool heldOpen;
    private static bool pressed;
    /// The cup on screen now: a hold that outlives its control opens the menu on this one.
    private static KeepAwakeButton? live;
    private readonly bool on;

    public KeepAwakeButton(bool on, bool paused, string toolTip, DateTimeOffset? countdownTo = null)
    {
        this.on = on;
        live = this;
        end = countdownTo;
        ticker = new SecondTicker(Tick);
        // The break button's palette: quiet white when off, the accent when on, and yellow
        // for "on, but paused" so a held-back cup never reads as working.
        var tint = paused ? SettingsChrome.Paused : on ? SettingsChrome.Accent : Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF);
        var brush = SettingsChrome.Frozen(tint);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Height = 18 };
        if (end is not null)
        {
            // Tabular digits, so the footer does not shuffle every second. The countdown
            // sits left of the cup: the footer is right-aligned, so text on the right
            // pushed the cup away from the pointer and a second click, at the same spot,
            // landed beside it once the countdown went.
            System.Windows.Documents.Typography.SetNumeralAlignment(countdown, FontNumeralAlignment.Tabular);
            countdown.Foreground = brush;
            countdown.Margin = new Thickness(0, 0, 3, 0);
            row.Children.Add(countdown);
            Tick();
        }
        row.Children.Add(Cup(on, brush));
        Content = row;
        Background = Brushes.Transparent; // hit-testable across the whole control
        Focusable = true;
        IsTabStop = true;
        ToolTip = toolTip;
        Cursor = Cursors.Hand;
        AutomationProperties.SetName(this, "Keep PC awake");
        AutomationProperties.SetHelpText(this, toolTip);
        AutomationProperties.SetItemStatus(this, on ? "On" : "Off");
        Loaded += (_, _) =>
        {
            ticker.Run(end is not null, end);
            if (end is not null) Tick();
        };
        Unloaded += (_, _) => ticker.Run(false, null);
    }

    /// A cup on a saucer, 20 × 18: filled when on, outlined when off.
    private static FrameworkElement Cup(bool on, Brush brush)
    {
        var body = new Path
        {
            Data = Geometry.Parse("M3,4 H12 V9 A3.5,3.5 0 0 1 8.5,12.5 H6.5 A3.5,3.5 0 0 1 3,9 Z"),
            Stroke = brush,
            StrokeThickness = 1.5,
            Fill = on ? brush : Brushes.Transparent,
            StrokeLineJoin = PenLineJoin.Round,
        };
        var handle = new Path
        {
            Data = Geometry.Parse("M12,5.5 H13.2 A2,2 0 0 1 13.2,9.5 H12 M1.5,15 H14"),
            Stroke = brush,
            StrokeThickness = 1.5,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
        };
        var canvas = new Canvas { Width = 16, Height = 16 };
        canvas.Children.Add(body);
        canvas.Children.Add(handle);
        return new Viewbox { Width = 20, Height = 18, Child = canvas, Stretch = Stretch.Uniform };
    }

    private void Tick()
    {
        if (end is not { } e) return;
        var text = KeepAwakePolicy.Countdown((e - DateTimeOffset.Now).TotalSeconds);
        countdown.Text = text;
        AutomationProperties.SetItemStatus(this, $"On, {text} left");
    }

    private void OpenMenu() => MenuRequested?.Invoke(this);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        e.Handled = true;
        Focus();
        CaptureMouse();
        pressed = true;
        heldOpen = false;
        holdTimer?.Stop();
        holdTimer = new DispatcherTimer { Interval = HoldDelay };
        holdTimer.Tick += (_, _) =>
        {
            holdTimer?.Stop();
            heldOpen = true;
            pressed = false;
            var cup = live is { IsLoaded: true } l ? l : this;
            cup.ReleaseMouseCapture();
            cup.OpenMenu();
        };
        holdTimer.Start();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        holdTimer?.Stop();
        holdTimer = null;
        var wasPressed = pressed;
        pressed = false;
        ReleaseMouseCapture();
        var p = e.GetPosition(this);
        var wasHeld = heldOpen;
        heldOpen = false;
        if (!wasPressed || wasHeld || p.X < 0 || p.Y < 0 || p.X > ActualWidth || p.Y > ActualHeight) return;
        e.Handled = true;
        Clicked?.Invoke();
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        e.Handled = true;
        OpenMenu();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key is Key.Enter or Key.Space)
        {
            e.Handled = true;
            Clicked?.Invoke();
        }
        else if (e.Key == Key.Apps || (e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)
                 || (e.SystemKey == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift))
        {
            e.Handled = true;
            OpenMenu();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (IsKeyboardFocused)
            dc.DrawRoundedRectangle(null, new Pen(SystemColors.HighlightBrush, 1.5), new Rect(-2, -2, ActualWidth + 4, ActualHeight + 4), 4, 4);
    }

    protected override void OnIsKeyboardFocusedChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnIsKeyboardFocusedChanged(e);
        InvalidateVisual();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    /// A button to screen readers: Invoke is the click; the menu is the expand pattern
    /// ("Keep awake options…" on macOS).
    private sealed class Peer : UserControlAutomationPeer, IInvokeProvider, IExpandCollapseProvider
    {
        private readonly KeepAwakeButton owner;

        public Peer(KeepAwakeButton owner) : base(owner) => this.owner = owner;

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;
        protected override string GetClassNameCore() => nameof(KeepAwakeButton);
        protected override bool IsControlElementCore() => true;
        protected override bool IsContentElementCore() => true;

        public override object? GetPattern(PatternInterface pattern) =>
            pattern is PatternInterface.Invoke or PatternInterface.ExpandCollapse ? this : base.GetPattern(pattern);

        public void Invoke() => owner.Clicked?.Invoke();
        public void Expand() => owner.OpenMenu();
        public void Collapse() { }
        public ExpandCollapseState ExpandCollapseState => ExpandCollapseState.LeafNode;
    }

    /// Whether this cup was drawn on — for hosts that rebuild it only when that changes.
    public bool IsOn => on;
}
