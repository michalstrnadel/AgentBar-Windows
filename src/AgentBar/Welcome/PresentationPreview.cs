using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using AgentBar.Core.Surfaces;

namespace AgentBar.Welcome;

/// What each presentation looks like (macOS `PresentationPreview`): a sketch of a
/// screen, with the island at the top edge and the tray icon by the clock at the bottom,
/// each drawn only when the chosen mode shows it.
///
/// macOS paints the live mascot from a `MascotDriver` of its own into the sketch. Here the
/// marks are flat shapes: the tray's renderer draws into an `Icon` for the notification
/// area, and a second driver ticking at 12.5 fps for a preview is not worth its cost.
public sealed class PresentationPreview : Canvas
{
    private const double W = 480, H = 120;
    private Presentation _mode = Presentation.MenuBar;

    public PresentationPreview()
    {
        Width = W;
        Height = H;
        ClipToBounds = true;
        Draw();
    }

    public Presentation Mode
    {
        get => _mode;
        set { _mode = value; Draw(); }
    }

    private void Draw()
    {
        Children.Clear();
        var accent = (Color)ColorConverter.ConvertFromString("#3B82F6");
        Add(new Rectangle
        {
            Width = W, Height = H, RadiusX = 8, RadiusY = 8,
            Fill = new LinearGradientBrush(Color.FromRgb(0x2B, 0x3A, 0x55), Color.FromRgb(0x4A, 0x5D, 0x80), 90),
        }, 0, 0);
        // The taskbar, and the clock at its right end.
        Add(new Rectangle { Width = W, Height = 22, Fill = new SolidColorBrush(Color.FromArgb(0xE6, 0x1E, 0x1E, 0x22)) }, 0, H - 22);
        Add(new TextBlock { Text = "12:41", Foreground = Brushes.White, FontSize = 10 }, W - 40, H - 18);

        if (_mode.ShowsIsland())
        {
            var pill = new Border
            {
                Width = 116, Height = 22, CornerRadius = new CornerRadius(0, 0, 11, 11),
                Background = Brushes.Black,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(10, 0, 0, 0),
                    Children =
                    {
                        new Ellipse { Width = 9, Height = 9, Fill = new SolidColorBrush(accent) },
                        new TextBlock { Text = "  Thinking…", Foreground = Brushes.White, FontSize = 10 },
                    },
                },
            };
            Add(pill, (W - 116) / 2, 0);
        }
        if (_mode.ShowsStatusItem())
            Add(new Ellipse { Width = 12, Height = 12, Fill = new SolidColorBrush(accent) }, W - 60, H - 17);
    }

    private void Add(UIElement e, double x, double y)
    {
        SetLeft(e, x);
        SetTop(e, y);
        Children.Add(e);
    }
}
