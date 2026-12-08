using AgentBar.Core.Agents;
using AgentBar.Core.Mascot;
using S = AgentBar.Core.Recap.WrapStyle;
using L = AgentBar.Core.Recap.ReplayLevel;

namespace AgentBar.Core.Recap;

/// What a replay draws: the level, and the few words around it.
public sealed class Replay
{
    public ReplayTurn Turn { get; }
    public IReadOnlyList<SessionTimeline.Segment> Segments { get; }
    public string AgentId { get; }
    /// The project's name, or "" when it may not be shown.
    public string Project { get; }
    /// Said lines and project names are in it. Off for anything shared unless the
    /// person turned names on, as on Your Day.
    public bool Named { get; }
    /// The zone the clock times are told in (the PC's own unless a test says).
    public TimeZoneInfo Zone { get; }
    public L.Level Level { get; }

    public Replay(ReplayTurn turn, IReadOnlyList<SessionTimeline.Segment>? segments = null, string agentId = "claude",
                  string project = "", bool named = false, TimeZoneInfo? zone = null)
    {
        Turn = turn;
        Segments = segments ?? Array.Empty<SessionTimeline.Segment>();
        AgentId = agentId;
        Named = named;
        Project = named ? project : "";
        Zone = zone ?? TimeZoneInfo.Local;
        Level = L.Make(turn.Entries, turn.Failures, Segments, includeSaid: named);
    }

    /// The same turn without anything that names the work.
    public Replay ShareSafe() => new(Turn, Segments, AgentId, "", named: false, Zone);

    public double Duration => Level.Duration;
}

/// Draws a replay at any moment of its clip: Clawd walking the turn as a little
/// level on paper, the way Your Day's card is drawn — same paper, same ink, same
/// footer, his own pixels and nothing that glows.
///
/// **One deterministic function** — `Draw(c, t, replay, size)` — is the window,
/// the PNG, the GIF and the MP4, as with `WrapRenderer`: a moment of the clip
/// looks the same every time it is drawn. Flipped canvas, units of `u`. The bitmap
/// is the WPF side's (`RecapBitmap.Render(w, h, c => Draw(c, t, r, size))`).
public static class ReplayRenderer
{
    public sealed class Frame
    {
        public Replay R { get; }
        public double T { get; }
        public SizeD Size { get; }
        public ICanvas C { get; }

        public Frame(ICanvas c, Replay r, double t, SizeD size) { C = c; R = r; T = t; Size = size; }

        public double W => Size.Width;
        public double H => Size.Height;
        public double U => Math.Min(W, H) / 1080;
        /// Square, or wider than tall: the compact type sizes. A portrait canvas
        /// (9:16, the window) is the tall layout.
        public bool Square => H / Math.Max(1, W) < 1.3;
        /// 16:9 and the like: a level twice as long as it is tall, so the words
        /// move up beside the time instead of stacking over the ground.
        public bool Wide => W / Math.Max(1, H) > 1.3;
        public double M => (Wide ? 96 : Square ? 72 : 96) * U;
        public double Inner => W - 2 * M;
        /// One of Clawd's pixels.
        public double Px => (Wide ? 12 : Square ? 10 : 15) * U;
    }

    /// Swift's `.rounded()`: to nearest, halves away from zero.
    private static double Rnd(double x) => Math.Round(x, MidpointRounding.AwayFromZero);

    public static void Draw(ICanvas c, double t, Replay replay, SizeD size)
    {
        var f = new Frame(c, replay, Math.Max(0, Math.Min(t, replay.Duration)), size);
        c.Save();
        c.ClipRect(new RectD(0, 0, size.Width, size.Height));
        S.Fill(c, new RectD(0, 0, size.Width, size.Height), S.Paper);
        var top = Header(f, (f.Square ? 56 : 104) * f.U);
        var heroTop = top + (f.Square ? 34 : 64) * f.U;
        var below = Hero(f, heroTop);
        // The ground sits low enough for a bubble and a gate above Clawd.
        double ground;
        if (f.Wide)
        {
            ground = Math.Max(below + 300 * f.U, f.H * 0.68);
            Caption(f, heroTop + 40 * f.U, TextAlign.Right);
        }
        else
        {
            ground = f.Square
                ? Math.Max(below + 330 * f.U, f.H * 0.70)
                : Math.Max(below + 560 * f.U, f.H * 0.60);
            Caption(f, (below + ground - (f.Square ? 300 : 330) * f.U) / 2 - 20 * f.U);
        }
        LevelBand(f, ground);
        Track(f, ground + (f.Wide ? 132 : f.Square ? 120 : 210) * f.U);
        Footer(f);
        c.Restore();
    }

    // MARK: - Words

    private static double Header(Frame f, double top)
    {
        var font = S.Font((f.Square ? 26 : 30) * f.U, FontWeight.Semibold);
        S.Text(f.C, "Replay · " + DayWrap.Clock(f.R.Level.RealStart, f.R.Zone), font, S.Ink, f.M, top, f.Inner);
        var right = f.R.Project.Length == 0 ? Agent.ById(f.R.AgentId).Name : f.R.Project;
        S.Text(f.C, right, font, S.Secondary, f.M, top, f.Inner, TextAlign.Right);
        var y = top + font.PointSize * 1.25 + (f.Square ? 18 : 26) * f.U;
        S.Fill(f.C, new RectD(f.M, y, f.Inner, Math.Max(1, 2 * f.U)), S.Hairline);
        return y;
    }

    /// The turn's length, big, and what was in it, in a sentence.
    private static double Hero(Frame f, double y)
    {
        var l = f.R.Level;
        var big = l.Steps == 0 && l.Errors == 0 ? "A quiet turn" : ClockLength(l.RealSeconds);
        // Wide, the left half: what Clawd is doing takes the right.
        var width = f.Wide ? f.Inner * 0.55 : f.Inner;
        var font = S.Fitting(f.C, big, (f.Square ? 130 : 180) * f.U, width, FontWeight.Semibold, tracking: -35);
        var h = S.Text(f.C, big, font, S.Ink, f.M - 4 * f.U, y, f.W * 2, tracking: -35, lineHeight: 0.95);
        var below = y + h - font.PointSize * 0.06;
        var words = Sentence(l);
        var h2 = S.Text(f.C, words, S.Font((f.Square ? 28 : 34) * f.U, FontWeight.Regular), S.Secondary, f.M, below,
                        width, lineHeight: 1.25);
        return below + h2;
    }

    /// "one turn — 23 steps, 1 error, waited on you 2m".
    public static string Sentence(L.Level l)
    {
        var bits = new List<string> { $"{l.Steps} step{(l.Steps == 1 ? "" : "s")}" };
        if (l.Errors > 0) bits.Add($"{l.Errors} error{(l.Errors == 1 ? "" : "s")}");
        if (l.Waited >= 1) bits.Add($"waited on you {S.ShortWait(l.Waited)}");
        return "one turn — " + string.Join(", ", bits);
    }

    /// "4m 12s", "38 s", "1h 05m".
    public static string ClockLength(double s)
    {
        var n = (int)Rnd(s);
        if (n < 60) return $"{Math.Max(1, n)} s";
        if (n < 3_600) return $"{n / 60}m {n % 60:00}s";
        return $"{n / 3_600}h {n % 3_600 / 60:00}m";
    }

    private static L.Beat? LastArrived(L.Level l, double t)
    {
        for (var i = l.Beats.Count - 1; i >= 0; i--)
            if (l.Beats[i].Arrive <= t) return l.Beats[i];
        return null;
    }

    /// What Clawd is doing now, in words, above the level: the clip read as a
    /// story by someone who never saw the island.
    public static string Caption(double t, L.Level l)
    {
        if (LastArrived(l, t) is not { } b) return l.Earlier > 0 ? "…and on it goes" : "Off it goes";
        switch (b.Kind)
        {
            case L.Kind.Station st:
                var doing = st.Scene switch
                {
                    ClawdScene.Hammer => "Running a command",
                    ClawdScene.Read => "Reading",
                    ClawdScene.Type => st.Word == "Write" ? "Writing" : "Editing",
                    ClawdScene.Search => "Searching",
                    ClawdScene.Web => "On the web",
                    ClawdScene.Delegate => "Handing off to an agent",
                    _ => st.Word == "Tool" ? "Using a tool" : $"Using {st.Word}",
                };
                return st.Count > 1 ? $"{doing} ×{st.Count}" : doing;
            case L.Kind.Pit pit:
                return pit.Tests ? "Tests failed — hop" : "An error — hop";
            case L.Kind.Gate gate:
                return t < b.Leave ? "Waiting on you" : $"You answered after {S.ShortWait(gate.Waited)}";
            default:
                return "Done";
        }
    }

    private static void Caption(Frame f, double y, TextAlign align = TextAlign.Left)
    {
        var l = f.R.Level;
        var s = Caption(f.T, l);
        var since = f.T - (LastArrived(l, f.T)?.Arrive ?? 0);
        var a = S.EaseOut(Math.Min(1, since / 0.25));
        var width = align == TextAlign.Right ? f.Inner * 0.42 : f.Inner;
        S.Text(f.C, s, S.Font((f.Wide ? 56 : f.Square ? 44 : 56) * f.U, FontWeight.Semibold), S.Ink,
               f.M + f.Inner - width, y + (1 - a) * 10 * f.U, width, align, tracking: -15, alpha: 0.35 + 0.65 * a);
    }

    // MARK: - The level

    /// Screen x of a level x, with the camera following Clawd: he walks at a
    /// third of the way across, and the level's ends stay on screen.
    private static double Camera(Frame f)
    {
        var (cx, _) = L.Clawd(f.T, f.R.Level);
        var want = cx * f.Px - f.Inner * 0.3;
        var far = (f.R.Level.Length + 10) * f.Px - f.Inner;
        return Math.Max(0, Math.Min(want, Math.Max(0, far)));
    }

    private readonly record struct Span(double Lo, double Hi)
    {
        public bool Contains(double x) => x >= Lo && x <= Hi;
    }

    private static void LevelBand(Frame f, double ground)
    {
        var c = f.C;
        var cam = Camera(f);
        var px = f.Px;
        // Level pixels → screen x, snapped so Clawd's squares stay square.
        double Sx(double x) => Rnd(f.M + x * px - cam);
        var l = f.R.Level;
        var (cx, pose) = L.Clawd(f.T, l);

        // The ground, with the pits cut out of it.
        var pits = l.Beats.Where(b => b.Kind is L.Kind.Pit)
            .Select(b => new Span(Sx(b.X0 + 13), Sx(b.X0 + 13 + L.PitWidth))).ToList();
        GroundBand(f, ground, pits);

        var labelFont = S.Font((f.Square ? 22 : 24) * f.U, FontWeight.Medium);
        var labelY = ground + 4 * px + 14 * f.U;
        // A label centred under `x`, clipped to the screen.
        void Label(string s, double x, uint color)
        {
            var w = S.Measure(c, s, labelFont).Width;
            S.Text(c, s, labelFont, color, x - w / 2, labelY, w + 4 * f.U);
        }

        if (l.Earlier > 0)
            Sign($"{l.Earlier} earlier step{(l.Earlier == 1 ? "" : "s")}", Sx(4), ground, f);
        // Where the ground is clear after each beat: past its prop, gate or pit.
        var clear = L.Start;
        foreach (var b in l.Beats)
        {
            var visible = Sx(b.X0 - 30) < f.W && Sx(b.X1 + 40) > 0;
            if (b.GapBefore >= L.SignAfter && visible)
                Sign(Later(b.GapBefore), Sx((clear + b.X0) / 2 + 1), ground, f);
            clear = b.Kind switch
            {
                L.Kind.Station => b.X1 + 22,
                L.Kind.Gate => b.X1 + 31,
                _ => b.X1 + 12,
            };
            if (!visible) continue;
            switch (b.Kind)
            {
                case L.Kind.Station st:
                    var here = f.T >= b.Arrive && f.T < b.Leave;
                    var done = f.T >= b.Leave;
                    if (!here) Prop(c, st.Scene, Sx(b.X0 + 13), ground, px, done ? 0.4 : 1);
                    Label(st.Count > 1 ? $"{st.Word} ×{st.Count}" : st.Word, Sx(b.X0 + 17),
                          done || here ? S.Secondary : S.Tertiary);
                    break;
                case L.Kind.Pit pit:
                    Label(pit.Tests ? "tests failed" : "error", Sx(b.X0 + 13 + L.PitWidth / 2), S.Removed);
                    break;
                case L.Kind.Gate gate:
                    var open = f.T >= b.Leave ? 1 : f.T >= b.Arrive
                        ? Math.Max(0, Math.Min(1, ((f.T - b.Arrive) / Math.Max(0.01, b.Leave - b.Arrive) - 0.45) / 0.45))
                        : 0;
                    Gate(c, Sx(b.X0 + 22), ground, px, open);
                    Label($"waited {S.ShortWait(gate.Waited)}", Sx(b.X0 + 26.5), S.Secondary);
                    break;
                default:
                    var raised = f.T >= b.Arrive ? S.EaseOut((f.T - b.Arrive) / 0.6) : 0;
                    Flag(c, Sx(b.X0 + 18), ground, px, raised);
                    Label("done " + DayWrap.Clock(l.RealEnd, f.R.Zone), Sx(b.X0 + 18), S.Secondary);
                    break;
            }
        }

        // Clawd, standing on the ground: his twelve rows end at it.
        var head = ground - 12 * px;
        var (art, lift) = ClawdArt(pose, f.T);
        S.Clawd(c, art, new PointD(Sx(cx), Rnd(head - lift * px)), px);

        // What he said, over his head.
        foreach (var b in l.Bubbles)
        {
            if (!(f.T >= b.From && f.T < b.To)) continue;
            var a = Math.Min(1, Math.Min((f.T - b.From) / 0.15, (b.To - f.T) / 0.15));
            Bubble(b.Text, new PointD(Sx(cx) + 6 * px, head - 2 * px), f, Math.Max(0, a));
            break;
        }
    }

    /// The ground: a darker top row and a band of bricks, flat colours of the
    /// card's paper, under the whole width.
    private static void GroundBand(Frame f, double y, List<Span> pits)
    {
        var c = f.C;
        var px = f.Px;
        uint top = S.Hex(0xCFC8BA), band = S.Hairline, seam = S.Hex(0xD8D2C6);
        var sorted = pits.OrderBy(p => p.Lo).ToList();
        void Row(double y0, double h, uint color)
        {
            var x = 0.0;
            foreach (var p in sorted)
            {
                if (p.Lo > x) S.Fill(c, new RectD(x, y0, p.Lo - x, h), color);
                x = Math.Max(x, p.Hi);
            }
            if (x < f.W) S.Fill(c, new RectD(x, y0, f.W - x, h), color);
        }
        Row(y, px, top);
        Row(y + px, 3 * px, band);
        // Brick seams, fixed to the level so they scroll with it.
        var cam = Camera(f);
        var brick = 6 * px;
        // Swift's truncatingRemainder is C#'s `%` on doubles.
        var bx0 = f.M - cam % brick - brick;
        for (var x = bx0; x < f.W; x += brick)
        {
            var rows = new[] { y + 2 * px, y + 3 * px };
            for (var i = 0; i < rows.Length; i++)
            {
                var bx = Rnd(x + (i == 1 ? brick / 2 : 0));
                if (pits.Any(p => p.Contains(bx))) continue;
                S.Fill(c, new RectD(bx, rows[i], Math.Max(1, px / 3), px), seam);
            }
        }
        // Inside a pit: dark, as deep as the band.
        foreach (var p in pits)
            S.Fill(c, new RectD(p.Lo, y, p.Hi - p.Lo, 4 * px), Argb.WithAlpha(S.Ink, 0.85));
    }

    private static void Sign(string text, double x, double ground, Frame f)
    {
        var font = S.Font((f.Square ? 20 : 22) * f.U, FontWeight.Regular);
        var w = S.Measure(f.C, text, font).Width;
        S.Text(f.C, text, font, S.Tertiary, x - w / 2, ground - 7 * f.Px, w + 4 * f.U, TextAlign.Center);
        S.Fill(f.C, new RectD(x - f.Px / 4, ground - 4 * f.Px, Math.Max(1, f.Px / 2), 4 * f.Px), S.Tertiary);
    }

    private static string Later(double gap) =>
        gap < 3_600 ? $"{(int)(gap / 60)} min later" : $"{HistoryDigest.Duration(gap)} later";

    // MARK: Props

    /// A station's prop, standing on the ground with its left edge at `x`: the
    /// thing Clawd holds in that scene, taken out of his own picture.
    private static void Prop(ICanvas c, ClawdScene scene, double x, double ground, double px, double alpha)
    {
        var art = PropArt(scene);
        var rows = art.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var origin = new PointD(x, ground - rows.Length * px);
        if (alpha >= 1) { S.Clawd(c, art, origin, px); return; }
        // Faded as one: squares that overlap by a hair would otherwise show a grid.
        // (WPF's PushOpacity composites the group as one layer, like a transparency layer.)
        c.Save();
        c.SetAlpha(alpha);
        S.Clawd(c, art, origin, px);
        c.Restore();
    }

    /// Two books on the ground: the open one he holds would lie flat as a smudge.
    private const string Books = """
        .bbbbbbbbb
        .mmmmmmmmB
        .bbbbbbbbB
        BBBBBBBBB.
        mmmmmmmmmB
        bbbbbbbbbB
        """;

    private const string Crate = """
        TTTTTTT
        TttttqT
        TtTtTtT
        TttTttT
        TtTtTtT
        TqttttT
        TTTTTTT
        """;

    /// Worked out once: exports draw off the UI thread, so nothing here is
    /// filled in lazily.
    private static readonly IReadOnlyDictionary<ClawdScene, string> Props =
        ClawdScenes.All.ToDictionary(s => s, MakeProp);

    /// The prop in a scene's first pose: its columns right of Clawd, cropped to
    /// what is drawn. The hammer leaves its anvil; a tool with no picture is a crate.
    public static string PropArt(ClawdScene scene) => Props.TryGetValue(scene, out var a) ? a : Crate;

    private static string MakeProp(ClawdScene scene)
    {
        if (scene == ClawdScene.Read) return Books;
        if (scene == ClawdScene.Think || scene == ClawdScene.Walk || scene.Reel() is not { Poses.Count: > 0 } reel)
            return Crate;
        bool Keep(char ch) => scene switch
        {
            ClawdScene.Hammer => ch == 'a',
            ClawdScene.Delegate => ch != '.',
            _ => !"oO#.".Contains(ch),
        };
        var lines = reel.Poses[0].Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Select((ch, i) => i >= 13 && Keep(ch) ? ch : '.').ToArray())
            .Where(line => !line.All(ch => ch == '.'))
            .ToList();
        if (lines.Count == 0) return Crate;
        var used = Enumerable.Range(0, lines[0].Length)
            .Where(col => lines.Any(line => col < line.Length && line[col] != '.')).ToList();
        if (used.Count == 0) return Crate;
        int lo = used[0], hi = used[^1];
        return string.Join("\n", lines.Select(line =>
            new string(Enumerable.Range(lo, hi - lo + 1).Select(i => i < line.Length ? line[i] : '.').ToArray())));
    }

    // MARK: Gate and flag

    /// A portcullis: a beam, two posts, and bars that lift as it opens.
    private static void Gate(ICanvas c, double x, double ground, double px, double open)
    {
        const double h = 15, w = 9;
        var top = ground - h * px;
        var ink = Argb.WithAlpha(S.Ink, 0.85);
        S.Fill(c, new RectD(x - px, top - px, (w + 2) * px, 2 * px), ink);
        S.Fill(c, new RectD(x, top, px, h * px), ink);
        S.Fill(c, new RectD(x + (w - 1) * px, top, px, h * px), ink);
        // The bars slide up behind the beam: what is left of them shows below it.
        var lift = Rnd(S.EaseOut(open) * (h - 2));
        var bars = S.Hex(0x8A8A8A);
        var barTop = top + px;
        var barH = (h - 1 - lift) * px;
        if (barH <= 0) return;
        for (var i = 2; i < (int)w - 1; i += 2)
            S.Fill(c, new RectD(x + i * px, barTop, px, barH), bars);
        // Cross bars: the bottom one, and one higher up that rises with it.
        foreach (var up in new double[] { 1, 7 })
            if (up * px <= barH)
                S.Fill(c, new RectD(x + px, barTop + barH - up * px, (w - 2) * px, px), bars);
    }

    private static uint FlagColour =>
        S.Hex(ClawdSceneArt.Palette.TryGetValue('o', out var o) ? o : 0xd77757);

    private static void Flag(ICanvas c, double x, double ground, double px, double raised)
    {
        const double h = 18;
        var ink = Argb.WithAlpha(S.Ink, 0.85);
        S.Fill(c, new RectD(x, ground - h * px, px, h * px), ink);
        S.Fill(c, new RectD(x - px, ground - px, 3 * px, px), ink);
        double low = ground - 6 * px, high = ground - (h - 1) * px;
        var y = Rnd(low + (high - low) * raised);
        S.Fill(c, new RectD(x + px, y, 6 * px, 4 * px), FlagColour);
        S.Fill(c, new RectD(x + 7 * px, y + px, px, 2 * px), FlagColour);
    }

    // MARK: Clawd

    /// Clawd walking, side on: the scenes' own body, his legs taking turns.
    public static readonly IReadOnlyList<string> Walk = new[]
    {
        """
        oooooooooooo
        oooooooooooo
        oo##oooooo##
        oo##oooooo##
        oooooooooooo
        oooooooooooo
        oooooooooooo
        oooooooooooo
        oo....oo..oo
        oo....oo..oo
        o.....o...o.
        o.....o...o.
        """.Replace("\r\n", "\n"),
        """
        oooooooooooo
        oooooooooooo
        oo##oooooo##
        oo##oooooo##
        oooooooooooo
        oooooooooooo
        oooooooooooo
        oooooooooooo
        oo....oo..oo
        oo....oo..oo
        .o.....o...o
        .o.....o...o
        """.Replace("\r\n", "\n"),
    };

    /// The picture for a pose at `t`, and how many pixels he is off the ground.
    private static (string Art, double Lift) ClawdArt(L.Pose pose, double t)
    {
        static string Reel(ClawdScene scene, double since)
        {
            if (scene.Reel() is not { } r || r.Rhythm.Count == 0) return Walk[0];
            var i = r.Rhythm[(int)(since * 10) % r.Rhythm.Count];
            return r.Poses[Math.Min(i, r.Poses.Count - 1)];
        }
        switch (pose)
        {
            case L.Pose.Walk w:
                // A one-pixel bob on every other step.
                return (Walk[w.Step % 2], 0);
            case L.Pose.Hop hop:
                // Legs spread, the way a crab jumps.
                return (Walk[1], Rnd(4 * hop.F * (1 - hop.F) * 9));
            case L.Pose.Acting acting:
                return (Reel(acting.Scene == ClawdScene.Walk ? ClawdScene.Think : acting.Scene, acting.Since), 0);
            case L.Pose.Waiting:
                return (Reel(ClawdScene.Approve, t), 0);
            case L.Pose.Done done:
                // Two small jumps at the flag, then he stands.
                var n = done.Since * 2.2;
                var frac = n % 1;
                var lift = n < 2 ? 4 * frac * (1 - frac) * 3 : 0;
                return (ClawdScene.Think.Reel()?.Poses.FirstOrDefault() ?? Walk[0], Rnd(lift));
            default:
                return (Walk[0], 0);
        }
    }

    // MARK: Bubble

    private static void Bubble(string text, PointD anchor, Frame f, double alpha)
    {
        var c = f.C;
        var u = f.U;
        var font = S.Font((f.Square ? 26 : 30) * u, FontWeight.Medium);
        var pad = 22 * u;
        var tw = Math.Min(S.Measure(c, text, font).Width, f.Inner - 2 * pad);
        var h = S.Measure(c, "Ag", font).Height;
        var w = tw + 2 * pad;
        var bh = h + 2 * pad * 0.8;
        // Over his head, kept on the canvas.
        var x = Math.Max(f.M, Math.Min(anchor.X - w * 0.3, f.W - f.M - w));
        var y = anchor.Y - bh - 26 * u;
        var rect = new RectD(x, y, w, bh);
        var tx = Math.Max(rect.MinX + 30 * u, Math.Min(anchor.X, rect.MaxX - 30 * u));
        var paper = Argb.WithAlpha(S.Paper, alpha);
        c.FillRoundedRect(rect, 16 * u, 16 * u, paper);
        c.FillPolygon(new[]
        {
            new PointD(tx - 12 * u, rect.MaxY - 1), new PointD(tx + 2 * u, rect.MaxY + 18 * u),
            new PointD(tx + 14 * u, rect.MaxY - 1),
        }, paper);
        var stroke = Argb.WithAlpha(S.Ink, alpha * 0.85);
        c.StrokeRoundedRect(rect, 16 * u, 16 * u, stroke, 3 * u);
        // The tail's two sides, without a line across where it meets the bubble.
        c.StrokePolyline(new[]
        {
            new PointD(tx - 12 * u, rect.MaxY), new PointD(tx + 2 * u, rect.MaxY + 18 * u),
            new PointD(tx + 14 * u, rect.MaxY),
        }, stroke, 3 * u);
        S.Fill(c, new RectD(tx - 10 * u, rect.MaxY - 3 * u, 22 * u, 3 * u), paper);
        S.Text(c, text, font, S.Ink, x + pad, y + pad * 0.8 - 2 * u, tw + 4 * u, alpha: alpha);
    }

    // MARK: - The track under it

    /// The whole turn on one line: a mark per beat, where Clawd is now, and the
    /// clock at both ends — the level at a glance, and a still's sense of where.
    private static void Track(Frame f, double y)
    {
        var c = f.C;
        var u = f.U;
        var l = f.R.Level;
        var len = Math.Max(1, l.Length);
        double X(double lx) => f.M + f.Inner * Math.Min(1, Math.Max(0, lx / len));
        S.Fill(c, new RectD(f.M, y - u, f.Inner, Math.Max(1, 2 * u)), S.Hairline);
        var (cx, _) = L.Clawd(f.T, l);
        S.Fill(c, new RectD(f.M, y - 2 * u, X(cx) - f.M, 4 * u), Argb.WithAlpha(S.Ink, 0.7));
        var d = 12 * u;
        foreach (var b in l.Beats)
        {
            var mx = X(b.X0 + 6);
            switch (b.Kind)
            {
                case L.Kind.Station:
                    S.Fill(c, new RectD(mx - d / 2, y - d / 2, d, d), S.Paper);
                    S.Fill(c, new RectD(mx - d / 2 + 2 * u, y - d / 2 + 2 * u, d - 4 * u, d - 4 * u),
                           f.T >= b.Arrive ? S.Ink : S.Tertiary);
                    break;
                case L.Kind.Pit:
                    S.Fill(c, new RectD(mx - d / 2, y - d / 2, d, d), S.Removed);
                    break;
                case L.Kind.Gate:
                    S.Fill(c, new RectD(mx - 2 * u, y - d, 4 * u, 2 * d), Argb.WithAlpha(S.Ink, 0.85));
                    break;
                default:
                    S.Fill(c, new RectD(mx - 1.5 * u, y - 2 * d, 3 * u, 2 * d), Argb.WithAlpha(S.Ink, 0.85));
                    S.Fill(c, new RectD(mx + 1.5 * u, y - 2 * d, d, d * 0.7), FlagColour);
                    break;
            }
        }
        var font = S.Font((f.Square ? 22 : 24) * u, FontWeight.Regular);
        S.Text(c, DayWrap.Clock(l.RealStart, f.R.Zone), font, S.Tertiary, f.M, y + 22 * u, f.Inner);
        S.Text(c, DayWrap.Clock(l.RealEnd, f.R.Zone), font, S.Tertiary, f.M, y + 22 * u, f.Inner, TextAlign.Right);
        if (f.Square && !f.Wide) return;
        // What the marks mean, once, quietly: under the clocks when tall, between
        // them when wide.
        var lf = S.Font(22 * u, FontWeight.Regular);
        var words = new List<string> { "a step" };
        if (l.Errors > 0) words.Add("an error");
        if (l.Waited >= 1) words.Add("waited on you");
        var keyWidth = words.Sum(s => 22 * u + S.Measure(c, s, lf).Width + 30 * u) - 30 * u;
        var lx = f.Wide ? f.M + (f.Inner - keyWidth) / 2 : f.M;
        var ly = f.Wide ? y + 22 * u + font.PointSize * 0.62 : y + 96 * u;
        void Key(Action swatch, string s)
        {
            swatch();
            lx += 22 * u;
            S.Text(c, s, lf, S.Tertiary, lx, ly - lf.PointSize * 0.62, 300 * u);
            lx += S.Measure(c, s, lf).Width + 30 * u;
        }
        Key(() => S.Fill(c, new RectD(lx, ly - 5 * u, 10 * u, 10 * u), S.Ink), "a step");
        if (l.Errors > 0)
            Key(() => S.Fill(c, new RectD(lx, ly - 6 * u, 12 * u, 12 * u), S.Removed), "an error");
        if (l.Waited >= 1)
            Key(() => S.Fill(c, new RectD(lx + 4 * u, ly - 12 * u, 4 * u, 24 * u), Argb.WithAlpha(S.Ink, 0.85)),
                "waited on you");
    }

    // MARK: - Footer

    /// The foot every shared card carries (`WrapStyle.Signature`): a hairline, Clawd,
    /// and "AgentBar · free for Windows · <home>".
    private static void Footer(Frame f) =>
        S.Signature(f.C, f.H, f.U, f.M, f.Inner, f.Square, 1);
}
