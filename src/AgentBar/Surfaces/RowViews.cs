using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using AgentBar.Core.Agents;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;
using AgentBar.Rendering;
using AgentBar.Core.Usage;
using AgentBar.Core.Recap;

namespace AgentBar.Surfaces;

/// One session in the tray menu, drawn rather than typeset (macOS `SessionRowView`): the
/// agent's mark, a state dot, `project · branch` and what it is doing on the left, how
/// long it has run and whose it is in two aligned columns on the right. Menu surface
/// only — the island draws its rows its own way (`IslandRowView`).
public sealed class SessionRowView : Grid
{
    public const double ElapsedColumn = 34;
    public const double AgentColumn = 76;

    private readonly Image _mark = new() { Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0) };
    private readonly System.Windows.Shapes.Ellipse _dot = new() { Width = 7, Height = 7, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _name = new() { FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _detail = new() { FontSize = 11, Foreground = SystemColors.GrayTextBrush, Margin = new Thickness(6, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _context = new() { FontSize = 10, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _elapsed = new() { FontSize = 10, Foreground = SystemColors.GrayTextBrush, Width = ElapsedColumn, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _agent = new() { FontSize = 9, FontWeight = FontWeights.SemiBold, Foreground = SystemColors.GrayTextBrush, Width = AgentColumn, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontFamily = new FontFamily("Cascadia Mono, Consolas") };

    public SessionRowContent Content { get; private set; }

    public SessionRowView(Session s)
    {
        MinWidth = 300;
        MaxWidth = 520;
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(_name);
        text.Children.Add(_detail);
        Add(_mark, 0);
        Add(_dot, 1);
        Add(text, 2);
        Add(_context, 3);
        Add(_elapsed, 4);
        Add(_agent, 5);
        Content = SessionRowContent.For(s);
        Update(s);
    }

    private void Add(UIElement e, int column)
    {
        SetColumn(e, column);
        Children.Add(e);
    }

    /// An open menu refreshes rows in place (`MenuModel.Refresh`).
    public void Update(Session s, bool ended = false)
    {
        Content = SessionRowContent.For(s, ended);
        _mark.Source = SpriteCatalog.For(s.AgentId).Resting;
        _mark.Opacity = ended ? 0.4 : 1;
        _dot.Fill = Ink.Brush(SessionRowContent.DotColor(Content.Dot, s.Agent.Brand));
        _name.Text = Content.Name;
        _name.Foreground = ended ? SystemColors.GrayTextBrush : SystemColors.MenuTextBrush;
        _detail.Text = Content.Detail;
        _context.Text = Content.Context;
        _context.Foreground = ContextGauge.MenuColor(Content.ContextLevel) is { } c ? Ink.Brush(c) : SystemColors.GrayTextBrush;
        _elapsed.Text = Content.Elapsed;
        _agent.Text = Content.Agent;
        AutomationProperties.SetName(this, Content.PlainTitle);
    }

    public void ShowEnded(Session s) => Update(s, ended: true);
}

/// The last hour of a session as a strip of phases (macOS `TimelineStripView`): working
/// in the agent's colour, waiting amber, failed red, resting nothing. Shown only when the
/// hour holds more than one kind of time (`SessionTimeline.WorthShowing`).
public sealed class TimelineStripView : FrameworkElement
{
    private IReadOnlyList<SessionTimeline.Segment> _segments;
    private readonly uint _brand;
    private readonly double _now;

    public TimelineStripView(IReadOnlyList<SessionTimeline.Segment> segments, uint brand, double now)
    {
        _segments = segments;
        _brand = brand;
        _now = now;
        Height = 3;
        ToolTip = SessionTimeline.Summary(segments);
        AutomationProperties.SetName(this, SessionTimeline.Summary(segments));
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        if (w <= 0) return;
        dc.DrawRoundedRectangle(Ink.Brush(Palette.White(0.06)), null, new Rect(0, 0, w, Height), 1.5, 1.5);
        var start = _now - SessionTimeline.Window;
        foreach (var s in _segments)
        {
            var color = s.Phase switch
            {
                SessionTimeline.Phase.Working => _brand,
                SessionTimeline.Phase.Waiting => Palette.AmberDot,
                SessionTimeline.Phase.Failed => Palette.SoftRed,
                _ => 0u,
            };
            if (color == 0) continue;
            var x0 = Math.Max(0, (s.Start - start) / SessionTimeline.Window * w);
            var x1 = Math.Min(w, (s.End - start) / SessionTimeline.Window * w);
            if (x1 - x0 < 0.5) x1 = x0 + 0.5;
            dc.DrawRectangle(Ink.Brush(color), null, new Rect(x0, 0, x1 - x0, Height));
        }
    }
}

/// What each provider has left (macOS `UsageMeterView`), one line a provider: a name, a
/// bar, and what the figure means. Present only while the data is fresh enough to be
/// true — `UsageCenter` decides that and hands only those here.
public sealed class UsageMeterView : StackPanel
{
    public UsageMeterView(IReadOnlyList<UsageReading> readings, bool dark)
    {
        Margin = new Thickness(dark ? 0 : 22, 4, 12, 4);
        var quiet = dark ? IslandInk.Quiet : SystemColors.GrayTextBrush;
        foreach (var r in readings)
        {
            var row = new Grid { Margin = new Thickness(0, 1, 0, 1), Opacity = r.Stale ? 0.55 : 1 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var label = new TextBlock { Text = r.Label, FontSize = 11, Foreground = quiet };
            var track = new Grid { Height = 5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 8, 0) };
            track.Children.Add(new Border { Background = Ink.Brush(Palette.White(dark ? 0.12 : 0.0)), CornerRadius = new CornerRadius(2.5), BorderBrush = dark ? null : SystemColors.ControlDarkBrush, BorderThickness = new Thickness(dark ? 0 : 0.5) });
            // A provider that publishes no ceiling, a note, the pace sentence: words that
            // take the row, no bar pretending to be a measurement.
            if (!r.HasMeter)
            {
                var words = new TextBlock { Text = string.IsNullOrEmpty(r.Label) ? r.Detail : $"{r.Label}  {r.Detail}", FontSize = 10.5, Foreground = r.Tint != 0 ? Ink.Brush(r.Tint) : quiet, TextTrimming = TextTrimming.CharacterEllipsis };
                Grid.SetColumnSpan(words, 3);
                row.Children.Add(words);
                AutomationProperties.SetName(row, words.Text);
                Children.Add(row);
                continue;
            }
            var fill = Math.Clamp(r.Fraction, 0, 1);
            var bar = new Border { CornerRadius = new CornerRadius(2.5), Background = Ink.Brush(r.Tint != 0 ? r.Tint : (fill >= 0.9 ? Palette.SoftRed : fill >= 0.75 ? Palette.AmberDot : Palette.Green)), HorizontalAlignment = HorizontalAlignment.Left };
            track.Children.Add(bar);
            track.SizeChanged += (_, e) => bar.Width = e.NewSize.Width * fill;
            var detail = new TextBlock { Text = r.ResetsIn is { } reset ? $"{r.Detail} · resets {reset}" : r.Detail, FontSize = 10.5, Foreground = quiet };
            Grid.SetColumn(track, 1);
            Grid.SetColumn(detail, 2);
            row.Children.Add(label);
            row.Children.Add(track);
            row.Children.Add(detail);
            AutomationProperties.SetName(row, $"{r.Label}: {r.Detail}");
            Children.Add(row);
        }
    }
}
