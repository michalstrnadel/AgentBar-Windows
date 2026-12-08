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

namespace AgentBar.Island;

/// One session inside the island (macOS `IslandRowView`). The first row is the hero —
/// the session the panel is about right now: boxed, with the mark, a bold name and a
/// status line that says in colour what it wants. The rest are quiet one-liners, so
/// several sessions still fit. Clicking either jumps to the session.
public sealed class IslandRowView : Border
{
    public new enum Style { Hero, Compact }

    public Image Mascot { get; } = new() { Width = 22, Height = 22, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Top };

    public IslandRowView(Session s, Style style, bool showModel, double width, Action<Session> onClick)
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
            if (s.State.IsWorking() && s.Activity.Count > 0)
                stack.Children.Add(new TextBlock { Text = string.Join(" · ", s.Activity), FontSize = 10.5, Foreground = IslandInk.Quiet, TextTrimming = TextTrimming.CharacterEllipsis });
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
        foreach (var c in IslandRowText.Chips(s, compact, showModel, now)) chips.Children.Add(Chip(c));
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

/// The day along the bottom of the island (macOS `TodayStripView`) — as a sentence.
/// Off by default: the panel's whole argument is that it stays small, and the same
/// numbers are a click away under ⋯. TODO(port/recap): the bars half reads
/// `HistoryDigest`'s per-session spans, which land with Your Day.
public static class TodayStripView
{
    public const string TotalKey = "islandTodayTotal";
    public const string BarsKey = "islandTodayBars";
    public static bool Enabled => (SurfacePrefs.Shared.GetBool(TotalKey) ?? false) || (SurfacePrefs.Shared.GetBool(BarsKey) ?? false);

    public static FrameworkElement? Make(double width)
    {
        if (!Enabled) return null;
        var (headline, _) = Seams.History.Today();
        if (headline.Length == 0) return null;
        return new TextBlock { Text = "Today  " + headline, FontSize = 11, Foreground = IslandInk.Quiet, Width = width, TextTrimming = TextTrimming.CharacterEllipsis };
    }
}

/// The island's own touches on the mascot (macOS `IslandMascot`). The macOS original
/// adds gaze, pokes, a wave on launch and a finish sparkle, all opt-in and all off with
/// Reduce Motion. Windows keeps the one cue that carries information — a short scale
/// pulse when a session finishes — and leaves the rest as a platform gap for now.
public static class IslandMascot
{
    public const string PersonalityKey = "mascotPersonality";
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
