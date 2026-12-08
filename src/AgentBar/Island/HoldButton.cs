using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AgentBar.Core.Surfaces;
using AgentBar.Rendering;
using AgentBar.Surfaces;

namespace AgentBar.Island;

/// Allow on the island, made as deliberate as the request is far-reaching (macOS
/// `HoldButton`; the clock is Core's `HoldClock`). With no hold it is the plain button
/// it always was. With one, it answers only after being held that long — the fill
/// sweeping across says how far along — and letting go early answers nothing at all.
/// Enter held in the keyboard queue drives the same clock (`Press` / `Release`).
public sealed class HoldButton : Border
{
    private readonly HoldClock _clock;
    private readonly string _title;
    private readonly string? _hint;
    private readonly Border _fill = new() { Background = new SolidColorBrush(Color.FromArgb(0x29, 0, 0, 0)), HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(7) };
    private readonly TextBlock _label = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromSeconds(1.0 / 60) };

    public double Hold => _clock.Hold;

    public HoldButton(string title, string? hint, double hold, Action onCommit)
    {
        _title = title;
        _hint = hint;
        _clock = new HoldClock(hold, () =>
        {
            _timer.Stop();
            Draw();
            onCommit();
        });
        Height = 26;
        CornerRadius = new CornerRadius(7);
        Background = Ink.Brush(Palette.White(0.92));
        Cursor = Cursors.Hand;
        var grid = new Grid();
        grid.Children.Add(_fill);
        grid.Children.Add(_label);
        Child = grid;
        ToolTip = _clock.ToolTip;
        AutomationProperties.SetName(this, title);
        if (hold > 0) AutomationProperties.SetHelpText(this, "Press and hold to allow");
        _timer.Tick += (_, _) =>
        {
            _clock.Tick(Now());
            Draw();
        };
        SizeChanged += (_, _) => Draw();
        SetLabel(false);
    }

    private static double Now() => Environment.TickCount64 / 1000.0;

    private void SetLabel(bool holding)
    {
        _label.Inlines.Clear();
        _label.Inlines.Add(new Run(_clock.Label(_title, holding)) { FontWeight = FontWeights.SemiBold, FontSize = 12, Foreground = Brushes.Black });
        if (_hint is not null)
            _label.Inlines.Add(new Run(" " + _hint) { FontSize = 11, Foreground = new SolidColorBrush(Color.FromArgb(0x73, 0, 0, 0)) });
    }

    private void Draw() => _fill.Width = Math.Max(0, ActualWidth * _clock.Progress);

    /// A press begins (the pointer, or Enter in the queue).
    public void Press()
    {
        _clock.Press(Now());
        if (!_clock.Holding) return;
        SetLabel(true);
        _timer.Start();
    }

    /// The press ends. Early, a held Allow answers nothing and the fill drains back.
    public void Release(bool inside = true)
    {
        _clock.Release(inside, Now());
        if (_clock.Committed) return;
        Cancel();
    }

    /// Abandons a hold in progress: the pointer left, or the queue moved on.
    public void Cancel()
    {
        _timer.Stop();
        _clock.Cancel();
        SetLabel(false);
        Draw();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        CaptureMouse();
        Press();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        ReleaseMouseCapture();
        var p = e.GetPosition(this);
        Release(p.X >= 0 && p.Y >= 0 && p.X <= ActualWidth && p.Y <= ActualHeight);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        // Sliding off the button is how a press is taken back, held or not.
        if (e.LeftButton != MouseButtonState.Pressed || !_clock.Holding) return;
        var p = e.GetPosition(this);
        if (p.X < 0 || p.Y < 0 || p.X > ActualWidth || p.Y > ActualHeight) Cancel();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    /// Narrator and switch access can't hold; pressing through them is as deliberate an
    /// act as a hold, so it answers.
    private sealed class Peer : FrameworkElementAutomationPeer, IInvokeProvider
    {
        private readonly HoldButton _owner;
        public Peer(HoldButton owner) : base(owner) => _owner = owner;
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;
        public override object? GetPattern(PatternInterface pattern) => pattern == PatternInterface.Invoke ? this : base.GetPattern(pattern);
        public void Invoke() => _owner._clock.AccessibilityPress();
    }
}
