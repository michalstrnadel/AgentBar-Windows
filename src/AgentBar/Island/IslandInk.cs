using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AgentBar.Core.Surfaces;
using AgentBar.Rendering;

namespace AgentBar.Surfaces;

/// The island's inks on its black. The quietest line the island draws still has to
/// read: white at 30–38 % came to about 3:1, under the 4.5:1 small text needs. 55 % is
/// about 6:1; with Windows' high-contrast setting on it is 75 %.
public static class IslandInk
{
    public static Brush Quiet => Ink.Brush(Palette.IslandQuiet(SystemParameters.HighContrast));
    public static Brush Primary { get; } = Ink.Brush(Palette.White(0.92));
    public static Brush Secondary { get; } = Ink.Brush(Palette.White(0.7));
    /// The quiet rounded box a command or a plan sits in.
    public static Brush Box { get; } = Ink.Brush(Palette.White(0.08));
    public static Brush Black { get; } = Ink.Brush(0xFF000000);
    public static Brush Warning { get; } = Ink.Brush(Palette.SystemOrange);

    /// A button drawn for the panel's black rather than the system's light chrome.
    public static void StyleQuietButton(Button b, bool prominent = false)
    {
        b.Foreground = prominent ? Black : Primary;
        b.Background = prominent ? Ink.Brush(Palette.White(0.92)) : Ink.Brush(Palette.White(0.14));
        b.BorderThickness = new Thickness(0);
        b.Template = RoundedTemplate();
    }

    /// A link-like text button (Always allow, Deny with a note…).
    public static Button Link(string title, System.Action onClick, bool emphasised = false, string? toolTip = null)
    {
        var b = new Button
        {
            Content = title,
            ToolTip = toolTip,
            Foreground = emphasised ? Primary : Quiet,
            FontWeight = emphasised ? FontWeights.SemiBold : FontWeights.Normal,
            FontSize = 11.5,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Cursor = System.Windows.Input.Cursors.Hand,
            Template = PlainTemplate(),
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    private static ControlTemplate? _rounded, _plain;

    private static ControlTemplate RoundedTemplate()
    {
        if (_rounded is not null) return _rounded;
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(content);
        _rounded = new ControlTemplate(typeof(Button)) { VisualTree = border };
        _rounded.Seal();
        return _rounded;
    }

    private static ControlTemplate PlainTemplate()
    {
        if (_plain is not null) return _plain;
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        _plain = new ControlTemplate(typeof(Button)) { VisualTree = content };
        _plain.Seal();
        return _plain;
    }
}
