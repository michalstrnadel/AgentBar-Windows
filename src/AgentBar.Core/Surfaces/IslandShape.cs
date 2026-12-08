namespace AgentBar.Core.Surfaces;

/// A point and a rectangle in device-independent pixels, y down (WPF's own space). Core
/// has no WPF types; the app converts.
public readonly record struct IslandPoint(double X, double Y);

public readonly record struct IslandRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public double MidX => X + Width / 2;
    public bool Contains(IslandPoint p) => p.X >= X && p.X < Right && p.Y >= Y && p.Y < Bottom;
}

/// The island's outline, as a path the content clips itself to.
///
/// Rounded below, always. On top it depends on what it hangs from. On Windows it always
/// hangs from the top edge of the monitor (there is no notch to centre it under, so it
/// sits flush with the edge instead): the top edge is square, so the panel and the edge
/// meet without a seam. A panel floating clear of an edge (`flushTop` false) rounds its
/// top corners like the bottom ones.
///
/// The open panel adds the one thing a square top corner gets wrong: hardware never
/// meets an edge at a right angle. A black rectangle hanging off the top edge with sharp
/// shoulders reads as a window parked there rather than as part of the screen. So the
/// open panel grows an *ear* at each top corner — a quarter-circle web that curves the
/// panel's side into the edge it hangs from.
///
/// The ears live outside the body: the panel's frame widens by one ear on each side
/// (`PanelWidth`) so the rows keep exactly the width they were laid out for. Everything
/// in that widened frame outside the path is transparent, and the window refuses hits
/// there, so the strips beside the body stay the desktop's to click.
///
/// The collapsed pill never gets ears. The ear grows with the panel's *height*: nothing
/// at pill height, full size a couple of dozen points later. That one rule lets a single
/// frame animation carry the whole shape.
public static class IslandShape
{
    /// The fillet's radius. Small on purpose.
    public const double EarWidth = 12;
    /// The body's corner radius.
    public const double Corner = 14;

    /// How wide the panel's frame must be for a body of `body` with ears of `ear` on
    /// either side. The body keeps its width; the frame pays for the ears.
    public static double PanelWidth(double body, double ear) => body + 2 * Math.Max(0, ear);

    /// The ear the current height earns: zero at (or under) the collapsed height, half a
    /// point per point of height after it, capped at `full`.
    public static double Ear(double full, double height, double collapsedHeight)
    {
        if (!(full > 0)) return 0;
        return Math.Min(full, Math.Max(0, height - collapsedHeight) / 2);
    }

    public enum OpKind { Move, Line, Arc }

    /// One step of the outline. `Arc` ends at (X, Y) with `Radius`, turning clockwise on
    /// screen when `Clockwise` (WPF's `SweepDirection.Clockwise`).
    public readonly record struct Op(OpKind Kind, double X, double Y, double Radius = 0, bool Clockwise = false);

    /// The outline for a frame of `width` × `height`, y down: y = 0 is the top edge, the
    /// one that meets the edge of the screen. `ear` is only honoured with `flushTop`: a
    /// floating bar has no edge for an ear to flow into. Both radii are clamped so a
    /// frame caught mid-animation at an odd size still gets a well-formed path.
    public static IReadOnlyList<Op> Path(double width, double height, double corner, double ear, bool flushTop)
    {
        var w = Math.Max(0, width);
        var h = Math.Max(0, height);
        var e = flushTop ? Math.Min(Math.Min(Math.Max(0, ear), w / 4), Math.Max(0, h - corner)) : 0;
        var bodyW = w - 2 * e;
        // A flush top only needs the corner to fit below the ear; a floating one rounds
        // both ends of the same side.
        var r = Math.Max(0, Math.Min(Math.Min(corner, bodyW / 2), flushTop ? h - e : h / 2));
        var b = new Builder(w / 2, 0);
        if (flushTop)
        {
            b.LineTo(w, 0);
            // Right ear: from the far top corner, curving down onto the body's side.
            if (e > 0) b.ArcCorner(w - e, 0, w - e, h, e);
        }
        else
        {
            b.ArcCorner(w, 0, w, h, r);
        }
        b.ArcCorner(w - e, h, e, h, r);
        b.ArcCorner(e, h, e, 0, r);
        if (flushTop)
        {
            // Left ear: up the body's side, curving out onto the top edge.
            if (e > 0) b.ArcCorner(e, 0, 0, 0, e);
            else b.LineTo(0, 0);
        }
        else
        {
            b.ArcCorner(0, 0, w, 0, r);
        }
        b.LineTo(w / 2, 0);
        return b.Ops;
    }

    /// The outline as a polygon, arcs cut into short chords — for hit testing and tests.
    public static IReadOnlyList<IslandPoint> Flatten(IReadOnlyList<Op> ops, int segmentsPerArc = 16)
    {
        var pts = new List<IslandPoint>();
        var cur = new IslandPoint(0, 0);
        foreach (var op in ops)
        {
            switch (op.Kind)
            {
                case OpKind.Move:
                case OpKind.Line:
                    cur = new IslandPoint(op.X, op.Y);
                    pts.Add(cur);
                    break;
                case OpKind.Arc:
                {
                    var end = new IslandPoint(op.X, op.Y);
                    if (ArcCenter(cur, end, op.Radius, op.Clockwise) is { } c)
                    {
                        var a0 = Math.Atan2(cur.Y - c.Y, cur.X - c.X);
                        var a1 = Math.Atan2(end.Y - c.Y, end.X - c.X);
                        var sweep = a1 - a0;
                        // Clockwise on screen (y down) is increasing angle.
                        if (op.Clockwise) { while (sweep < 0) sweep += 2 * Math.PI; }
                        else { while (sweep > 0) sweep -= 2 * Math.PI; }
                        for (var i = 1; i <= segmentsPerArc; i++)
                        {
                            var a = a0 + sweep * i / segmentsPerArc;
                            pts.Add(new IslandPoint(c.X + op.Radius * Math.Cos(a), c.Y + op.Radius * Math.Sin(a)));
                        }
                    }
                    else pts.Add(end);
                    cur = end;
                    break;
                }
            }
        }
        return pts;
    }

    /// Even-odd point-in-polygon.
    public static bool Contains(IReadOnlyList<IslandPoint> polygon, IslandPoint p)
    {
        var inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var a = polygon[i];
            var b = polygon[j];
            if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }

    public static (double MinX, double MinY, double MaxX, double MaxY) Bounds(IReadOnlyList<IslandPoint> polygon)
    {
        if (polygon.Count == 0) return (0, 0, 0, 0);
        return (polygon.Min(p => p.X), polygon.Min(p => p.Y), polygon.Max(p => p.X), polygon.Max(p => p.Y));
    }

    /// The centre of the radius-`r` circle through `a` and `b` on the side `clockwise` says
    /// (quarter-circle corners, so the short way round).
    private static IslandPoint? ArcCenter(IslandPoint a, IslandPoint b, double r, bool clockwise)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var d = Math.Sqrt(dx * dx + dy * dy);
        if (!(r > 0) || d < 1e-9 || d > 2 * r + 1e-9) return null;
        var mx = (a.X + b.X) / 2;
        var my = (a.Y + b.Y) / 2;
        var k = Math.Sqrt(Math.Max(0, r * r - d * d / 4)) / d;
        // For a clockwise (screen) sweep from a to b, the centre lies to the right of a→b.
        var sign = clockwise ? 1 : -1;
        return new IslandPoint(mx - sign * dy * k, my + sign * dx * k);
    }

    /// Tangent-arc corners, the way CoreGraphics' `addArc(tangent1End:tangent2End:)`
    /// draws them: from the current point, toward `corner`, turning onto the line to
    /// `next`, rounded by `radius`.
    private sealed class Builder
    {
        public readonly List<Op> Ops = new();
        private double _x, _y;

        public Builder(double x, double y)
        {
            _x = x;
            _y = y;
            Ops.Add(new Op(OpKind.Move, x, y));
        }

        public void LineTo(double x, double y)
        {
            if (Math.Abs(x - _x) < 1e-9 && Math.Abs(y - _y) < 1e-9) return;
            Ops.Add(new Op(OpKind.Line, x, y));
            _x = x;
            _y = y;
        }

        public void ArcCorner(double cx, double cy, double nx, double ny, double radius)
        {
            var ax = cx - _x;
            var ay = cy - _y;
            var bx = nx - cx;
            var by = ny - cy;
            var la = Math.Sqrt(ax * ax + ay * ay);
            var lb = Math.Sqrt(bx * bx + by * by);
            if (!(radius > 0) || la < 1e-9 || lb < 1e-9)
            {
                LineTo(cx, cy);
                return;
            }
            ax /= la; ay /= la; bx /= lb; by /= lb;
            var cross = ax * by - ay * bx;
            if (Math.Abs(cross) < 1e-9)
            {
                LineTo(cx, cy);
                return;
            }
            // Distance from the corner to each tangent point: r / tan(θ/2), θ the angle
            // between the two lines (90° everywhere here, where it is just r).
            var cos = Math.Clamp(-(ax * bx + ay * by), -1, 1);
            var theta = Math.Acos(cos);
            var t = radius / Math.Tan(theta / 2);
            t = Math.Min(t, Math.Min(la, lb));
            var t1 = (X: cx - ax * t, Y: cy - ay * t);
            var t2 = (X: cx + bx * t, Y: cy + by * t);
            LineTo(t1.X, t1.Y);
            Ops.Add(new Op(OpKind.Arc, t2.X, t2.Y, radius, cross > 0));
            _x = t2.X;
            _y = t2.Y;
        }
    }
}

/// Where the island sits. On Windows there is no notch: it is a pill centred at the top
/// edge of its monitor (`IslandScreen`), flush against that edge, and it opens downward.
/// It hangs from the monitor's *work area*, so a taskbar docked at the top keeps its
/// place and the island hangs under it.
public static class IslandGeometry
{
    /// Gap between the top edge and the panel. Zero on purpose: flush against the edge,
    /// the black pill reads as part of the screen rather than something parked under it.
    public const double TopGap = 0;

    /// The collapsed pill's width. One fixed width, always: sizing it to the content made
    /// it resize with every rotating verb — a wobble in the corner of the eye that read
    /// as the island opening and closing all day.
    /// 160, not the Mac's 200 for the same reason as `IslandHost.PillHeight`: what shows of
    /// the Mac's pill is the notch's width, and a whole 200 x 30 block read as heavy.
    public const double PillWidth = 160;

    /// How tall the zone is that means "open the island": the pill itself, flush with the
    /// top edge. It was once a 4 px strip along the edge only, so that the pill — which
    /// sits where maximized windows keep their title bars — would not flap open under
    /// every pass. Nobody found it: people point at the pill they can see, and in a VM
    /// window or on a monitor below another the top edge is not a wall the pointer stops
    /// at. Drive-bys are filtered by `IslandHost` instead: a fresh arrival, then a dwell.
    public const double HoverHeight = IslandHost.PillHeight;
    /// Wider than the pill, so a slightly off-centre push to the edge still counts.
    public const double HoverWidth = 240;

    /// A panel of this size, centred on the monitor's work area and flush with its top.
    public static IslandRect Frame(double width, double height, IslandRect workArea)
        => new(Math.Round(workArea.MidX - width / 2), workArea.Y + TopGap, width, height);

    /// Where a pointer means "open the island": the strip along the top edge over the pill.
    public static IslandRect HoverZone(IslandRect workArea)
        => new(workArea.MidX - HoverWidth / 2, workArea.Y, HoverWidth, HoverHeight);
}
