using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AgentBar.Core.Awake;
using AgentBar.Surfaces;

namespace AgentBar.Awake;

/// Calls `tick` once a second while it runs — only while its view is loaded in a window,
/// so a closed menu or a hidden island counts nothing. The ticks are lined up on `anchor`
/// (the deadline, or the moment counting up began), so the figure turns over on the
/// second it changes rather than up to a second late.
public sealed class SecondTicker
{
    private DispatcherTimer? timer;
    private readonly Action tick;

    public SecondTicker(Action tick) => this.tick = tick;

    public void Run(bool on, DateTimeOffset? anchor)
    {
        timer?.Stop();
        timer = null;
        if (!on) return;
        var now = DateTimeOffset.Now.ToUnixTimeMilliseconds() / 1000.0;
        var phase = anchor is { } a ? (a.ToUnixTimeMilliseconds() / 1000.0) % 1 : 0;
        var next = Math.Floor(now) + phase + 0.02;
        while (next <= now) next += 1;
        var t = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromSeconds(next - now) };
        t.Tick += (_, _) =>
        {
            // The first tick lands on the phase; every one after it a second apart.
            t.Interval = TimeSpan.FromSeconds(1);
            tick();
        };
        t.Start();
        timer = t;
    }
}

/// The first row of every Keep PC Awake menu: the countdown in large digits, what happens
/// when it ends, and a thin bar that empties as it runs. It ticks itself while it is
/// shown, so it is true to the second without the menu being rebuilt; a refresh hands it
/// a new line with `Update`.
public sealed class KeepAwakeStatusView : UserControl
{
    public const double ViewWidth = 264;
    private const double Inset = 20;

    public KeepAwakeStatusLine Line { get; private set; }
    private readonly TextBlock headline = new()
    {
        FontSize = 14,
        FontWeight = FontWeights.SemiBold,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };
    private readonly TextBlock detail = new()
    {
        FontSize = 11,
        Foreground = SettingsChrome.Secondary,
        TextTrimming = TextTrimming.CharacterEllipsis,
        Margin = new Thickness(0, 1, 0, 0),
    };
    private readonly CountdownBar bar = new() { Height = 4, Margin = new Thickness(0, 9, 0, 0) };
    private readonly SecondTicker ticker;

    public KeepAwakeStatusView(KeepAwakeStatusLine line)
    {
        Line = line;
        ticker = new SecondTicker(Redraw);
        // Tabular digits, so the headline does not shuffle every second.
        System.Windows.Documents.Typography.SetNumeralAlignment(headline, FontNumeralAlignment.Tabular);
        var stack = new StackPanel { Margin = new Thickness(Inset, 8, Inset, 9) };
        stack.Children.Add(headline);
        stack.Children.Add(detail);
        stack.Children.Add(bar);
        Content = stack;
        MinWidth = ViewWidth;
        Focusable = false;
        Loaded += (_, _) =>
        {
            Redraw();
            RestartTicker();
        };
        Unloaded += (_, _) => ticker.Run(false, null);
        Apply();
    }

    public void Update(KeepAwakeStatusLine line)
    {
        if (line == Line) return;
        Line = line;
        Apply();
        RestartTicker();
    }

    private void RestartTicker()
    {
        switch (Line.Clock.Kind)
        {
            case KeepAwakeClockKind.Remaining: ticker.Run(IsLoaded, Line.Clock.End); break;
            case KeepAwakeClockKind.Elapsed: ticker.Run(IsLoaded, Line.Clock.Since); break;
            default: ticker.Run(false, null); break;
        }
    }

    /// Lays out for the line's shape: a bar only for a span with a known start.
    private void Apply()
    {
        var showsBar = Line.RemainingFraction(DateTimeOffset.Now) is not null;
        bar.Visibility = showsBar ? Visibility.Visible : Visibility.Collapsed;
        bar.Tint = Line.Paused ? SettingsChrome.Paused : SettingsChrome.Accent;
        detail.Text = Line.Detail;
        detail.ToolTip = Line.Detail;
        Redraw();
    }

    private void Redraw()
    {
        var now = DateTimeOffset.Now;
        var text = Line.Headline(now);
        headline.Text = text;
        headline.Foreground = Line.Paused ? SettingsChrome.Frozen(SettingsChrome.Paused)
            : Line.On ? SettingsChrome.Text : SettingsChrome.Secondary;
        bar.Fraction = Line.RemainingFraction(now) ?? 0;
        AutomationProperties.SetName(this, $"Keep PC Awake: {text}. {Line.Detail}");
    }
}

/// A rounded track with the remaining share filled from the left; it empties toward it.
public sealed class CountdownBar : FrameworkElement
{
    private double fraction;
    private Color tint = SettingsChrome.Accent;

    public double Fraction
    {
        get => fraction;
        set
        {
            if (value == fraction) return;
            fraction = value;
            InvalidateVisual();
        }
    }

    public Color Tint
    {
        get => tint;
        set
        {
            tint = value;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        var r = h / 2;
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0x2E, 0x80, 0x80, 0x80)), null, new Rect(0, 0, w, h), r, r);
        if (fraction <= 0) return;
        dc.DrawRoundedRectangle(new SolidColorBrush(tint), null, new Rect(0, 0, Math.Max(h, w * fraction), h), r, r);
    }
}
