using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using AgentBar.Core.Games;
using AgentBar.Core.Mascot;
using AgentBar.Rendering;

namespace AgentBar.Games;

/// The office on screen (`Office`): a small room drawn in pixels, a desk for each
/// session, Clawd at his in the pose he is in right now and every other agent's
/// mark at theirs, helpers on the floor beside the desk. It keeps no score; its
/// clock only turns the poses over, and only while it is looked at.
///
/// A click on a desk goes there — the terminal, or for a raised hand the island's
/// rows with that request in them (`OnPick`, handled by the island). Esc and Close
/// close it, like a game.
public sealed class OfficeView : IslandGameView
{
    /// The reels' own rate: the island plays Clawd's scenes at it.
    public const double Fps = 12.5;
    public const int HelpersShown = 2;

    public override int Score => 0;
    /// A desk was clicked: where it leads is `Office.TargetFor`.
    public Action<Office.Target>? OnPick { get; set; }

    public IReadOnlyList<Office.Seat> Sessions { get; private set; } = Array.Empty<Office.Seat>();
    /// Request display text by session id, for a raised hand's tooltip.
    public IReadOnlyDictionary<string, string> Requests { get; private set; } = new Dictionary<string, string>();
    public Office.Layout Layout { get; private set; } = Office.Layout.Empty;
    private int _frame;
    private double _acc;
    private string? _hovered;
    private List<(Office.Rect Rect, string Text)> _tips = new();

    private static Rect CloseRect => new(Office.Size.Width - Office.Margin - 96, 9, 96, 22); // y up

    public OfficeView() : base("Office")
    {
        Paused = true;
        UpdateAccessibility();
    }

    // MARK: - Who is in

    /// The island's sessions, in its order, and its requests — on every store change.
    public void Update(IReadOnlyList<Office.Seat> sessions, IReadOnlyDictionary<string, string> requests, double now)
    {
        Sessions = sessions;
        Requests = requests;
        Layout = Office.LayoutFor(sessions, now);
        RebuildTips();
        UpdateAccessibility();
        InvalidateVisual();
    }

    /// The session ids at a desk now.
    public IReadOnlySet<string> Seated => Layout.Desks.Select(d => d.SessionId).ToHashSet();

    // MARK: - The clock

    // Paused, the room just holds still: it draws no "paused" picture.

    protected override void Tick(double dt)
    {
        // Reduce Motion: everyone holds still; the room still updates on change.
        if (ReduceMotion) return;
        _acc += dt;
        while (_acc >= 1 / Fps)
        {
            _acc -= 1 / Fps;
            _frame = unchecked(_frame + 1);
        }
    }

    /// For the offscreen render: a moment in the loop.
    public void Seek(int frame) { _frame = frame; InvalidateVisual(); }

    // MARK: - Keys and clicks

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { OnClose?.Invoke(); e.Handled = true; }
        else base.OnKeyDown(e);
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        var p = YUp(e);
        e.Handled = true;
        if (CloseRect.Contains(p)) { OnClose?.Invoke(); return; }
        if (Office.DeskAt(p.X, p.Y, Layout) is { } desk)
        {
            OnPick?.Invoke(Office.TargetFor(desk));
            return;
        }
        Focus();
        OnWantsKeys?.Invoke();
        if (Paused) Resume();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = YUp(e);
        var id = Office.DeskAt(p.X, p.Y, Layout)?.SessionId;
        Cursor = id is not null || CloseRect.Contains(p) ? Cursors.Hand : Cursors.Arrow;
        // The helpers first: the desk's own rect holds theirs.
        var tip = _tips.FirstOrDefault(t => t.Rect.Contains(p.X, p.Y)).Text;
        if (!Equals(ToolTip, tip)) ToolTip = tip;
        if (id != _hovered) { _hovered = id; InvalidateVisual(); }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        if (_hovered is not null) { _hovered = null; InvalidateVisual(); }
    }

    // MARK: - Words

    private Office.Seat? Session(string id) => Sessions.FirstOrDefault(s => s.Id == id);

    private void RebuildTips()
    {
        var wanted = new List<(Office.Rect, string)>();
        foreach (var d in Layout.Desks)
        {
            if (Session(d.SessionId) is not { } s) continue;
            var tip = $"{s.DisplayName} · {s.AgentName} — " + Office.StateWord(d, s.Label);
            if (d.HandRaised)
            {
                if (Requests.TryGetValue(s.Id, out var r)) tip += "\n" + r;
                tip += "\nClick to see the request in the island.";
            }
            else
            {
                tip += "\nClick to go to its terminal.";
            }
            var lines = s.SubagentLines ?? Array.Empty<string>();
            for (var i = 0; i < Math.Min(Math.Min(d.Subagents, HelpersShown), lines.Count); i++)
                wanted.Add((HelperRect(d, i), lines[i]));
            wanted.Add((d.Rect, tip));
        }
        _tips = wanted;
    }

    private void UpdateAccessibility()
    {
        var desks = Layout.Desks
            .Select(d => Session(d.SessionId) is { } s ? $"{s.DisplayName}, {s.AgentName}, " + Office.StateWord(d, s.Label) : null)
            .Where(x => x is not null).ToList();
        var label = "Office: ";
        label += desks.Count == 0 ? "nobody is in." : $"{desks.Count} desk{(desks.Count == 1 ? "" : "s")}. "
            + string.Join("; ", desks) + ".";
        if (Layout.Overflow > 0) label += $" {Layout.Overflow} more without a desk.";
        label += " Click a desk to go to it. Escape closes.";
        AutomationProperties.SetName(this, label);
    }

    /// What a screen reader hears (macOS: the view's accessibility label).
    public string AccessibleLabel => AutomationProperties.GetName(this);

    // MARK: - Drawing

    private static readonly Brush Ink = Paint.White(0.86);
    private static readonly Brush Dim = Paint.White(0.46);
    private static readonly Brush Amber = Paint.Rgb(0xf5c542);
    private static readonly Brush Blue = Paint.Rgb(0x8ab4f8);
    private static readonly Brush Red = Paint.Rgb(0xe5534b);

    protected override void OnRender(DrawingContext dc)
    {
        var c = new PixelCanvas(dc, IslandSize.Height);
        c.Fill(0, 0, IslandSize.Width, IslandSize.Height, 0x0f0f10);
        DrawRoom(c);
        DrawWall(c);
        if (Layout.Desks.Count == 0)
            PixelFont.Banner(c, "NOBODY IS IN", IslandSize.Height / 2, 3, Dim, IslandSize.Width / 2);
        foreach (var d in Layout.Desks) DrawDesk(c, d);
        DrawFooter(c);
    }

    private void DrawRoom(PixelCanvas c)
    {
        // The floor: dark boards, a seam every row.
        c.Fill(0, Office.FooterHeight, IslandSize.Width, IslandSize.Height - Office.WallHeight - Office.FooterHeight, 0x17140f);
        for (var row = 0; row < Office.Rows; row++)
        {
            var y = Office.DeskRect(row * Office.Columns).MinY;
            c.Fill(0, y, IslandSize.Width, 1, 0x201b15);
        }
    }

    private void DrawWall(PixelCanvas c)
    {
        var top = IslandSize.Height;
        var wallY = top - Office.WallHeight;
        c.Fill(0, wallY, IslandSize.Width, Office.WallHeight, 0x1b1e23);
        c.Fill(0, wallY, IslandSize.Width, 3, 0x2a2e35);
        PixelFont.Text(c, "OFFICE", Office.Margin + 2, top - 24, 3, Ink);
        PixelFont.Text(c, Headline(), Office.Margin + 2, top - 40, 1.5, Dim);

        // A window: the sky outside follows the clock, dark after eight.
        var hour = DateTime.Now.Hour;
        var night = hour < 7 || hour >= 20;
        var win = new Office.Rect(292, top - 42, 64, 32);
        c.Fill(win.X, win.Y, win.Width, win.Height, 0x3a3f47);
        var panes = win.Inset(3, 3);
        c.Fill(panes.X, panes.Y, panes.Width, panes.Height, night ? 0x16203au : 0x5d7fa6u);
        c.Fill(panes.MidX - 1, panes.MinY, 2, panes.Height, 0x3a3f47);
        if (night)
        {
            foreach (var (x, y) in new[] { (8, 18), (22, 8), (40, 20), (52, 10) })
                c.Fill(panes.MinX + x, panes.MinY + y, 1, 1, 0xcfd6e0);
        }
        else
        {
            c.Fill(panes.MinX + 8, panes.MinY + 16, 12, 3, 0xc9d6e6);
            c.Fill(panes.MinX + 36, panes.MinY + 8, 10, 3, 0xc9d6e6);
        }
        // A plant on the sill side of the room.
        double px = 380, py = top - Office.WallHeight + 3;
        c.Fill(px + 4, py, 14, 12, 0xa8763e);
        c.Fill(px + 3, py + 10, 16, 3, 0x8e6234);
        foreach (var (x, y, w, h) in new[] { (9, 13, 3, 14), (4, 17, 5, 3), (2, 20, 4, 3), (12, 19, 5, 3), (16, 22, 4, 3), (6, 24, 4, 3), (11, 27, 3, 3) })
            c.Fill(px + x, py + y, w, h, 0x4f8a4b);
    }

    private string Headline()
    {
        var working = Layout.Desks.Count(d => d.State.IsWorking());
        var waiting = Layout.Desks.Count(d => d.HandRaised);
        var parts = new List<string>();
        if (working > 0) parts.Add($"{working} AT WORK");
        if (waiting > 0) parts.Add($"{waiting} WAITING ON YOU");
        if (parts.Count == 0 && Layout.Desks.Count > 0) parts.Add("ALL QUIET");
        if (Layout.Overflow > 0) parts.Add($"+{Layout.Overflow} MORE");
        return string.Join(" · ", parts);
    }

    private void DrawFooter(PixelCanvas c)
    {
        c.Fill(0, 0, IslandSize.Width, Office.FooterHeight, 0x0f0f10);
        PixelFont.Text(c, "CLICK A DESK TO GO THERE · ESC CLOSE", Office.Margin + 2, 16, 1.5, Paint.White(0.42));
        var r = CloseRect;
        c.StrokeRounded(r.X + 0.5, r.Y + 0.5, r.Width - 1, r.Height - 1, 5, Paint.White(0.35), 1);
        var w = PixelFont.Width("CLOSE", 1.5);
        PixelFont.Text(c, "CLOSE", r.X + r.Width / 2 - w / 2, r.Y + r.Height / 2 - 4, 1.5, Paint.White(0.8));
    }

    // MARK: - A desk

    /// Where the pieces of a desk sit, from its cell's bottom left.
    private static class Spot
    {
        public const double SeatX = 6, SeatY = 30;
        public const double DeskX = 76, DeskW = 70, DeskTop = 50;
        public const double HelperX = 150;
    }

    private static Office.Rect HelperRect(Office.Desk d, int i)
        => new(d.Rect.MinX + Spot.HelperX + i * 24, d.Rect.MinY + Spot.SeatY, 22, 12);

    private void DrawDesk(PixelCanvas c, Office.Desk d)
    {
        double ox = d.Rect.X, oy = d.Rect.Y;
        if (_hovered == d.SessionId)
        {
            var h = d.Rect.Inset(1, 1);
            c.Fill(h.X, h.Y, h.Width, h.Height, 0x1f1a14);
        }
        // A rug under the chair, the desk, its legs.
        c.Fill(ox + 2, oy + Spot.SeatY - 3, d.Rect.Width - 4, 2, 0x231d16);
        var top = oy + Spot.DeskTop;
        c.Fill(ox + Spot.DeskX, top, Spot.DeskW, 4, 0x8a6844);
        c.Fill(ox + Spot.DeskX, top - 2, Spot.DeskW, 2, 0x5e4430);
        c.Fill(ox + Spot.DeskX + 3, oy + Spot.SeatY - 1, 3, top - oy - Spot.SeatY - 1, 0x5e4430);
        c.Fill(ox + Spot.DeskX + Spot.DeskW - 6, oy + Spot.SeatY - 1, 3, top - oy - Spot.SeatY - 1, 0x5e4430);
        DrawMonitor(c, d, ox + Spot.DeskX + 13, top + 4);
        DrawSitter(c, d);
        DrawHelpers(c, d);

        var s = Session(d.SessionId);
        var name = (s?.DisplayName ?? "").ToUpperInvariant();
        var maxChars = (int)((d.Rect.Width - 10) / 8);
        PixelFont.Text(c, name.Length > maxChars ? name[..maxChars] : name, ox + Spot.SeatX, oy + 13, 2,
                       d.State.IsFinished() ? Dim : Ink);
        var word = Office.StateWord(d, s?.Label ?? "").ToUpperInvariant();
        var color = d.State == MascotState.Permission ? Amber : d.State == MascotState.Question ? Blue
            : d.State == MascotState.Error ? Red : Dim;
        var maxWord = (int)((d.Rect.Width - 10) / 6);
        PixelFont.Text(c, word.Length > maxWord ? word[..maxWord] : word, ox + Spot.SeatX, oy + 3, 1.5, color);
    }

    private void DrawMonitor(PixelCanvas c, Office.Desk d, double x, double y)
    {
        c.Fill(x + 19, y - 4, 6, 4, 0x3a3a3a);
        var body = new Office.Rect(x, y, 44, 28);
        c.Fill(body.X, body.Y, body.Width, body.Height, 0x3a3a3a);
        var screen = body.Inset(2, 2);
        switch (d.State)
        {
            case MascotState.Permission or MascotState.Question:
            {
                c.Fill(screen.X, screen.Y, screen.Width, screen.Height, 0x241f12);
                var col = d.State == MascotState.Permission ? 0xf5c542u : 0x8ab4f8u;
                PixelFont.Banner(c, d.State == MascotState.Permission ? "!" : "?", screen.MidY - 5, 2, Paint.Rgb(col), screen.MidX);
                break;
            }
            case MascotState.Thinking or MascotState.Tool:
            {
                c.Fill(screen.X, screen.Y, screen.Width, screen.Height, 0x15232b);
                // Lines of code going in, one more character at a time.
                var seed = 0;
                foreach (var ch in d.SessionId) seed = unchecked(seed * 31 + ch) & 0xffff;
                int[] widths = { 22, 14, 30, 18, 26, 10, 24 };
                uint[] colors = { 0x7fb2a0, 0x8ab4f8, 0xd8d8d8, 0xd77757 };
                var typed = _frame / 2;
                for (var line = 0; line < 5; line++)
                {
                    var n = (typed / 12 + line + seed) % widths.Length;
                    double w = widths[n];
                    if (line == 4) w = Math.Min(widths[n], (typed % 12) * 3);
                    c.Fill(screen.MinX + 3 + (line % 2) * 4, screen.MaxY - 5 - line * 4.5, w, 2, colors[(n + line) % colors.Length]);
                }
                break;
            }
            case MascotState.Error:
                c.Fill(screen.X, screen.Y, screen.Width, screen.Height, 0x15232b);
                c.Fill(screen.MinX + 3, screen.MidY - 1, 26, 2, 0xe5534b);
                break;
            default:
                c.Fill(screen.X, screen.Y, screen.Width, screen.Height, 0x141414);
                break;
        }
    }

    private void DrawSitter(PixelCanvas c, Office.Desk d)
    {
        double sx = d.Rect.MinX + Spot.SeatX, sy = d.Rect.MinY + Spot.SeatY;
        if (d.AgentId == "claude" && Pose(d.Scene, _frame) is { } pose)
        {
            c.Image(pose, sx, sy, 66, 36);
            return;
        }
        var sprite = SpriteCatalog.For(d.AgentId);
        var still = ReduceMotion;
        ImageSource? image;
        if (d.State.IsWorking() && !still && sprite.Loop.Count > 0)
            image = sprite.Loop[(int)(_frame / Fps * sprite.Fps) % sprite.Loop.Count];
        else
            image = sprite.Resting;
        const double h = 34;
        double w;
        if (image is null)
        {
            // An agent with no artwork: its monogram, a letter knocked out of a square.
            w = h;
            var letter = (Session(d.SessionId)?.AgentName is { Length: > 0 } n ? n : d.AgentId).Substring(0, 1).ToUpperInvariant();
            c.FillRounded(sx + 8, sy, w, h, 6, d.State.IsFinished() ? Paint.White(0.3) : Paint.White(0.6));
            PixelFont.Banner(c, letter, sy + h / 2 - 7, 3, Paint.Rgb(0x0f0f10), sx + 8 + w / 2);
            w += 8;
        }
        else
        {
            w = Math.Round(image.Width / Math.Max(image.Height, 1) * h, MidpointRounding.AwayFromZero);
            var x = sx + Math.Max(0, (66 - w) / 2 - 8);
            c.PushOpacity(d.State.IsFinished() ? 0.55 : 1);
            c.Image(image, x, sy, w, h);
            c.Pop();
            w = x - sx + w;
        }
        var right = sx + w;
        // Its sign, beside the mark the way Clawd holds his: "!" or "?", or a z.
        var blink = still || (_frame / 8) % 4 != 3;
        if (d.HandRaised && blink)
            PixelFont.Text(c, d.State == MascotState.Permission ? "!" : "?", right + 4, sy + 18, 3,
                           d.State == MascotState.Permission ? Amber : Blue);
        else if (d.State is MascotState.Done or MascotState.Idle)
            PixelFont.Text(c, "Z", right + 3, sy + 26, 1.5, Dim);
    }

    private void DrawHelpers(PixelCanvas c, Office.Desk d)
    {
        if (d.Subagents <= 0) return;
        var shown = Math.Min(d.Subagents, HelpersShown);
        for (var i = 0; i < shown; i++)
        {
            // Out of step with each other, so two helpers don't type as one.
            if (Pose(ClawdScene.Type, _frame + i * 5) is { } img)
            {
                var r = HelperRect(d, i);
                c.Image(img, r.X, r.Y, r.Width, r.Height);
            }
        }
        if (d.Subagents > shown)
            PixelFont.Text(c, $"+{d.Subagents - shown}", d.Rect.MinX + Spot.HelperX, d.Rect.MinY + Spot.SeatY + 16, 1.5, Dim);
    }

    // MARK: - Pieces

    /// Frame `frame` of `scene`'s reel (art/clawd-scene), held on its first pose
    /// while motion is reduced.
    public static ImageSource? Pose(ClawdScene scene, int frame)
        => scene.PoseAt(frame, ReduceMotion) is { } index ? ArtCatalog.Get("clawd-scene", scene.ArtKey(), index) : null;
}
