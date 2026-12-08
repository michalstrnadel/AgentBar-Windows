using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AgentBar.Awake;
using AgentBar.Core.Blast;
using AgentBar.Core.Rules;
using AgentBar.Surfaces;

namespace AgentBar.Decisions;

/// The few things every decisions view draws the same way: the colours that carry a
/// meaning (allow, deny, caution), small text, and the inline link-style button. The
/// cards and rows come from `SettingsChrome`, the shared settings furniture until the
/// Settings window's own lands.
internal static class DecisionsChrome
{
    public static readonly Brush Allow = SettingsChrome.Frozen(Color.FromRgb(0x10, 0x8A, 0x3E));
    public static readonly Brush Deny = SettingsChrome.Frozen(Color.FromRgb(0xC4, 0x2B, 0x1C));
    public static readonly Brush Caution = SettingsChrome.Frozen(Color.FromRgb(0xC2, 0x6A, 0x00));
    public static readonly Brush Quiet = SettingsChrome.Frozen(Color.FromArgb(0x99, 0x80, 0x80, 0x80));
    public static readonly FontFamily Mono = new("Cascadia Mono, Consolas, Courier New");

    public static TextBlock Text(string text, double size = 11.5, Brush? colour = null, bool wraps = false,
                                 bool mono = false, FontWeight? weight = null)
    {
        var t = new TextBlock
        {
            Text = text,
            FontSize = size,
            Foreground = colour ?? SettingsChrome.Text,
            TextWrapping = wraps ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = wraps ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            FontWeight = weight ?? FontWeights.Normal,
        };
        if (mono) t.FontFamily = Mono;
        return t;
    }

    /// A button drawn as a link: the inline actions under a rule.
    public static Button Inline(string title, RoutedEventHandler click, string? tooltip = null)
    {
        var b = new Button
        {
            Content = title,
            FontSize = 11,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = new SolidColorBrush(SettingsChrome.Accent),
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = tooltip,
            VerticalAlignment = VerticalAlignment.Center,
        };
        b.Click += click;
        return b;
    }

    public static Button Small(string title, RoutedEventHandler click, string? tooltip = null)
    {
        var b = new Button { Content = title, FontSize = 11, Padding = new Thickness(8, 2, 8, 2), ToolTip = tooltip };
        b.Click += click;
        return b;
    }

    public static Brush Tint(BlastRadius.Severity s) => s switch
    {
        BlastRadius.Severity.High => Deny,
        BlastRadius.Severity.Medium => Caution,
        _ => SettingsChrome.Secondary,
    };

    public static Brush Tint(RuleText.Tone tone) => tone switch
    {
        RuleText.Tone.Refused => Deny,
        RuleText.Tone.Caution => Caution,
        RuleText.Tone.Yes => Allow,
        _ => SettingsChrome.Secondary,
    };

    /// Asks one question with a yes and a no, on the window the view is in.
    public static bool Confirm(DependencyObject from, string title, string text, string yes, string no)
    {
        var owner = Window.GetWindow(from);
        // MessageBox has no custom button titles; the question is worded so Yes and No
        // read as `yes` and `no`.
        var r = owner is null
            ? MessageBox.Show($"{text}\n\nYes: {yes}    No: {no}", title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
            : MessageBox.Show(owner, $"{text}\n\nYes: {yes}    No: {no}", title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        return r == MessageBoxResult.Yes;
    }

    public static void Tell(DependencyObject from, string title, string text)
    {
        var owner = Window.GetWindow(from);
        if (owner is null) MessageBox.Show(text, title, MessageBoxButton.OK, MessageBoxImage.Information);
        else MessageBox.Show(owner, text, title, MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
