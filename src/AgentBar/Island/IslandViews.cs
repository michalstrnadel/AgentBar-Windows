using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;
using AgentBar.Rendering;
using AgentBar.Surfaces;
using AgentBar.Core.Usage;
using AgentBar.Core.Recap;

namespace AgentBar.Island;

/// One session inside the island (macOS `IslandRowView`). The first row is the hero —
/// the session the panel is about right now: boxed, with the mark, a bold name and a
/// status line that says in colour what it wants. The rest are quiet one-liners, so
/// several sessions still fit. Clicking either jumps to the session; a right-click (or
/// the "runs out" chip) offers Continue in… and Replay Last Turn… (`HandoffMenu`), and a
/// file dropped on it is handed to that session (`DropToAgent`).
public sealed class IslandRowView : Border
{
    public new enum Style { Hero, Compact }

    /// The row's mark: pokeable while the mascot plays (`IslandMascot.Attach`).
    public IslandMascotView Mascot { get; } = new() { Width = MarkBox, Margin = new Thickness(0, 2, 10, 0), VerticalAlignment = VerticalAlignment.Top };
    /// The column the mark is centred in (macOS `IslandRowView.markBox`); a wider
    /// sprite overhangs it rather than shrinking.
    private const double MarkBox = 20;

    public IslandRowView(Session s, Style style, bool showModel, double width, Action<Session> onClick,
                         Action<Session, FrameworkElement>? onMenu = null,
                         Action<Session, IReadOnlyList<string>>? onDrop = null)
    {
        Width = width;
        Cursor = Cursors.Hand;
        var now = Session.UnixNow();
        var compact = style == Style.Compact;
        var stack = new StackPanel();
        if (style == Style.Hero)
        {
            Background = Ink.Brush(Palette.White(0.07));
            CornerRadius = new CornerRadius(10);
            Padding = new Thickness(10, 8, 10, 8);
            var title = new TextBlock { Text = IslandRowText.Name(s), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis };
            stack.Children.Add(title);
            var (head, tint, tail) = IslandRowText.HeroStatus(s);
            var status = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) };
            status.Inlines.Add(new Run(head) { FontSize = 11.5, FontWeight = FontWeights.Medium, Foreground = Ink.Brush(tint) });
            if (tail.Length > 0) status.Inlines.Add(new Run("  " + tail) { FontSize = 11, Foreground = Ink.Brush(Palette.White(0.55)) });
            stack.Children.Add(status);
            // "You: fix the auth bug" — the instruction it is on; "Claude: Fixed…" — what
            // the turn ended with; the turn's recent steps while it works.
            if (s.Prompt.Length > 0) stack.Children.Add(Line("You: ", s.Prompt));
            if (s.State is SessionState.Done or SessionState.Idle && s.Recap.Length > 0) stack.Children.Add(Line($"{s.Agent.Name}: ", s.Recap));
            // The live feed says the same and more; the breadcrumb steps aside for it.
            var live = Recap.LiveFeedView.For(s);
            if (s.State.IsWorking() && s.Activity.Count > 0 && live is null)
                stack.Children.Add(new TextBlock { Text = string.Join(" · ", s.Activity), FontSize = 10.5, Foreground = IslandInk.Quiet, TextTrimming = TextTrimming.CharacterEllipsis });
            if (live is not null) stack.Children.Add(live);
            if (s.SubagentDetails.Count > 0 && SubagentLine.Summary(s.SubagentDetails, now) is { } sub)
                stack.Children.Add(new TextBlock { Text = sub, FontSize = 10.5, Foreground = IslandInk.Quiet, TextTrimming = TextTrimming.CharacterEllipsis });
            var strip = SessionTimeline.Shared.Strip(s.Id, now);
            if (SessionTimeline.WorthShowing(strip))
                stack.Children.Add(new TimelineStripView(strip, s.Agent.Brand, now) { Margin = new Thickness(0, 5, 0, 0) });
            // The hero's mark takes its own width: a mascot with its working dots is
            // wider than the column, and in the boxed card it would spill past the edge.
            Mascot.Width = double.NaN;
            Mascot.MarkHeight = SpriteCatalog.For(s.AgentId).MarkHeight;
            Mascot.Source = SpriteCatalog.For(s.AgentId).Resting;
        }
        else
        {
            Padding = new Thickness(4, 2, 4, 2);
            var title = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
            title.Inlines.Add(new Run("● ") { FontSize = 8, Foreground = Ink.Brush(IslandRowText.Dot(s)) });
            title.Inlines.Add(new Run(IslandRowText.CompactTitle(s)) { FontSize = 12, FontWeight = FontWeights.Medium, Foreground = IslandInk.Primary });
            stack.Children.Add(title);
            Mascot.VerticalAlignment = VerticalAlignment.Center;
            Mascot.Margin = new Thickness(0, 0, 10, 0);
            var sprite = SpriteCatalog.For(s.AgentId);
            Mascot.MarkHeight = ReferenceEquals(sprite.Mark, sprite.Resting) ? sprite.MarkHeight : 15;
            Mascot.Source = sprite.Mark;
        }
        var chips = new WrapPanel { Margin = new Thickness(0, 3, 0, 0) };
        foreach (var c in IslandRowText.Chips(s, compact, showModel, now))
        {
            var chip = Chip(c);
            // The "runs out" chip is the way to carry the work over: a click on it opens
            // the handoff, and is not a jump to the session.
            if (c.Handoff && onMenu is not null)
            {
                chip.Cursor = Cursors.Hand;
                chip.MouseLeftButtonUp += (_, e) => { e.Handled = true; onMenu(s, chip); };
            }
            chips.Children.Add(chip);
        }
        // The time sits at the end of the title line, as on macOS, not on a line of its own.
        if (s.Elapsed(now) is { } e && stack.Children.Count > 0 && stack.Children[0] is TextBlock titleLine)
        {
            stack.Children.RemoveAt(0);
            var line = new DockPanel { LastChildFill = true };
            var time = new TextBlock { Text = e, FontSize = 10, FontFamily = new FontFamily("Cascadia Mono, Consolas"), Foreground = Ink.Brush(Palette.White(0.45)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            DockPanel.SetDock(time, Dock.Right);
            line.Children.Add(time);
            line.Children.Add(titleLine);
            stack.Children.Insert(0, line);
        }
        if (chips.Children.Count > 0) stack.Children.Add(chips);

        var dock = new DockPanel();
        DockPanel.SetDock(Mascot, Dock.Left);
        dock.Children.Add(Mascot);
        dock.Children.Add(stack);
        Child = dock;
        IslandMascot.Shared.Attach(Mascot, s.Id);
        ToolTip = MenuModel.RowToolTip(s, now);
        AutomationProperties.SetName(this, SessionRowContent.For(s).PlainTitle);
        MouseLeftButtonUp += (_, _) => onClick(s);
        if (onMenu is not null)
            MouseRightButtonUp += (_, e) => { e.Handled = true; onMenu(s, this); };
        if (onDrop is not null)
        {
            // Only a drop the person made, and only onto this row (`DropToAgentHost`).
            AllowDrop = true;
            DragOver += (_, e) =>
            {
                e.Effects = Extras.DropToAgentHost.Accepts(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            Drop += (_, e) =>
            {
                e.Handled = true;
                var paths = Extras.DropToAgentHost.PathsFrom(e.Data);
                if (paths.Count > 0) onDrop(s, paths);
            };
        }
    }

    private static TextBlock Line(string lead, string text)
    {
        var t = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 11 };
        t.Inlines.Add(new Run(lead) { Foreground = Ink.Brush(Palette.White(0.4)) });
        t.Inlines.Add(new Run(text) { Foreground = Ink.Brush(Palette.White(0.6)) });
        return t;
    }

    private static FrameworkElement Chip(IslandRowText.Chip c)
    {
        var b = new Border
        {
            BorderBrush = Ink.Brush(c.Tint & 0x66FFFFFF),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(5, 0, 5, 1),
            Margin = new Thickness(0, 0, 5, 2),
            Child = new TextBlock { Text = c.Text, FontSize = 10, Foreground = Ink.Brush(c.Tint) },
            ToolTip = c.ToolTip,
        };
        if (c.Spoken is not null) AutomationProperties.SetName(b, c.Spoken);
        return b;
    }
}

/// The collapsed island (macOS `IslandPillView`): the mascot, a short line — the rotating
/// verb, or what is waiting — and how many sessions there are. One fixed width, always;
/// the three are centred as a group inside it, so an idle mark sits in the middle rather
/// than hugging a corner of all that black.
public sealed class IslandPillView : Grid
{
    private readonly IslandMascotView _mark = new() { Height = 18, MaxWidth = 48, MarkHeight = 17, Margin = new Thickness(0, 0, 8, 0) };
    /// The picture as the renderer handed it, before `IslandMascot` decorated it.
    private ImageSource? _raw;

    /// The mark, for the sparkle, the confetti and the carry-in.
    public IslandMascotView Mark => _mark;
    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas");
    private readonly TextBlock _text = new() { FontSize = 11.5, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _countText = new() { FontFamily = Mono, FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromArgb(166, 255, 255, 255)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    /// "3" in a rounded slug — how many sessions the pill is standing in for.
    private readonly Border _badge;

    public IslandPillView()
    {
        _badge = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(31, 255, 255, 255)),
            CornerRadius = new CornerRadius(4),
            MinWidth = 18,
            Height = 16,
            Padding = new Thickness(5, 0, 5, 0),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _countText,
        };
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 4, 0),
        };
        row.Children.Add(_mark);
        row.Children.Add(_text);
        row.Children.Add(_badge);
        Children.Add(row);
        Height = IslandHost.PillHeight;
    }

    public void Configure(ImageSource? mark, string text, int count, uint? tint)
    {
        _raw = mark;
        _mark.Source = IslandMascot.Shared.Decorate(mark);
        _mark.Visibility = mark is null ? Visibility.Collapsed : Visibility.Visible;
        _mark.Margin = text.Length == 0 ? new Thickness(0) : new Thickness(0, 0, 8, 0);
        _text.Text = text;
        _text.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        // The working voice is mono; a confirmation flash ("✓ Allowed") speaks in its own
        // colour and drops it for a moment.
        _text.Foreground = tint is { } t ? Ink.Brush(t) : new SolidColorBrush(Color.FromArgb(230, 255, 255, 255));
        _text.FontFamily = tint is null ? Mono : SystemFonts.MessageFontFamily;
        _text.FontSize = tint is null ? 11.5 : 12.5;
        _text.FontWeight = tint is null ? FontWeights.Medium : FontWeights.SemiBold;
        _countText.Text = count.ToString();
        _badge.Visibility = count > 1 ? Visibility.Visible : Visibility.Collapsed;
        FitText();
        AutomationProperties.SetName(this, text.Length == 0 ? "AgentBar" : text);
    }

    public void Update(ImageSource? mark)
    {
        _raw = mark;
        _mark.Source = IslandMascot.Shared.Decorate(mark);
        FitText();
    }

    /// The words get what the mark and the count leave of the fixed width, so a long
    /// line ("away · 1 waiting") ends in an ellipsis inside the pill, never past it.
    private void FitText()
    {
        var mark = _mark.Visibility == Visibility.Visible ? _mark.MarkWidth + _mark.Margin.Right : 0;
        var badge = _badge.Visibility == Visibility.Visible ? 26 : 0;
        _text.MaxWidth = Math.Max(24, IslandGeometry.PillWidth - mark - badge - 8 - 16);
    }

    /// The same picture again, decorated as the mascot looks now (a glance, a blink,
    /// a breath, a wave frame).
    public void Redecorate() => _mark.Source = IslandMascot.Shared.Decorate(_raw);

    /// The middle of the mark on screen, in physical pixels; null while it is not shown.
    public Point? MarkCentreOnScreen()
    {
        if (!_mark.IsVisible || _mark.ActualWidth <= 0 || PresentationSource.FromVisual(_mark) is null) return null;
        return _mark.PointToScreen(new Point(_mark.ActualWidth / 2, _mark.ActualHeight / 2));
    }
}

/// The day, along the bottom of the island (macOS `TodayStripView`) — as a sentence, as
/// a shape, or both. The two halves are off by default and switch on separately: the
/// panel's whole argument is that it stays small, and the same numbers are a click away
/// under ⋯. The line is the menu's Today headline; the bars are one per session that
/// finished today, oldest on the left, red for a failure.
public static class TodayStripView
{
    public const string TotalKey = "islandTodayTotal";
    public const string BarsKey = "islandTodayBars";
    public static bool ShowsTotal => SurfacePrefs.Shared.GetBool(TotalKey) ?? false;
    public static bool ShowsBars => SurfacePrefs.Shared.GetBool(BarsKey) ?? false;
    public static bool Enabled => ShowsTotal || ShowsBars;

    /// Past this the bars are thinner than the gaps between them; the oldest fall off the
    /// left with a count in their place.
    public const int MaxBars = 30;
    private const double BarHeight = 6, BarGap = 2, BarFloor = 3, OverflowWidth = 20;

    public static FrameworkElement? Make(double width)
    {
        if (!Enabled) return null;
        var (headline, entries) = Seams.History.Today();
        if (entries.Count == 0) return null;
        var stack = new StackPanel { Width = width };
        if (ShowsTotal)
            stack.Children.Add(new TextBlock { Text = headline, FontSize = 10, Foreground = IslandInk.Quiet, TextTrimming = TextTrimming.CharacterEllipsis });
        if (ShowsBars)
            stack.Children.Add(Bars(entries, width, ShowsTotal ? 5 : 0));
        return stack;
    }

    /// One bar per session: longer worked, wider bar. Widths are square-rooted, not
    /// linear — a real day is one eight-hour session and a handful of two-minute ones,
    /// and drawn to scale the short ones vanish. A session nobody could time takes the
    /// floor width and is drawn half-lit: it must not be given an invented share of the
    /// day, nor dropped. The real numbers are in each bar's tooltip.
    private static FrameworkElement Bars(IReadOnlyList<HistoryLine> newestFirst, double width, double top)
    {
        var all = newestFirst.Reverse().ToList();
        var shown = all.Skip(Math.Max(0, all.Count - MaxBars)).ToList();
        var overflow = all.Count - shown.Count;
        var canvas = new Canvas { Width = width, Height = BarHeight, Margin = new Thickness(0, top, 0, 0) };
        var leading = overflow > 0 ? OverflowWidth : 0;
        if (overflow > 0)
            canvas.Children.Add(new TextBlock { Text = $"+{overflow}", FontSize = 8, Foreground = IslandInk.Quiet, Margin = new Thickness(0, -3, 0, 0) });
        var n = shown.Count;
        var extra = Math.Max(0, width - leading - (n - 1) * BarGap - n * BarFloor);
        var weights = shown.Select(e => e.Worked is { } w && w > 0 ? Math.Sqrt(w) : 0).ToList();
        var total = weights.Sum();
        var x = leading;
        for (var i = 0; i < n; i++)
        {
            var e = shown[i];
            var w = BarFloor + (total > 0 ? extra * (weights[i] / total) : extra / n);
            var brand = Core.Agents.Agent.ById(e.AgentId).Brand;
            var tint = e.Failed ? 0xFFFF736Bu : e.Worked is null ? (brand & 0x00FFFFFF) | 0x73000000u : brand;
            var bar = new Border
            {
                Width = w, Height = BarHeight, CornerRadius = new CornerRadius(BarHeight / 2),
                Background = Ink.Brush(tint), ToolTip = e.Text,
            };
            Canvas.SetLeft(bar, x);
            canvas.Children.Add(bar);
            x += w + BarGap;
        }
        return canvas;
    }
}

/// Which display the island lives on, picked the way Windows' own Display settings
/// shows them (macOS `DisplayPicker`): a tile per monitor, the chosen one ticked, plus
/// "Follow the pointer". The tile geometry is Core's `DisplayPickerLayout`; Settings and the welcome window host it.
public sealed class DisplayPicker : StackPanel
{
    public event Action? Changed;

    public DisplayPicker(double available)
    {
        Rebuild(available);
    }

    public void Rebuild(double available)
    {
        Children.Clear();
        var monitors = IslandMonitors.All();
        var choice = IslandScreen.Read(SurfacePrefs.Shared);
        var wrap = new WrapPanel { MaxWidth = DisplayPickerLayout.LineWidth(DisplayPickerLayout.TilesPerRow(available)) };
        foreach (var m in monitors)
        {
            var picked = choice is IslandScreen.Choice.Pinned p && p.Id == m.Id;
            var tile = new Button
            {
                Width = DisplayPickerLayout.TileWidth,
                Height = DisplayPickerLayout.TileHeight,
                Margin = new Thickness(0, 0, DisplayPickerLayout.Spacing, DisplayPickerLayout.Spacing),
                Content = new TextBlock { Text = (picked ? "✓ " : "") + DisplayPickerLayout.ShortName(m.Name) + (m.Primary ? "\nMain" : ""), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap },
                FontWeight = picked ? FontWeights.SemiBold : FontWeights.Normal,
            };
            AutomationProperties.SetName(tile, m.Name);
            tile.Click += (_, _) => Pick(new IslandScreen.Choice.Pinned(m.Id), available);
            wrap.Children.Add(tile);
        }
        Children.Add(wrap);
        var follow = new CheckBox { Content = "Follow the pointer", IsChecked = choice is IslandScreen.Choice.FollowsPointer };
        follow.Click += (_, _) => Pick(IslandScreen.Choice.Pointer, available);
        Children.Add(follow);
        if (IslandScreen.PinnedDisplayMissing(choice, monitors.Select(m => (string?)m.Id)))
            Children.Add(new TextBlock { Text = "The chosen display isn't connected — the island follows the pointer until it is.", Foreground = SystemColors.GrayTextBrush, TextWrapping = TextWrapping.Wrap });
    }

    private void Pick(IslandScreen.Choice c, double available)
    {
        if (IslandScreen.Write(SurfacePrefs.Shared, c)) Changed?.Invoke();
        Rebuild(available);
    }
}
