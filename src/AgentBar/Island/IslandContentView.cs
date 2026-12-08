using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AgentBar.Core.Surfaces;

namespace AgentBar.Island;

/// The island's body (macOS `IslandContentView`): black, clipped to `IslandShape` —
/// square where it meets the top edge, rounded below, with an ear at each top corner once
/// it opens — and holding either the pill or the open panel. Everything in the window
/// outside the outline is transparent, and a transparent pixel of a layered window takes
/// no clicks: the strips beside the body stay the desktop's.
public sealed class IslandContentView : Grid
{
    /// Inner horizontal padding of the open panel.
    public const double HPad = 14;
    public const double VPad = 10;

    private readonly System.Windows.Shapes.Path _body = new() { Fill = Brushes.Black };
    private readonly ContentControl _content = new() { Focusable = false };
    private double _ear;

    public IslandContentView()
    {
        Children.Add(_body);
        Children.Add(_content);
        SizeChanged += (_, _) => Reshape();
    }

    /// The ear the current shape carries (zero for the pill).
    public double Ear
    {
        get => _ear;
        set
        {
            _ear = value;
            _content.Margin = new Thickness(value, 0, value, 0);
            Reshape();
        }
    }

    public object? Body
    {
        get => _content.Content;
        set => _content.Content = value;
    }

    private void Reshape()
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        _body.Data = Geometry(IslandShape.Path(w, h, IslandShape.Corner, _ear, flushTop: true));
    }

    public static Geometry Geometry(System.Collections.Generic.IReadOnlyList<IslandShape.Op> ops)
    {
        var figure = new PathFigure { IsClosed = true, IsFilled = true };
        foreach (var op in ops)
        {
            var p = new Point(op.X, op.Y);
            switch (op.Kind)
            {
                case IslandShape.OpKind.Move: figure.StartPoint = p; break;
                case IslandShape.OpKind.Line: figure.Segments.Add(new LineSegment(p, true)); break;
                case IslandShape.OpKind.Arc:
                    figure.Segments.Add(new ArcSegment(p, new Size(op.Radius, op.Radius), 0, false,
                        op.Clockwise ? SweepDirection.Clockwise : SweepDirection.Counterclockwise, true));
                    break;
            }
        }
        var g = new PathGeometry(new[] { figure });
        g.Freeze();
        return g;
    }
}
