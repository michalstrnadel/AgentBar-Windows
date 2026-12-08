using System.Globalization;
using AgentBar.Core.Agents;
using AgentBar.Core.Mascot;
using AgentBar.Core.Sessions;
using AgentBar.Core.Text;
using S = AgentBar.Core.Recap.WrapStyle;

namespace AgentBar.Core.Recap;

/// Draws Your Day: one card, at any moment of the two seconds it takes to build.
///
/// A recap you open every evening is read, not watched, so it is one card with
/// everything on it rather than a story of slides — the card is the point, and a
/// story was a longer way to the same numbers. It builds once (the words rise,
/// the time counts up, the hours grow, the rows land) and then holds still.
///
/// **One deterministic function** — `Draw(canvas, seconds, wrap, size, still)` — is the
/// window, the PNG, the GIF and the MP4. Nothing here keeps state between frames: the
/// card at 1.3 s looks the same every time it is drawn, which is what lets an export be
/// exactly what was on screen and lets a test hold a frame still.
///
/// The canvas is flipped (y down). Layout is in units of `u`, the canvas's short
/// side over 1080, so the 405-point window and the 1080-pixel export are the same
/// picture at two sizes. Portrait (9:16) and square share one layout that gives
/// the square less room, not a second design. The bitmap itself is the WPF side's
/// (`RecapBitmap.Render` over this `Draw`).
public static class WrapRenderer
{
    /// How long the card takes to build. Past this every frame is the still card.
    public const double BuildSeconds = 2.6;

    /// One moment of the card: what Wrapped and Replay reuse for their own frames.
    public readonly record struct Frame(ICanvas C, DayWrap W, double Seconds, SizeD Size, bool Still)
    {
        public double Width => Size.Width;
        public double Height => Size.Height;
        public double U => Math.Min(Width, Height) / 1080;
        /// Side margin.
        public double M => (Square ? 72 : 96) * U;
        public bool Square => Height / Math.Max(1, Width) < 1.3;
        public double Inner => Width - 2 * M;
        public double A(double delay, double dur = 0.7) => Still ? 1 : WrapStyle.Appear(Seconds, delay, dur);
        /// Entrance offset: slides up `by` units as `a` goes 0 → 1.
        public double Rise(double a, double by = 60) => (1 - WrapStyle.EaseOut(a)) * by * U;
    }

    /// Draws the card `seconds` into its build. `still` draws the finished card —
    /// the PNG, reduced motion, and any frame a test wants to hold.
    public static void Draw(ICanvas c, double seconds, DayWrap wrap, SizeD size, bool still = false)
    {
        var f = new Frame(c, wrap, still ? 99 : seconds, size, still);
        c.Save();
        c.ClipRect(new RectD(0, 0, size.Width, size.Height));
        Card(f);
        c.Restore();
    }

    // MARK: - The card

    /// Paper, ink, and the agents' own colours on the bars and nowhere else. A
    /// recap people post is a thing they put their name to; it should look made,
    /// not generated — no glows, no badges, no headline in a colour of its own.
    private static void Card(Frame f)
    {
        S.Fill(f.C, new RectD(0, 0, f.Width, f.Height), S.Paper);
        var y = Header(f, (f.Square ? 56 : 104) * f.U);
        if (f.W.Pending)
            Adding(f, y + (f.Square ? 40 : 80) * f.U);
        else if (f.W.IsEmpty)
            Empty(f, y + (f.Square ? 40 : 80) * f.U);
        else
        {
            y = Hero(f, y + (f.Square ? 34 : 64) * f.U);
            y = f.W.Range == WrapRange.Today ? Chart(f, y + (f.Square ? 34 : 70) * f.U)
                : Skyline(f, y + (f.Square ? 34 : 70) * f.U);
            Rows(f, y + (f.Square ? 26 : 56) * f.U);
        }
        Footer(f);
    }

    // MARK: Header

    /// The date on the left, the range on the right, a hairline under both.
    /// Returns the hairline's y.
    private static double Header(Frame f, double top)
    {
        var a = f.A(0.0, 0.5);
        var font = S.Font((f.Square ? 26 : 30) * f.U, FontWeight.Semibold);
        S.Text(f.C, DateLine(f.W), font, S.Ink, f.M, top, f.Inner, alpha: a);
        S.Text(f.C, f.W.Range.Title(), font, S.Secondary, f.M, top, f.Inner, TextAlign.Right, alpha: a);
        var y = top + font.PointSize * 1.25 + (f.Square ? 18 : 26) * f.U;
        S.Fill(f.C, new RectD(f.M, y, f.Inner * S.EaseOut(f.A(0.05, 0.6)), Math.Max(1, 2 * f.U)), S.Hairline);
        return y;
    }

    /// The numbers are still being read: one quiet line, nothing that looks like
    /// a result.
    private static void Adding(Frame f, double y) =>
        S.Text(f.C, AddingLine(f.W.Range), S.Font(36 * f.U, FontWeight.Regular), S.Secondary, f.M, y, f.Inner,
               lineHeight: 1.3, alpha: 1);

    /// "Adding up your day…" — also the window's words while a recap is read.
    public static string AddingLine(WrapRange r) => $"Adding up {r.Title().ToLowerInvariant()}…";

    /// "A quiet day." and the line under it: what an empty recap says.
    public static (string Title, string Line) EmptyWords(WrapRange r) =>
        ($"A quiet {(r == WrapRange.Today ? "day" : r == WrapRange.Week ? "week" : "month")}.",
         $"Nothing has finished yet {r.Phrase()}. Come back when your agents have worked.");

    private static void Empty(Frame f, double y)
    {
        var (title, line) = EmptyWords(f.W.Range);
        var a = f.A(0.15, 0.7);
        var h = S.Text(f.C, title, S.Font((f.Square ? 110 : 140) * f.U, FontWeight.Semibold), S.Ink, f.M,
                       y + f.Rise(a, 30), f.Inner, tracking: -30, lineHeight: 1.0, alpha: a);
        var b = f.A(0.4);
        S.Text(f.C, line, S.Font(36 * f.U, FontWeight.Regular), S.Secondary,
               f.M, y + h + 24 * f.U + f.Rise(b, 20), f.Inner, lineHeight: 1.3, alpha: b);
    }

    // MARK: Hero — agent time, and who you were

    private static string Plural(int n) => n == 1 ? "" : "s";

    /// "of agent time across 4 sessions — 3h on the clock": the line under the big number.
    public static string HeroLine(DayWrap w)
    {
        var what = w.Timed > 0 ? $"of agent time across {w.Sessions} session{Plural(w.Sessions)}"
            : $"session{Plural(w.Sessions)} finished";
        if (w.Timed > 0 && w.Timed < w.Sessions) what += $", {w.Timed} of them timed";
        if (w.BusySeconds > 0 && w.BusySeconds < w.AgentSeconds - 60)
            what += $" — {HistoryDigest.Duration(w.BusySeconds)} on the clock";
        return what;
    }

    private static double Hero(Frame f, double y)
    {
        var w = f.W;
        var p = S.EaseOut(f.A(0.2, 1.3));
        var big = w.Timed > 0 ? S.Duration(w.AgentSeconds, p) : S.Grouped(RecapTime.Round(w.Sessions * p));
        // Sized for the widest number the count passes through ("10h 59m" on its
        // way to "11h"), so it neither changes size nor wraps as it runs.
        var widest = w.Timed > 0 && w.AgentSeconds >= 3_600
            ? $"{(int)(w.AgentSeconds / 3_600)}h 59m" : (w.Timed > 0 ? "59m" : S.Grouped(w.Sessions));
        var font = S.Fitting(f.C, widest, (f.Square ? 150 : 210) * f.U, f.Inner, FontWeight.Semibold, tracking: -35);
        var h = S.Text(f.C, big, font, S.Ink, f.M - 4 * f.U, y, f.Width * 2, tracking: -35, lineHeight: 0.95,
                       alpha: f.A(0.15, 0.3));
        var below = y + h - font.PointSize * 0.06;

        var b = f.A(0.5);
        below += S.Text(f.C, HeroLine(w), S.Font((f.Square ? 28 : 34) * f.U, FontWeight.Regular), S.Secondary, f.M,
                        below + f.Rise(b, 14), f.Inner, lineHeight: 1.25, alpha: b);

        // Who you were, as a sentence rather than a title card.
        var c = f.A(0.75);
        var p2 = w.Persona;
        var size = (f.Square ? 32 : 40) * f.U;
        var line = new[]
        {
            new TextRun(p2.Title + ". ", S.Font(size, FontWeight.Semibold), Argb.WithAlpha(S.Ink, c)),
            new TextRun(p2.Reason, S.Font(size, FontWeight.Regular), Argb.WithAlpha(S.Secondary, c)),
        };
        below += (f.Square ? 16 : 30) * f.U;
        below += S.Rich(f.C, line, f.M, below + f.Rise(c, 14), f.Inner, 1.25);
        return below;
    }

    // MARK: Chart — the shape of the day

    private static double Chart(Frame f, double y)
    {
        var w = f.W;
        var bins = w.Bins;
        if (bins.Count == 0 || !(bins.Max() > 0)) return y;
        var maxBin = bins.Max();
        var today = w.Range == WrapRange.Today;
        var la = f.A(0.6);
        var titleFont = S.Font((f.Square ? 24 : 28) * f.U, FontWeight.Semibold);
        if (!f.Square)
            S.Text(f.C, today ? "Through the day" : "Through the week", titleFont, S.Secondary, f.M, y, f.Inner, alpha: la);
        var chartH = (f.Square ? 120 : 260) * f.U;
        var top = y + (f.Square ? 40 : 96) * f.U;
        var bottom = top + chartH;
        var gap = (today ? 8 : 22) * f.U;
        var bw = (f.Inner - gap * (bins.Count - 1)) / bins.Count;
        int? best = today ? null : FirstMax(bins);

        S.Fill(f.C, new RectD(f.M, bottom, f.Inner, Math.Max(1, 2 * f.U)), S.Hairline);
        for (var i = 0; i < bins.Count; i++)
        {
            var v = bins[i];
            if (!(v > 0)) continue;
            var g = S.EaseOut(f.A(0.55 + i * (today ? 0.02 : 0.07), 0.6));
            var h = Math.Max(4 * f.U, chartH * (v / maxBin)) * g;
            var agent = i < w.BinAgents.Count ? w.BinAgents[i] : "";
            S.Pill(f.C, new RectD(f.M + i * (bw + gap), bottom - h, bw, h), S.OnPaper(agent), Math.Min(bw / 2, 6 * f.U));
        }
        var labels = today
            ? new List<(int, string)> { (0, "00"), (6, "06"), (12, "12"), (18, "18"), (23, "23") }
            : Enumerable.Range(0, bins.Count).Select(i => (i, Weekday(w.BinStart(i), true, w.Zone))).ToList();
        foreach (var (i, l) in labels)
        {
            var x = f.M + i * (bw + gap);
            S.Text(f.C, l, S.Font(22 * f.U, i == best ? FontWeight.Semibold : FontWeight.Regular),
                   i == best ? S.Ink : S.Tertiary, x - 40 * f.U, bottom + 14 * f.U, bw + 80 * f.U, TextAlign.Center,
                   alpha: la);
        }

        // One thin line and a few words: the peak on a day, the best day in a week.
        (double X, string Label)? mark = null;
        if (best is { } bi)
            mark = (f.M + bi * (bw + gap) + bw / 2,
                    $"Best day, {Weekday(w.BinStart(bi), false, w.Zone)}: {HistoryDigest.Duration(bins[bi])}");
        else if (w.Peak >= 2)
        {
            var span = w.BinLength * bins.Count;
            mark = (f.M + f.Inner * S.Clamp((w.PeakAt - w.Start) / span), $"{w.Peak} at once, {DayWrap.Clock(w.PeakAt, w.Zone)}");
        }
        if (mark is { } mk)
        {
            var d = f.A(1.4, 0.5);
            var lineTop = top - 34 * f.U;
            S.Fill(f.C, new RectD(mk.X - 1 * f.U, lineTop, Math.Max(1, 2 * f.U), bottom - lineTop),
                   Argb.WithAlpha(S.Ink, 0.55 * d));
            var font = S.Font(24 * f.U, FontWeight.Medium);
            var tw = S.Measure(f.C, mk.Label, font).Width;
            var left = mk.X + 12 * f.U + tw <= f.Width - f.M;
            S.Text(f.C, mk.Label, font, S.Ink, left ? mk.X + 12 * f.U : mk.X - 12 * f.U - tw, lineTop - 6 * f.U,
                   tw + 4 * f.U, alpha: d);
        }
        // You, under the agents: a dot per hour you typed a prompt or answered a
        // request, bigger the more you did — the day's other half.
        var maxYou = w.YouBins.Count > 0 ? w.YouBins.Max() : 0;
        var youY = bottom + (f.Square ? 50 : 66) * f.U;
        if (maxYou > 0)
        {
            for (var i = 0; i < w.YouBins.Count; i++)
            {
                var cnt = w.YouBins[i];
                if (cnt <= 0) continue;
                var d = f.A(0.9 + i * (today ? 0.015 : 0.05), 0.4);
                var r = (3 + 8 * Math.Sqrt((double)cnt / maxYou)) * f.U * S.EaseOut(d);
                S.Circle(f.C, new PointD(f.M + i * (bw + gap) + bw / 2, youY), r, Argb.WithAlpha(S.Ink, 0.8));
            }
        }

        // Which colour is whom: the agents that own a bar, in the order of the day,
        // and you.
        var seen = new List<string>();
        foreach (var a in w.BinAgents) if (a.Length > 0 && !seen.Contains(a)) seen.Add(a);
        var lx = f.M;
        var ly = (maxYou > 0 ? youY + 22 * f.U : bottom) + (f.Square ? 44 : 56) * f.U - (maxYou > 0 ? 24 * f.U : 0);
        var lf = S.Font(22 * f.U, FontWeight.Regular);
        foreach (var id in seen.Take(5))
        {
            var name = Agent.ById(id).Name;
            var sw = 14 * f.U;
            if (!(lx + sw + 10 * f.U + S.Measure(f.C, name, lf).Width <= f.Width - f.M)) break;
            S.Pill(f.C, new RectD(lx, ly + 5 * f.U, sw, sw), Argb.WithAlpha(S.OnPaper(id), la), 3 * f.U);
            lx += sw + 10 * f.U;
            S.Text(f.C, name, lf, S.Secondary, lx, ly, 300 * f.U, alpha: la);
            lx += S.Measure(f.C, name, lf).Width + 28 * f.U;
        }
        if (maxYou > 0 && lx + 140 * f.U <= f.Width - f.M)
        {
            S.Circle(f.C, new PointD(lx + 7 * f.U, ly + 12 * f.U), 7 * f.U, Argb.WithAlpha(S.Ink, 0.8 * la));
            S.Text(f.C, "You — prompts and answers", lf, S.Secondary, lx + 24 * f.U, ly, 400 * f.U, alpha: la);
        }
        return ly + (seen.Count == 0 && maxYou == 0 ? 0 : 40 * f.U) + (f.Square ? 10 : 30) * f.U;
    }

    private static int? FirstMax(IReadOnlyList<double> xs)
    {
        if (xs.Count == 0) return null;
        var best = 0;
        for (var i = 1; i < xs.Count; i++) if (xs[best] < xs[i]) best = i;
        return best;
    }

    // MARK: Skyline — the shape of a week or a month

    /// A week or a month as a row of buildings: one flat isometric column a day,
    /// as tall as that day's agent time and stacked in the agents' colours, with
    /// your prompts and answers as dots on the roofs. Three flat tones per colour
    /// — front, side, roof — and nothing that glows; the columns rise once as the
    /// card builds, each a beat after the one before, the same at every frame.
    private static double Skyline(Frame f, double y)
    {
        var w = f.W;
        var bins = w.Bins;
        if (bins.Count == 0 || !(bins.Max() > 0)) return y;
        var maxBin = bins.Max();
        var month = w.Range == WrapRange.Month;
        var n = bins.Count;
        var la = f.A(0.6);
        if (!f.Square)
            S.Text(f.C, month ? "Through the month" : "Through the week", S.Font(28 * f.U, FontWeight.Semibold),
                   S.Secondary, f.M, y, f.Inner, alpha: la);
        var g = new SkylineGeometry(f, n);
        var chartH = (f.Square ? 130 : 270) * f.U;
        var top = y + (f.Square ? 44 : 104) * f.U;
        var bottom = top + chartH;
        // The tallest column's roof stays clear of the best day's words above it.
        var tallest = chartH - g.Lift - 26 * f.U;
        var best = FirstMax(bins);
        var maxYou = w.YouBins.Count > 0 ? w.YouBins.Max() : 0;

        S.Fill(f.C, new RectD(f.M, bottom, f.Inner, Math.Max(1, 2 * f.U)), S.Hairline);
        var roofs = Enumerable.Repeat(bottom, n).ToArray();
        for (var i = 0; i < n; i++)
        {
            var x = g.X(i);
            var rise = S.EaseOut(f.A(0.55 + i * (month ? 0.025 : 0.08), 0.6));
            var h = bins[i] > 0 ? Math.Max(4 * f.U, tallest * (bins[i] / maxBin)) * rise : 0;
            // An empty day is a lot with nothing on it: its footprint, in hairline.
            if (!(h > 0))
            {
                g.Roof(x, bottom, Argb.WithAlpha(S.Hairline, la));
                continue;
            }
            var slices = i < w.Stacks.Count && w.Stacks[i].Count > 0
                ? w.Stacks[i]
                : new[] { new DayWrap.Slice(i < w.BinAgents.Count ? w.BinAgents[i] : "", bins[i]) };
            var total = slices.Sum(s => s.Seconds);
            var floor = bottom;
            foreach (var s in slices)
            {
                var sh = h * (s.Seconds / Math.Max(1, total));
                if (!(sh > 0.2)) continue;
                var col = S.OnPaper(s.Agent);
                g.Block(x, floor, floor - sh, col, S.Mix(col, S.Ink, 0.3));
                floor -= sh;
            }
            var roofColour = S.Mix(S.OnPaper(slices.Count > 0 ? slices[^1].Agent : ""), S.Paper, 0.4);
            g.Roof(x, bottom - h, roofColour);
            roofs[i] = bottom - h;
        }
        // You, on the roofs: more dots for more of you, in a grid the roof can hold.
        if (maxYou > 0)
        {
            for (var i = 0; i < w.YouBins.Count; i++)
            {
                var cnt = w.YouBins[i];
                if (cnt <= 0) continue;
                var d = f.A(0.95 + i * (month ? 0.02 : 0.06), 0.4);
                if (!(d > 0)) continue;
                var cap = g.Cols * g.RowsOnRoof;
                var k = Math.Max(1, RecapTime.Round(cap * Math.Sqrt((double)cnt / maxYou)));
                for (var j = 0; j < Math.Min(cap, k); j++)
                {
                    var uu = (j % g.Cols + 0.5) / g.Cols;
                    var vv = (j / g.Cols + 0.5) / g.RowsOnRoof;
                    S.Circle(f.C, g.OnRoof(g.X(i), roofs[i], uu, vv), g.Dot * S.EaseOut(d), Argb.WithAlpha(S.Ink, 0.8));
                }
            }
        }

        // The days under the columns: every one in a week, every seventh back
        // from today in a month.
        for (var i = 0; i < n; i++)
        {
            if (month && (n - 1 - i) % 7 != 0) continue;
            var t = Mid(w, i);
            var l = month ? DayNumber(t, w.Zone) : Weekday(t, true, w.Zone);
            S.Text(f.C, l, S.Font(22 * f.U, i == best ? FontWeight.Semibold : FontWeight.Regular),
                   i == best ? S.Ink : S.Tertiary, g.X(i) - 40 * f.U, bottom + 14 * f.U, g.Bw + 80 * f.U,
                   TextAlign.Center, alpha: la);
        }

        // The best day: one thin line down to its roof, and a few words.
        if (best is { } b && bins[b] > 0)
        {
            var d = f.A(1.4, 0.5);
            var mx = g.X(b) + (g.Bw + g.Depth) / 2;
            var lineTop = top - 34 * f.U;
            var roof = roofs[b] - g.Lift - 6 * f.U;
            if (roof > lineTop)
                S.Fill(f.C, new RectD(mx - 1 * f.U, lineTop, Math.Max(1, 2 * f.U), roof - lineTop),
                       Argb.WithAlpha(S.Ink, 0.55 * d));
            var label = $"Best day, {(month ? DayName(Mid(w, b), w.Zone) : Weekday(Mid(w, b), false, w.Zone))}: "
                + HistoryDigest.Duration(bins[b]);
            var font = S.Font(24 * f.U, FontWeight.Medium);
            var tw = S.Measure(f.C, label, font).Width;
            var left = mx + 12 * f.U + tw <= f.Width - f.M;
            S.Text(f.C, label, font, S.Ink, left ? mx + 12 * f.U : mx - 12 * f.U - tw, lineTop - 6 * f.U, tw + 4 * f.U,
                   alpha: d);
        }

        // Which colour is whom, and you.
        var seen = new List<string>();
        foreach (var bin in w.Stacks)
            foreach (var s in bin)
                if (s.Agent.Length > 0 && !seen.Contains(s.Agent)) seen.Add(s.Agent);
        if (seen.Count == 0)
            foreach (var a in w.BinAgents) if (a.Length > 0 && !seen.Contains(a)) seen.Add(a);
        var ly = bottom + (f.Square ? 54 : 70) * f.U;
        Legend(f, seen, maxYou > 0 ? "You — dots on the roofs" : null, ly, la);
        return ly + 40 * f.U + (f.Square ? 10 : 30) * f.U;
    }

    /// The skyline's geometry: column width, the gap, how far a column's side
    /// and roof reach back, and where things sit on a roof.
    private readonly record struct SkylineGeometry(Frame F, int N)
    {
        public double Gap => (N <= 7 ? 30 : 6) * F.U;
        /// How deep a column is, as a share of its width.
        public double K => N <= 7 ? 0.36 : 0.5;
        public double Bw => (F.Inner - Gap * (N - 1)) / (N + K);
        public double Depth => Bw * K;
        /// How far up the back edge is: the roof's slant.
        public double Lift => Depth * 0.5;
        public int Cols => N <= 7 ? 5 : 1;
        public int RowsOnRoof => 2;
        public double Dot => (N <= 7 ? 4.5 : 3.2) * F.U;
        public double X(int i) => F.M + i * (Bw + Gap);

        /// A point on the roof at `y`: `u` across the front edge, `v` back.
        public PointD OnRoof(double x, double y, double u, double v) => new(x + u * Bw + v * Depth, y - v * Lift);

        /// One storey: its front face and its side, from `from` (lower) up to `to`.
        public void Block(double x, double from, double to, uint front, uint side)
        {
            S.Fill(F.C, new RectD(x, to, Bw, from - to + 0.5), front);
            F.C.FillPolygon(new[]
            {
                new PointD(x + Bw, from), new PointD(x + Bw, to),
                new PointD(x + Bw + Depth, to - Lift), new PointD(x + Bw + Depth, from - Lift),
            }, side);
        }

        public void Roof(double x, double y, uint colour) =>
            F.C.FillPolygon(new[]
            {
                new PointD(x, y), new PointD(x + Bw, y),
                new PointD(x + Bw + Depth, y - Lift), new PointD(x + Depth, y - Lift),
            }, colour);
    }

    /// Swatches and names, left to right, as many as fit; then you.
    private static void Legend(Frame f, IReadOnlyList<string> agents, string? you, double ly, double la)
    {
        var lx = f.M;
        var lf = S.Font(22 * f.U, FontWeight.Regular);
        foreach (var id in agents.Take(5))
        {
            var name = Agent.ById(id).Name;
            var sw = 14 * f.U;
            if (!(lx + sw + 10 * f.U + S.Measure(f.C, name, lf).Width <= f.Width - f.M)) break;
            S.Pill(f.C, new RectD(lx, ly + 5 * f.U, sw, sw), Argb.WithAlpha(S.OnPaper(id), la), 3 * f.U);
            lx += sw + 10 * f.U;
            S.Text(f.C, name, lf, S.Secondary, lx, ly, 300 * f.U, alpha: la);
            lx += S.Measure(f.C, name, lf).Width + 28 * f.U;
        }
        if (you is not null && lx + 24 * f.U + S.Measure(f.C, you, lf).Width <= f.Width - f.M)
        {
            S.Circle(f.C, new PointD(lx + 7 * f.U, ly + 12 * f.U), 7 * f.U, Argb.WithAlpha(S.Ink, 0.8 * la));
            S.Text(f.C, you, lf, S.Secondary, lx + 24 * f.U, ly, 400 * f.U, alpha: la);
        }
    }

    // MARK: Rows — the rest of the day

    public sealed record Tile(string Caption, string Value, string Detail, uint Color)
    {
        /// An agent whose mark sits beside the value.
        public string? Agent { get; init; }
        /// The value in two colours: "+3,160" in green, then "−1,000" in red.
        public (string Text, uint Color)? Second { get; init; }
    }

    /// The facts that exist, in the order they are worth: the top agent, the code,
    /// your answers and prompts, the longest run and the busiest hour, then the
    /// projects, the agents and what failed.
    public static List<Tile> TileFacts(DayWrap w)
    {
        var out_ = new List<Tile>();
        var z = w.Zone;
        if (w.TopAgent is { } top)
        {
            var share = w.AgentSeconds > 0
                ? $"{RecapTime.Round(top.Seconds / w.AgentSeconds * 100)} % · {HistoryDigest.Duration(top.Seconds)}"
                : $"{top.Sessions} of {w.Sessions} sessions";
            out_.Add(new Tile("Top agent", top.Name, share, S.OnPaper(top.Id)) { Agent = top.Id });
        }
        if (w.ChangeMeasured > 0 && w.LinesAdded + w.LinesRemoved > 0)
        {
            var detail = $"{S.Grouped(w.FilesChanged)} file{Plural(w.FilesChanged)}";
            if (w.ChangeMeasured < w.Sessions) detail += $", {w.ChangeMeasured} of {w.Sessions} sessions";
            out_.Add(new Tile("Changed", "+" + S.Grouped(w.LinesAdded), detail, S.Added)
            {
                Second = ("−" + S.Grouped(w.LinesRemoved), S.Removed),
            });
        }
        // Trust: what was decided, and what auto mode stopped on its own — beside
        // your answers, never in the figure: nobody asked you about those.
        var decided = w.Waits.Answered + w.Waits.ByRules;
        var stopped = w.Waits.AutoRefused.Count;
        if (decided > 0 || stopped > 0)
        {
            var bits = new List<string>();
            if (decided > 0 && stopped > 0) bits.Add($"{stopped} stopped by auto mode");
            if (w.Waits.ByRules > 0) bits.Add($"{w.Waits.ByRules} by your rules");
            if (w.Waits.Waited >= 60) bits.Add($"they waited {HistoryDigest.Duration(w.Waits.Waited)}");
            else if (w.Waits.Fastest is { } fast) bits.Add($"fastest {S.ShortWait(fast)}");
            out_.Add(new Tile("Trust", decided > 0 ? $"{S.Grouped(decided)} answered" : $"{S.Grouped(stopped)} stopped",
                              decided > 0 ? string.Join(" · ", bits) : "by auto mode", S.Ink));
        }
        if (w.Prompts > 0)
        {
            var at = w.YourBin is { } yb ? $"most around {HourLabel(w, yb)}" : "";
            out_.Add(new Tile("Your prompts", S.Grouped(w.Prompts), at, S.Ink));
        }
        if (w.Crossings.Count > 0)
        {
            var c = w.Crossings[^1];
            var many = w.Crossings.Count > 1 && c.Path.Length > 0 ? $" · {w.Crossings.Count} in all" : "";
            // Shared without names, the count stands where the file's name was.
            var n = w.Crossings.Count;
            out_.Add(new Tile("Crossed paths", c.Path.Length == 0 ? (n == 1 ? "once" : $"{n} times") : c.File,
                              $"{Flyby.Who(c.Second.Agent, c.First.Agent)}, {Flyby.Apart(c.Gap)}{many}", S.Ink));
        }
        if (w.Longest is { } l && l.Seconds >= 60)
            out_.Add(new Tile("Longest run", HistoryDigest.Duration(l.Seconds),
                              l.Task.Length == 0 ? Agent.ById(l.Agent).Name : $"“{Clip(l.Task, 60)}”", S.Ink));
        if (w.BusiestBin is { } b)
            out_.Add(new Tile(w.Range == WrapRange.Today ? "Busiest hour" : "Busiest day", HourLabel(w, b),
                              $"{HistoryDigest.Duration(w.Bins[b])} of agent work", S.Ink));
        if (w.Peak >= 2)
        {
            var when = DayWrap.Clock(w.PeakAt, z) + (w.Range == WrapRange.Today ? "" : ", " + DayName(w.PeakAt, z));
            out_.Add(new Tile("High score", $"{w.Peak} at once", $"agents working at {when}", S.Ink));
        }
        if (w.HandsOffLongest >= 15 * 60)
        {
            var when = DayWrap.Clock(w.HandsOffAt, z) + (w.Range == WrapRange.Today ? "" : ", " + DayName(w.HandsOffAt, z));
            out_.Add(new Tile("Longest hands-off", HistoryDigest.Duration(w.HandsOffLongest),
                              $"from {when}, nothing from you", S.Ink));
        }
        if (w.KeptAwake >= 60)
        {
            var forAgents = w.KeptAwakeForAgents >= w.KeptAwake / 2;
            out_.Add(new Tile("PC kept awake", HistoryDigest.Duration(w.KeptAwake),
                              forAgents ? "for your agents" : "by Keep PC Awake", S.Ink));
        }
        if (w.Projects.Count > 0)
        {
            var p = w.Projects[0];
            var rest = w.Projects.Skip(1).Select(x => x.Name).ToList();
            var detail = rest.Count == 0
                ? (p.Seconds > 0 ? HistoryDigest.Duration(p.Seconds) : $"{p.Sessions} session{Plural(p.Sessions)}")
                : "then " + string.Join(", ", rest);
            out_.Add(new Tile("Top project", p.Name, detail, S.Ink));
        }
        if (w.Agents.Count >= 2)
            out_.Add(new Tile("Agents", $"{w.Agents.Count}",
                              string.Join(", ", w.Agents.Skip(1).Take(3).Select(a => a.Name)), S.Ink));
        if (w.Failed > 0)
            out_.Add(new Tile("Failed", $"{w.Failed}", $"of {w.Sessions} sessions", S.Removed));
        return out_;
    }

    /// `Handoff.clip`: one line, straight quotes, cut at a word to at most `max`.
    public static string Clip(string s, int max)
    {
        var one = string.Join(" ", s.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None)
                .Select(Chars.TrimSpaces).Where(x => x.Length > 0))
            .Replace("“", "\"").Replace("”", "\"");
        if (Chars.Count(one) <= max) return one;
        var cut = Chars.Prefix(one, max - 1);
        var space = cut.LastIndexOf(' ');
        var word = space >= 0 ? cut[..space] : cut;
        return (Chars.Count(word) > max / 2 ? word : cut) + "…";
    }

    /// The facts as a list: label on the left, value on the right, a hairline
    /// between. A table reads faster than a grid of boxes, and needs no boxes.
    private static void Rows(Frame f, double y)
    {
        var facts = TileFacts(f.W);
        var rowH = (f.Square ? 74 : 104) * f.U;
        var footerTop = f.Height - FooterHeight(f);
        var fit = Math.Max(0, (int)((footerTop - y) / rowH));
        var labelFont = S.Font((f.Square ? 26 : 32) * f.U, FontWeight.Regular);
        var valueFont = S.Font((f.Square ? 30 : 38) * f.U, FontWeight.Semibold);
        var detailFont = S.Font((f.Square ? 24 : 28) * f.U, FontWeight.Regular);
        var shown = facts.Take(Math.Min(fit, f.Square ? 3 : 6)).ToList();
        for (var i = 0; i < shown.Count; i++)
        {
            var t = shown[i];
            var a = f.A(1.0 + i * 0.1, 0.5);
            var ry = y + i * rowH + f.Rise(a, 12);
            var mid = ry + rowH / 2;
            if (i > 0)
                S.Fill(f.C, new RectD(f.M, y + i * rowH, f.Inner, Math.Max(1, 2 * f.U)), Argb.WithAlpha(S.Hairline, a));
            S.Text(f.C, t.Caption, labelFont, S.Secondary, f.M, mid - labelFont.PointSize * 0.62, f.Inner * 0.4, alpha: a);

            // Right-aligned: detail, then value, then the second value — read from
            // the right edge in.
            var right = f.Width - f.M;
            void Put(string s, FontSpec font, uint color, double gap = 0)
            {
                var width = S.Measure(f.C, s, font).Width;
                right -= width;
                S.Text(f.C, s, font, color, right, mid - font.PointSize * 0.62, width + 4 * f.U, alpha: a);
                right -= gap;
            }
            if (t.Second is { } sec) Put(sec.Text, valueFont, sec.Color, 14 * f.U);
            // Colour only where it means something: the lines added and removed.
            Put(t.Value, valueFont, t.Second is null ? S.Ink : t.Color, 16 * f.U);
            if (t.Agent is { } id)
            {
                var side = valueFont.PointSize * 0.95;
                if (id == "claude")
                {
                    var px = side / 12;
                    right -= 22 * px;
                    S.Clawd(f.C, S.ClawdPoses(ClawdScene.Think).FirstOrDefault() ?? "", new PointD(right, mid - 6 * px), px, a);
                }
                else if (S.MarkKey(id) is { } key && f.C.ImageAspect(key) is { } ratio0)
                {
                    var ratio = Math.Max(ratio0, 1e-6);
                    var mw = Math.Min(side * ratio, side * 1.4);
                    right -= mw;
                    S.Image(f.C, key, new RectD(right, mid - mw / ratio / 2, mw, mw / ratio), a);
                }
                right -= 16 * f.U;
            }
            if (t.Detail.Length > 0 && !f.Square)
            {
                var room = right - (f.M + f.Inner * 0.34);
                var d = t.Detail;
                // Whole parts first: "answered · 3 stopped by auto mode" loses its
                // last part before any word is cut.
                while (d.Contains(" · ") && S.Measure(f.C, d, detailFont).Width > room)
                    d = d[..d.LastIndexOf(" · ", StringComparison.Ordinal)];
                while (Chars.Count(d) > 4 && S.Measure(f.C, d, detailFont).Width > room)
                    d = Chars.Prefix(d, Math.Max(0, Chars.Count(d) - 2)) + "…";
                if (S.Measure(f.C, d, detailFont).Width <= room) Put(d, detailFont, S.Tertiary);
            }
        }
    }

    // MARK: Footer

    /// The middle of bin `i`: what a day's name is read at, so a day an hour
    /// longer or shorter (the clocks changing) is still called by its own name.
    private static double Mid(DayWrap w, int i) => w.BinStart(i) + w.BinLength / 2;

    /// "14:00–15:00" for a day's bin, "Tuesday" for a week's, "Tue 14 Oct" for a month's.
    public static string HourLabel(DayWrap w, int i)
    {
        if (w.Range == WrapRange.Month) return DayName(Mid(w, i), w.Zone);
        if (w.Range != WrapRange.Today) return Weekday(Mid(w, i), false, w.Zone);
        return string.Create(CultureInfo.InvariantCulture, $"{i:00}:00–{(i + 1) % 24:00}:00");
    }

    private static double FooterHeight(Frame f) => (f.Square ? 90 : 150) * f.U;

    private static void Footer(Frame f) =>
        S.Signature(f.C, f.Height, f.U, f.M, f.Inner, f.Square, f.A(1.5, 0.6));

    // MARK: - Words

    /// "Tuesday, 7 October" for a day; "1 Oct – 7 Oct" for a week or a month.
    public static string DateLine(DayWrap w) => w.Range == WrapRange.Today
        ? RecapTime.Format(w.Start, "dddd, d MMMM", w.Zone)
        : RecapTime.Format(w.Start, "d MMM", w.Zone) + " – " + RecapTime.Format(w.End, "d MMM", w.Zone);

    /// "Tue 14 Oct".
    public static string DayName(double t, TimeZoneInfo? zone = null) =>
        RecapTime.Format(t, "ddd d MMM", zone ?? TimeZoneInfo.Local);

    /// "14".
    private static string DayNumber(double t, TimeZoneInfo zone) => RecapTime.Format(t, "%d", zone);

    /// "Tuesday", or "T" (the narrow form `EEEEE`) when `short`.
    private static string Weekday(double t, bool @short, TimeZoneInfo zone)
    {
        var full = RecapTime.Format(t, "dddd", zone);
        return @short ? full[..1] : full;
    }
}
