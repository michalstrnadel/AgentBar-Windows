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

    public Image Mascot { get; } = new() { Width = 22, Height = 22, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Top };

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
            Mascot.Source = SpriteCatalog.For(s.AgentId).Resting;
        }
        else
        {
            Padding = new Thickness(4, 2, 4, 2);
            var title = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
            title.Inlines.Add(new Run("● ") { FontSize = 8, Foreground = Ink.Brush(IslandRowText.Dot(s)) });
            title.Inlines.Add(new Run(IslandRowText.CompactTitle(s)) { FontSize = 12, FontWeight = FontWeights.Medium, Foreground = IslandInk.Primary });
            stack.Children.Add(title);
            Mascot.Width = Mascot.Height = 16;
            Mascot.Source = SpriteCatalog.For(s.AgentId).Resting;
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
        if (s.Elapsed(now) is { } e) chips.Children.Add(new TextBlock { Text = e, FontSize = 9, FontFamily = new FontFamily("Cascadia Mono, Consolas"), Foreground = Ink.Brush(Palette.White(0.45)), VerticalAlignment = VerticalAlignment.Center });
        if (chips.Children.Count > 0) stack.Children.Add(chips);

        var dock = new DockPanel();
        DockPanel.SetDock(Mascot, Dock.Left);
        dock.Children.Add(Mascot);
        dock.Children.Add(stack);
        Child = dock;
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
/// verb, or what is waiting — and how many sessions there are. One fixed width, always.
public sealed class IslandPillView : DockPanel
{
    private readonly Image _mark = new() { Width = 20, Height = 20, Margin = new Thickness(10, 0, 6, 0) };
    private readonly TextBlock _text = new() { FontSize = 12, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _count = new() { FontSize = 10.5, Foreground = IslandInk.Quiet, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 12, 0) };

    public IslandPillView()
    {
        LastChildFill = true;
        SetDock(_mark, Dock.Left);
        SetDock(_count, Dock.Right);
        Children.Add(_mark);
        Children.Add(_count);
        Children.Add(_text);
        Height = IslandHost.PillHeight;
    }

    public void Configure(ImageSource? mark, string text, int count, uint? tint)
    {
        _mark.Source = mark;
        _mark.Visibility = mark is null ? Visibility.Collapsed : Visibility.Visible;
        _text.Text = text;
        _text.Foreground = tint is { } t ? Ink.Brush(t) : IslandInk.Primary;
        _text.Margin = mark is null ? new Thickness(14, 0, 0, 0) : new Thickness(0);
        _count.Text = count > 1 ? count.ToString() : "";
        AutomationProperties.SetName(this, text.Length == 0 ? "AgentBar" : text);
    }

    public void Update(ImageSource? mark) => _mark.Source = mark;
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

/// The island's own touches on the mascot (macOS `IslandMascot`). The macOS original
/// adds gaze, pokes, a wave on launch and a finish sparkle, all opt-in and all off with
/// Reduce Motion. Windows keeps the one cue that carries information — a short scale
/// pulse when a session finishes — and leaves the rest as a platform gap for now.
public static class IslandMascot
{
    /// Core's key (`MascotPersonality.Prefs.Key`), the one Settings ▸ General writes.
    public const string PersonalityKey = Core.Mascot.MascotPersonality.Prefs.Key;
    public static bool Plays => (SurfacePrefs.Shared.GetBool(PersonalityKey) ?? false) && SystemParameters.ClientAreaAnimation;

    /// A turn just finished in the pill: one small pulse.
    public static void Celebrate(FrameworkElement mark)
    {
        if (!Plays) return;
        var scale = new ScaleTransform(1, 1, mark.ActualWidth / 2, mark.ActualHeight / 2);
        mark.RenderTransform = scale;
        var anim = new System.Windows.Media.Animation.DoubleAnimation(1, 1.25, TimeSpan.FromSeconds(0.14)) { AutoReverse = true };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
    }
}

/// Which display the island lives on, picked the way Windows' own Display settings
/// shows them (macOS `DisplayPicker`): a tile per monitor, the chosen one ticked, plus
/// "Follow the pointer". The tile geometry is Core's `DisplayPickerLayout`. Built for
/// the Settings window (later wave) to host.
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
