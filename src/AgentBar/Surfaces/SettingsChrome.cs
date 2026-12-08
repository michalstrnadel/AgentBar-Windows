using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Win32;

namespace AgentBar.Surfaces;

/// The Settings window's furniture (macOS `SettingsChrome`) — cards of rows, a header, a
/// caption, a switch — that every settings page is built from, the Keep Awake pages
/// first. Plain WPF, built in code like the AppKit original, and drawn from system
/// colours so it sits in a light or dark host. A new preference joins a page or earns
/// one, and never lengthens a column (CLAUDE.md rule 2).
internal static class SettingsChrome
{
    public static class Space
    {
        public const double Tight = 6;
        public const double Row = 10;
    }

    public static Brush Text => SystemColors.ControlTextBrush;
    public static Brush Secondary => SystemColors.GrayTextBrush;
    private static readonly Brush CardFill = Frozen(Color.FromArgb(0x0C, 0x80, 0x80, 0x80));
    private static readonly Brush CardStroke = Frozen(Color.FromArgb(0x26, 0x80, 0x80, 0x80));
    private static readonly Brush Hairline = Frozen(Color.FromArgb(0x26, 0x80, 0x80, 0x80));

    /// The system accent (Settings ▸ Personalization ▸ Colors), stored ABGR by DWM.
    public static Color Accent
    {
        get
        {
            try
            {
                if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM", "AccentColor", null) is int abgr)
                {
                    var v = unchecked((uint)abgr);
                    return Color.FromRgb((byte)v, (byte)(v >> 8), (byte)(v >> 16));
                }
            }
            catch (System.Security.SecurityException) { }
            return Color.FromRgb(0x00, 0x78, 0xD4);
        }
    }

    /// macOS's systemYellow: "on, but paused", so a held-back cup never reads as working.
    public static readonly Color Paused = Color.FromRgb(0xFF, 0xD6, 0x0A);

    public static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public static TextBlock Header(string text) => new()
    {
        Text = text,
        Foreground = Secondary,
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(4, 14, 4, 6),
    };

    public static TextBlock Caption(string text) => new()
    {
        Text = text,
        Foreground = Secondary,
        FontSize = 11.5,
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center,
    };

    public static TextBlock Title(string text, double size = 13.5, FontWeight? weight = null) => new()
    {
        Text = text,
        Foreground = Text,
        FontSize = size,
        FontWeight = weight ?? FontWeights.Normal,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    /// A rounded card; each row after the first gets a hairline above it.
    public static Border Card(params FrameworkElement[] rows)
    {
        var stack = new StackPanel();
        for (var i = 0; i < rows.Length; i++)
        {
            if (i > 0) stack.Children.Add(new Border { Height = 1, Background = Hairline, Margin = new Thickness(14, 0, 0, 0) });
            stack.Children.Add(rows[i]);
        }
        return new Border
        {
            Background = CardFill,
            BorderBrush = CardStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = stack,
            Margin = new Thickness(0, 0, 0, 4),
        };
    }

    /// A title (and, when given, a subtitle under it) on the left, the control on the right.
    public static FrameworkElement Row(string title, string? subtitle, FrameworkElement control)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Title(title));
        if (subtitle is not null)
        {
            var sub = Caption(subtitle);
            sub.Margin = new Thickness(0, 2, 0, 0);
            text.Children.Add(sub);
        }
        return CustomRow(Line(text, control));
    }

    public static FrameworkElement Row(string title, FrameworkElement control) => Row(title, null, control);

    public static FrameworkElement CustomRow(FrameworkElement content, double minHeight = 44) => new Border
    {
        Padding = new Thickness(14, Space.Row, 14, Space.Row),
        MinHeight = minHeight,
        Child = content,
    };

    /// Label left, control right, the gap between them taking the slack.
    public static FrameworkElement Line(FrameworkElement label, FrameworkElement control)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        label.VerticalAlignment = VerticalAlignment.Center;
        control.VerticalAlignment = VerticalAlignment.Center;
        control.Margin = new Thickness(12, 0, 0, 0);
        Grid.SetColumn(label, 0);
        Grid.SetColumn(control, 1);
        grid.Children.Add(label);
        grid.Children.Add(control);
        return grid;
    }

    public static StackPanel Horizontal(params FrameworkElement[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        for (var i = 0; i < items.Length; i++)
        {
            items[i].VerticalAlignment = VerticalAlignment.Center;
            if (i > 0) items[i].Margin = new Thickness(Space.Tight, 0, 0, 0);
            p.Children.Add(items[i]);
        }
        return p;
    }

    public static Button SmallButton(string title, Action onClick)
    {
        var b = new Button { Content = title, Padding = new Thickness(10, 2, 10, 2), FontSize = 12 };
        b.Click += (_, _) => onClick();
        return b;
    }

    public static AwakeSwitch Toggle(string accessibleName, Action onChange)
    {
        var s = new AwakeSwitch();
        System.Windows.Automation.AutomationProperties.SetName(s, accessibleName);
        s.Click += (_, _) => onChange();
        return s;
    }

    public static ComboBox Popup<T>(IEnumerable<(string Title, T Value)> items, Action onChange)
    {
        var c = new ComboBox { MinWidth = 110, FontSize = 12 };
        foreach (var (title, value) in items) c.Items.Add(new ComboBoxItem { Content = title, Tag = value });
        // Every change, the page's own `Select` during a reload included: pages ignore
        // what they set themselves while reloading.
        c.SelectionChanged += (_, _) => onChange();
        return c;
    }

    public static void Select<T>(ComboBox c, T value)
    {
        foreach (ComboBoxItem item in c.Items)
        {
            if (Equals(item.Tag, value))
            {
                c.SelectedItem = item;
                return;
            }
        }
    }

    public static T? Selected<T>(ComboBox c) => c.SelectedItem is ComboBoxItem { Tag: T v } ? v : default;

    public static bool TrySelected<T>(ComboBox c, out T value)
    {
        if (c.SelectedItem is ComboBoxItem { Tag: T v })
        {
            value = v;
            return true;
        }
        value = default!;
        return false;
    }

    /// Hides a row of a card and the hairline above it, so a hidden row leaves no double
    /// line behind.
    public static void Show(FrameworkElement row, bool visible)
    {
        row.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (row.Parent is not Panel panel) return;
        var i = panel.Children.IndexOf(row);
        if (i > 0 && panel.Children[i - 1] is UIElement line) line.Visibility = row.Visibility;
    }
}

/// An on/off switch: a pill track with a round knob, the accent when on. A ToggleButton
/// with no template, drawn in `OnRender`, so it keeps the button's keyboard, click and
/// UI Automation (Toggle pattern) behaviour without a theme to fight.
internal sealed class AwakeSwitch : ToggleButton
{
    public AwakeSwitch()
    {
        Template = null;
        Width = 38;
        Height = 22;
        Focusable = true;
        Cursor = System.Windows.Input.Cursors.Hand;
        FocusVisualStyle = null;
    }

    public bool On
    {
        get => IsChecked == true;
        set => IsChecked = value;
    }

    protected override Size MeasureOverride(Size constraint) => new(Width, Height);

    protected override void OnChecked(RoutedEventArgs e)
    {
        base.OnChecked(e);
        InvalidateVisual();
    }

    protected override void OnUnchecked(RoutedEventArgs e)
    {
        base.OnUnchecked(e);
        InvalidateVisual();
    }

    protected override void OnIsKeyboardFocusedChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnIsKeyboardFocusedChanged(e);
        InvalidateVisual();
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == IsEnabledProperty) InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        var r = h / 2;
        var on = IsChecked == true;
        var track = on ? new SolidColorBrush(SettingsChrome.Accent) : new SolidColorBrush(Color.FromArgb(0x55, 0x80, 0x80, 0x80));
        dc.PushOpacity(IsEnabled ? 1 : 0.45);
        dc.DrawRoundedRectangle(track, IsKeyboardFocused ? new Pen(SystemColors.HighlightBrush, 2) : null,
                                new Rect(0, 0, w, h), r, r);
        var knob = new Point(on ? w - r : r, r);
        dc.DrawEllipse(Brushes.White, new Pen(new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0)), 0.5), knob, r - 2.5, r - 2.5);
        dc.Pop();
    }
}

/// "18:00" in a text field with a stepper, the WPF stand-in for AppKit's hour-minute date
/// picker. Arrow keys and the buttons move it a minute; typing commits on Enter or on
/// leaving the field, and anything unreadable reverts.
internal sealed class TimeField : StackPanel
{
    private readonly TextBox box = new() { Width = 54, FontSize = 12, VerticalContentAlignment = VerticalAlignment.Center };
    private int minutes;
    public event Action? Changed;

    public TimeField()
    {
        Orientation = Orientation.Horizontal;
        var up = new RepeatButton { Content = "▲", FontSize = 7, Width = 16, Height = 11, Padding = new Thickness(0) };
        var down = new RepeatButton { Content = "▼", FontSize = 7, Width = 16, Height = 11, Padding = new Thickness(0) };
        System.Windows.Automation.AutomationProperties.SetName(up, "Later");
        System.Windows.Automation.AutomationProperties.SetName(down, "Earlier");
        up.Click += (_, _) => Step(1);
        down.Click += (_, _) => Step(-1);
        var stepper = new StackPanel { Margin = new Thickness(2, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        stepper.Children.Add(up);
        stepper.Children.Add(down);
        Children.Add(box);
        Children.Add(stepper);
        box.LostKeyboardFocus += (_, _) => Commit();
        box.PreviewKeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case System.Windows.Input.Key.Enter: Commit(); e.Handled = true; break;
                case System.Windows.Input.Key.Up: Step(1); e.Handled = true; break;
                case System.Windows.Input.Key.Down: Step(-1); e.Handled = true; break;
            }
        };
    }

    public int Minutes
    {
        get => minutes;
        set
        {
            minutes = ((value % 1440) + 1440) % 1440;
            box.Text = Core.Awake.KeepAwakePolicy.Clock(minutes);
        }
    }

    private void Step(int by)
    {
        Minutes = minutes + by;
        Changed?.Invoke();
    }

    private void Commit()
    {
        var parts = box.Text.Trim().Split(':', '.');
        if (parts.Length == 2
            && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var h) && h is >= 0 and < 24
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var m) && m is >= 0 and < 60)
        {
            var next = h * 60 + m;
            var moved = next != minutes;
            Minutes = next;
            if (moved) Changed?.Invoke();
        }
        else
        {
            Minutes = minutes;
        }
    }
}
