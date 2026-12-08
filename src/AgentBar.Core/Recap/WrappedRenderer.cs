using System.Globalization;
using AgentBar.Core.Agents;
using AgentBar.Core.Mascot;
using S = AgentBar.Core.Recap.WrapStyle;

namespace AgentBar.Core.Recap;

/// Draws AgentBar Wrapped: a year as a short run of slides, and the Agent Arena
/// card on its own.
///
/// Your Day is one card because it is read every evening; a year is looked at once
/// and passed around, so it is a sequence — a few facts a slide, each slide pushed
/// in from the right by the next. Same paper, same ink, same type as Your Day
/// (`WrapStyle`): no glows, no badges, no colour that is not an agent's own.
///
/// **One deterministic function of time** — `Draw(c, t, wrap, size)` — is the
/// window, the GIF and the MP4, like `WrapRenderer`: the frame at 7.3 s looks the
/// same every time it is drawn. Portrait only (9:16); the canvas is flipped and laid
/// out in units of `u`, its width over 1080. The bitmap is the WPF side's
/// (`RecapBitmap.Render` over these functions); the pixel sizes are here.
public static class WrappedRenderer
{
    public enum Slide { Intro, Approvals, HandsOff, Agents, Projects, Persona, Arena, Summary, Empty, Pending }

    /// How long each slide is on screen, entering included.
    public const double SlideSeconds = 4.2;
    /// How long the next slide takes to push the last one out.
    public const double Transition = 0.5;
    /// The summary is held this much longer before a video ends or loops.
    public const double FinalHold = 1.6;

    // MARK: - Export sizes (`WrappedExport`'s numbers, kept here so they are tested)

    /// 9:16, the shape a story or a reel takes.
    public static readonly (int Width, int Height) Pixels = (1080, 1920);
    /// The GIF at half size and a lower frame rate — a size a post will take.
    public static readonly (int Width, int Height) GifPixels = (540, 960);
    public const double GifFps = 12;
    public const int VideoFps = 30;

    /// "slide-3-agents.png" — the verification render's name for slide `i` (0-based).
    public static string SlideFileName(int i, Slide slide) =>
        $"slide-{i + 1}-{char.ToLowerInvariant(slide.ToString()[0])}{slide.ToString()[1..]}.png";

    /// The slides a year has something to say on, in order. A slide with nothing
    /// behind it is left out rather than shown with zeroes.
    public static List<Slide> Slides(Wrapped w)
    {
        if (w.Pending) return new() { Slide.Pending };
        if (w.IsEmpty) return new() { Slide.Empty };
        var out_ = new List<Slide> { Slide.Intro };
        if (w.Answered + w.ByRules + w.AutoRefused > 0) out_.Add(Slide.Approvals);
        if (w.HandsOff >= 60 || w.Night >= 60 || w.Longest >= 60) out_.Add(Slide.HandsOff);
        out_.Add(Slide.Agents);
        if (w.Projects.Count > 0) out_.Add(Slide.Projects);
        out_.AddRange(new[] { Slide.Persona, Slide.Arena, Slide.Summary });
        return out_;
    }

    /// The whole sequence, end to end.
    public static double Duration(Wrapped w) => Slides(w).Count * SlideSeconds + FinalHold;

    /// When slide `i` starts to enter.
    public static double Enters(int i) => i == 0 ? 0 : i * SlideSeconds - Transition;

    /// Which slide is current at `t`: the last one that has finished entering.
    public static int Index(double t, int count)
    {
        if (count <= 0) return 0;
        // Clamp in double first: past the end, (int) of a huge value would overflow.
        return (int)Math.Max(0, Math.Min(count - 1, Math.Floor((t + 1e-9) / SlideSeconds)));
    }

    /// One moment of one slide.
    public readonly record struct Frame(ICanvas C, double Seconds, SizeD Size, bool Still)
    {
        public double W => Size.Width;
        public double H => Size.Height;
        public double U => W / 1080;
        public double M => 96 * U;
        public double Inner => W - 2 * M;
        public double A(double delay, double dur = 0.6) => Still ? 1 : WrapStyle.Appear(Seconds, delay, dur);
        public double P(double delay, double dur = 1.0) => WrapStyle.EaseOut(A(delay, dur));
        public double Rise(double a, double by = 40) => (1 - WrapStyle.EaseOut(a)) * by * U;
        /// Where a slide's body starts and stops: under the header, over the footer.
        public double Top => 250 * U;
        public double Bottom => H - 170 * U;
    }

    // MARK: - The sequence

    /// The sequence `t` seconds in. Past the end, the summary, still.
    public static void Draw(ICanvas c, double t, Wrapped w, SizeD size)
    {
        var list = Slides(w);
        var i = Index(t, list.Count);
        c.Save();
        c.ClipRect(new RectD(0, 0, size.Width, size.Height));
        S.Fill(c, new RectD(0, 0, size.Width, size.Height), S.Paper);
        // Entering: the next slide pushes this one out to the left.
        (int J, double P)? next = null;
        if (i + 1 < list.Count && t >= Enters(i + 1))
            next = (i + 1, S.EaseOut((t - Enters(i + 1)) / Transition * 1.0));
        var shift = (next?.P ?? 0) * size.Width;
        Body(list[i], w, new Frame(c, t - Enters(i), size, false), -shift);
        if (next is { } n)
            Body(list[n.J], w, new Frame(c, t - Enters(n.J), size, false), size.Width - shift);
        var progress = i + (next?.P ?? 0);
        Chrome(w, new Frame(c, t, size, false), list.Count, progress);
        c.Restore();
    }

    /// One slide, finished — the Save Card PNG is the summary drawn this way.
    public static void DrawStill(ICanvas c, Slide slide, Wrapped w, SizeD size)
    {
        var list = Slides(w);
        var f = new Frame(c, 99, size, true);
        c.Save();
        c.ClipRect(new RectD(0, 0, size.Width, size.Height));
        S.Fill(c, new RectD(0, 0, size.Width, size.Height), S.Paper);
        Body(slide, w, f, 0);
        var at = list.IndexOf(slide);
        Chrome(w, f, list.Count, at >= 0 ? at : list.Count - 1);
        c.Restore();
    }

    /// The header — what this is and the span it covers — with a thin line per
    /// slide under it, and the signature at the foot. They stay put while the
    /// slides move under them.
    private static void Chrome(Wrapped w, Frame f, int count, double progress)
    {
        var c = f.C;
        var top = 104 * f.U;
        var font = S.Font(30 * f.U, FontWeight.Semibold);
        S.Text(c, "AgentBar Wrapped", font, S.Ink, f.M, top, f.Inner);
        S.Text(c, w.SpanLine, font, S.Secondary, f.M, top, f.Inner, TextAlign.Right);
        var y = top + font.PointSize * 1.25 + 26 * f.U;
        var gap = 10 * f.U;
        var n = Math.Max(1, count);
        var segment = (f.Inner - gap * (n - 1)) / n;
        for (var k = 0; k < n; k++)
        {
            var x = f.M + k * (segment + gap);
            S.Fill(c, new RectD(x, y, segment, Math.Max(1, 3 * f.U)), S.Hairline);
            var fill = S.Clamp(progress + 1 - k);
            if (fill > 0) S.Fill(c, new RectD(x, y, segment * fill, Math.Max(1, 3 * f.U)), S.Ink);
        }
        S.Signature(c, f.H, f.U, f.M, f.Inner, false, 1);
    }

    /// "On this PC, since 14 Oct." or "On this PC, in 2026." — the arena slide's span,
    /// with the day named in the year's own zone.
    public static string ArenaSpan(Wrapped w) =>
        $"On this PC, {(w.Partial ? $"since {Wrapped.ShortDate(w.Since ?? w.Start, w.Zone)}" : $"in {w.Year}")}.";

    private static void Body(Slide slide, Wrapped w, Frame f, double dx)
    {
        if (!(dx > -f.W && dx < f.W)) return;
        var c = f.C;
        c.Save();
        c.Translate(dx, 0);
        switch (slide)
        {
            case Slide.Intro: Intro(w, f); break;
            case Slide.Approvals: Approvals(w, f); break;
            case Slide.HandsOff: HandsOff(w, f); break;
            case Slide.Agents: Agents(w, f); break;
            case Slide.Projects: Projects(w, f); break;
            case Slide.Persona: Persona(w, f); break;
            case Slide.Arena: Arena(w.Arena, f, ArenaSpan(w)); break;
            case Slide.Summary: Summary(w, f); break;
            case Slide.Empty: Empty(w, f); break;
            case Slide.Pending:
                S.Text(c, "Adding up the year…", S.Font(40 * f.U, FontWeight.Regular), S.Secondary, f.M, f.Top + 80 * f.U,
                       f.Inner);
                break;
        }
        c.Restore();
    }

    // MARK: - Pieces

    /// A slide's opening: a small line saying what it is, the one big number, and a
    /// sentence under it. Returns where the rest may start.
    private static double Opening(Frame f, string kicker, string big, string sub, string? widest = null,
                                  double maxSize = 200, double? top = null)
    {
        var c = f.C;
        var y = top ?? f.Top + 40 * f.U;
        var ka = f.A(0.05, 0.5);
        y += S.Text(c, kicker, S.Font(34 * f.U, FontWeight.Semibold), S.Secondary, f.M, y + f.Rise(ka, 20), f.Inner,
                    alpha: ka);
        y += 34 * f.U;
        var font = S.Fitting(c, widest ?? big, maxSize * f.U, f.Inner, FontWeight.Semibold, tracking: -35);
        var ba = f.A(0.12, 0.35);
        y += S.Text(c, big, font, S.Ink, f.M - 4 * f.U, y + f.Rise(ba, 30), f.W * 2, tracking: -35, lineHeight: 0.95,
                    alpha: ba);
        y += 22 * f.U;
        var sa = f.A(0.35);
        y += S.Text(c, sub, S.Font(38 * f.U, FontWeight.Regular), S.Secondary, f.M, y + f.Rise(sa, 16), f.Inner,
                    lineHeight: 1.25, alpha: sa);
        return y;
    }

    public sealed record Row(string Label, string Value, string Detail = "", string? Agent = null);

    /// Label and detail on the left, the value on the right, hairlines between.
    private static double Rows(Frame f, IReadOnlyList<Row> items, double y, double delay = 0.55)
    {
        var c = f.C;
        var rowH = 124 * f.U;
        var fit = Math.Max(0, (int)Math.Floor((f.Bottom - y) / rowH));
        var label = S.Font(34 * f.U, FontWeight.Regular);
        var value = S.Font(40 * f.U, FontWeight.Semibold);
        var detail = S.Font(26 * f.U, FontWeight.Regular);
        var end = y;
        for (var i = 0; i < Math.Min(fit, items.Count); i++)
        {
            var r = items[i];
            var a = f.A(delay + i * 0.08, 0.45);
            var ry = y + i * rowH;
            S.Fill(c, new RectD(f.M, ry, f.Inner, Math.Max(1, 2 * f.U)), Argb.WithAlpha(S.Hairline, a));
            var dy = f.Rise(a, 12);
            var x = f.M;
            if (r.Agent is { } id)
            {
                S.Pill(c, new RectD(x, ry + 34 * f.U + dy, 20 * f.U, 20 * f.U), Argb.WithAlpha(S.OnPaper(id), a), 4 * f.U);
                x += 36 * f.U;
            }
            var vw = S.Measure(c, r.Value, value).Width;
            S.Text(c, r.Value, value, S.Ink, f.W - f.M - vw - 2 * f.U, ry + 24 * f.U + dy, vw + 4 * f.U, alpha: a);
            var room = f.W - f.M - vw - 32 * f.U - x;
            S.Text(c, Clip(c, r.Label, label, room), label, S.Ink, x, ry + 24 * f.U + dy, room, alpha: a);
            if (r.Detail.Length > 0)
                S.Text(c, Clip(c, r.Detail, detail, f.W - f.M - x), detail, S.Tertiary, x, ry + 72 * f.U + dy,
                       f.W - f.M - x, alpha: a);
            end = ry + rowH;
        }
        return end;
    }

    /// `s` cut with an ellipsis until it fits in `width` on one line.
    public static string Clip(ICanvas c, string s, FontSpec font, double width)
    {
        if (!(S.Measure(c, s, font).Width > width)) return s;
        var elements = new List<string>();
        var e = StringInfo.GetTextElementEnumerator(s);
        while (e.MoveNext()) elements.Add(e.GetTextElement());
        while (elements.Count > 2 && S.Measure(c, string.Concat(elements) + "…", font).Width > width)
            elements.RemoveAt(elements.Count - 1);
        return string.Concat(elements).Trim(' ', '\t') + "…";
    }

    private static string Plural(int n, string word) => $"{S.Grouped(n)} {word}{(n == 1 ? "" : "s")}";

    private static string When(double t, TimeZoneInfo zone) => $"{DayWrap.Clock(t, zone)}, {WrapRenderer.DayName(t, zone)}";

    // MARK: - Slides

    private static void Intro(Wrapped w, Frame f)
    {
        var c = f.C;
        var p = f.P(0.12, 1.1);
        var timed = w.AgentSeconds > 0;
        var big = timed ? Wrapped.Hours(w.AgentSeconds * p) : S.Grouped(RecapTime.Round(w.Sessions * p));
        // Sized for the widest string the count passes through ("99h 59m" on its
        // way to "1,284h"), so it neither changes size nor runs off the edge.
        string? widest = null;
        if (timed)
        {
            var h = (int)(w.AgentSeconds / 3_600);
            var passing = w.AgentSeconds >= 100 * 3_600 ? "99h 59m" : h > 0 ? $"{h}h 59m" : "59m";
            var final = Wrapped.Hours(w.AgentSeconds);
            var mf = S.Font(100, FontWeight.Semibold);
            widest = S.Measure(c, passing, mf).Width > S.Measure(c, final, mf).Width ? passing : final;
        }
        var sub = timed ? $"of agent time across {Plural(w.Sessions, "session")}" : "sessions finished";
        sub += $", on {Plural(w.ActiveDays, "day")}.";
        var y = Opening(f, $"{w.Year}, with your agents", big, sub, widest);
        var items = new List<Row>();
        if (w.Partial && w.Since is { } since)
            items.Add(new Row($"Measured since {Wrapped.ShortDate(since, w.Zone)}", Plural(w.ActiveDays, "day"),
                              "AgentBar keeps a month of history; the year starts with its record"));
        if (w.BestDaySeconds > 0)
            items.Add(new Row("Busiest day", HistoryDigest.Duration(w.BestDaySeconds),
                              WrapRenderer.DayName(w.BestDay + 43_200, w.Zone)));
        if (w.Peak >= 2) items.Add(new Row("Most at once", $"{w.Peak} agents", When(w.PeakAt, w.Zone)));
        if (w.Prompts > 0) items.Add(new Row("Prompts you typed", S.Grouped(w.Prompts), "where the agent keeps them"));
        if (w.Failed > 0) items.Add(new Row("Sessions that failed", S.Grouped(w.Failed), $"of {S.Grouped(w.Sessions)}"));
        var end = Rows(f, items, y + 70 * f.U);
        Months(w, f, end + 90 * f.U);
    }

    /// The year as twelve flat columns, one a month, in ink. A month before the
    /// record began is drawn as a dotted footprint and left unlabelled by any
    /// number: there is nothing to say about it.
    private static void Months(Wrapped w, Frame f, double y)
    {
        var c = f.C;
        var chartH = Math.Min(300 * f.U, f.Bottom - y - 70 * f.U);
        var known = w.Months.Where(m => m.HasValue).Select(m => m!.Value).ToList();
        if (!(chartH > 120 * f.U) || known.Count == 0 || !(known.Max() > 0)) return;
        var peak = known.Max();
        var la = f.A(0.9, 0.5);
        S.Text(c, "Through the year", S.Font(28 * f.U, FontWeight.Semibold), S.Secondary, f.M, y, f.Inner, alpha: la);
        double top = y + 70 * f.U, bottom = top + chartH;
        var gap = 14 * f.U;
        var bw = (f.Inner - gap * 11) / 12;
        // Swift's `max(by:)`: the first of equal maxima.
        var best = 0;
        for (var i = 1; i < w.Months.Length; i++) if ((w.Months[best] ?? 0) < (w.Months[i] ?? 0)) best = i;
        S.Fill(c, new RectD(f.M, bottom, f.Inner, Math.Max(1, 2 * f.U)), Argb.WithAlpha(S.Hairline, la));
        const string letters = "JFMAMJJASOND";
        for (var i = 0; i < w.Months.Length; i++)
        {
            var x = f.M + i * (bw + gap);
            S.Text(c, letters[i].ToString(), S.Font(24 * f.U, i == best ? FontWeight.Semibold : FontWeight.Regular),
                   i == best ? S.Ink : S.Tertiary, x - 20 * f.U, bottom + 14 * f.U, bw + 40 * f.U, TextAlign.Center,
                   alpha: la);
            if (w.Months[i] is not { } v)
            {
                // No record: three small dots where the column would stand.
                for (var k = 0; k < 3; k++)
                    S.Circle(c, new PointD(x + bw / 2, bottom - (k + 1) * 16 * f.U), 2.5 * f.U,
                             Argb.WithAlpha(S.Tertiary, 0.6 * la));
                continue;
            }
            var g = S.EaseOut(f.A(0.95 + i * 0.04, 0.5));
            var h = v > 0 ? Math.Max(4 * f.U, chartH * (v / peak)) * g : 0;
            S.Fill(c, new RectD(x, bottom - h, bw, h), i == best ? S.Ink : S.Mix(S.Paper, S.Ink, 0.38));
        }
    }

    private static void Approvals(Wrapped w, Frame f)
    {
        var c = f.C;
        var p = f.P(0.12, 1.0);
        var yours = w.Answered > 0;
        var n = yours ? w.Answered : w.ByRules > 0 ? w.ByRules : w.AutoRefused;
        var sub = yours ? "requests you answered yourself."
            : w.ByRules > 0 ? "requests your rules answered for you." : "calls Claude Code's auto mode stopped.";
        var y = Opening(f, "Your approvals", S.Grouped(RecapTime.Round(n * p)), sub, S.Grouped(n));
        // Yes and no, as one flat bar: green for allowed, red for denied.
        var verdicts = w.Allowed + w.Denied;
        if (verdicts > 0)
        {
            var ba = f.A(0.45, 0.5);
            var grow = S.EaseOut(f.A(0.45, 0.9));
            y += 64 * f.U;
            var h = 22 * f.U;
            var allowW = f.Inner * ((double)w.Allowed / verdicts) * grow;
            var denyW = f.Inner * ((double)w.Denied / verdicts) * grow;
            S.Fill(c, new RectD(f.M, y, f.Inner, h), Argb.WithAlpha(S.Hairline, ba));
            S.Fill(c, new RectD(f.M, y, allowW, h), Argb.WithAlpha(S.Added, ba));
            S.Fill(c, new RectD(f.W - f.M - denyW, y, denyW, h), Argb.WithAlpha(S.Removed, ba));
            y += h + 18 * f.U;
            var lf = S.Font(30 * f.U, FontWeight.Regular);
            S.Text(c, $"Allowed {S.Grouped(w.Allowed)}", lf, S.Added, f.M, y, f.Inner, alpha: ba);
            S.Text(c, $"Denied {S.Grouped(w.Denied)}", lf, S.Removed, f.M, y, f.Inner, TextAlign.Right, alpha: ba);
            y += lf.PointSize * 1.3;
        }
        var items = new List<Row>();
        if (w.Waited >= 60)
            items.Add(new Row("Agents waited on you", HistoryDigest.Duration(w.Waited), "blocked until you answered, all told"));
        if (w.MedianWait is { } m) items.Add(new Row("Half your answers came within", S.ShortWait(m)));
        if (w.ByRules > 0 && yours)
            items.Add(new Row("Answered by your rules", S.Grouped(w.ByRules), "rules you wrote, every firing in the ledger"));
        if (w.AutoRefused > 0)
            items.Add(new Row("Stopped by auto mode", S.Grouped(w.AutoRefused), "Claude Code refused these itself"));
        Rows(f, items, y + 60 * f.U, 0.7);
    }

    private static void HandsOff(Wrapped w, Frame f)
    {
        var p = f.P(0.12, 1.1);
        double y;
        if (w.HandsOff >= 60)
            y = Opening(f, "Hands off", HistoryDigest.Duration(w.HandsOff * p),
                        $"the longest your agents worked with nothing from you — from {When(w.HandsOffAt, w.Zone)}.",
                        HistoryDigest.Duration(w.HandsOff));
        else if (w.Longest >= 60)
            y = Opening(f, "Hands off", HistoryDigest.Duration(w.Longest * p),
                        $"the longest single run, by {Agent.ById(w.LongestAgent).Name}.", HistoryDigest.Duration(w.Longest));
        else
            y = Opening(f, "Night shift", HistoryDigest.Duration(w.Night * p), "of agent time after 10 pm.",
                        HistoryDigest.Duration(w.Night));
        var items = new List<Row>();
        if (w.HandsOffOf > 0 && w.HandsOffAway >= 60)
        {
            var share = RecapTime.Round(w.HandsOffAway / w.HandsOffOf * 100);
            items.Add(new Row("Work with nothing from you", Wrapped.Hours(w.HandsOffAway),
                              $"{share} % of the busy time where your prompts are known"));
        }
        if (w.Night >= 60 && (w.HandsOff >= 60 || w.Longest >= 60))
            items.Add(new Row("Night shift", Wrapped.Hours(w.Night), "agent time between 10 pm and 5 am"));
        if (w.NightTogether >= 60)
            items.Add(new Row("Together at night", Wrapped.Hours(w.NightTogether), $"up to {w.NightPeak} agents at once"));
        if (w.Longest >= 60 && w.HandsOff >= 60)
            items.Add(new Row("Longest single run", HistoryDigest.Duration(w.Longest), Agent.ById(w.LongestAgent).Name,
                              w.LongestAgent));
        Rows(f, items, y + 70 * f.U);
    }

    private static void Agents(Wrapped w, Frame f)
    {
        var c = f.C;
        if (w.Agents.Count == 0) return;
        var top = w.Agents[0];
        var bySeconds = w.AgentSeconds > 0;
        var total = bySeconds ? w.AgentSeconds : Math.Max(1, w.Sessions);
        double Part(DayWrap.AgentShare a) => (bySeconds ? a.Seconds : a.Sessions) / total;
        var share = $"{RecapTime.Round(Part(top) * 100)} %";
        var y = Opening(f, "Agent split", top.Name,
                        bySeconds ? $"did {share} of the agent time — {Wrapped.Hours(top.Seconds)}." : $"ran {share} of the sessions.",
                        maxSize: 190);
        // One flat bar, a stretch per agent in its own colour, growing left to right.
        y += 64 * f.U;
        var grow = S.EaseOut(f.A(0.45, 1.0));
        var x = f.M;
        var h = 40 * f.U;
        S.Fill(c, new RectD(f.M, y, f.Inner, h), S.Hairline);
        foreach (var a in w.Agents)
        {
            var wd = f.Inner * Part(a) * grow;
            if (!(wd > 0.5)) continue;
            S.Fill(c, new RectD(x, y, wd, h), S.OnPaper(a.Id));
            x += wd;
        }
        y += h + 40 * f.U;
        var items = w.Agents.Take(6).Select(a =>
            new Row(a.Name, bySeconds ? Wrapped.Hours(a.Seconds) : Plural(a.Sessions, "session"),
                    $"{RecapTime.Round(Part(a) * 100)} % · {Plural(a.Sessions, "session")}", a.Id)).ToList();
        Rows(f, items, y, 0.7);
    }

    private static void Projects(Wrapped w, Frame f)
    {
        if (w.Projects.Count == 0) return;
        var first = w.Projects[0];
        var y = Opening(f, "Top projects", first.Name,
                        first.Seconds > 0 ? $"{Wrapped.Hours(first.Seconds)} of agent time, on {Plural(first.Sessions, "day")}."
                            : $"worked on {Plural(first.Sessions, "day")}.",
                        maxSize: 170);
        var items = w.Projects.Select((p, i) => (p, i)).Skip(1).Select(x =>
            new Row($"{x.i + 1}.  {x.p.Name}", x.p.Seconds > 0 ? Wrapped.Hours(x.p.Seconds) : "—",
                    Plural(x.p.Sessions, "day"))).ToList();
        Rows(f, items, y + 70 * f.U);
    }

    private static void Persona(Wrapped w, Frame f)
    {
        // Clawd first, at a size that is a character rather than a watermark, then
        // the title and what earned it — lower on the page than a number slide,
        // because there is less of it.
        var a = f.A(0.05, 0.6);
        var px = 14 * f.U;
        S.Clawd(f.C, S.ClawdPoses(ClawdScene.Think).FirstOrDefault() ?? "",
                new PointD(f.M, f.Top + 220 * f.U + f.Rise(a, 20)), px, a);
        _ = Opening(f, "This year you were", w.Persona.Title, w.Persona.Reason, maxSize: 150, top: f.Top + 480 * f.U);
    }

    /// The summary's cells, in order (at most eight are drawn): what the year comes to.
    public static List<(string Label, string Value)> SummaryCells(Wrapped w)
    {
        var cells = new List<(string, string)>
        {
            ("Agent time", w.AgentSeconds > 0 ? Wrapped.Hours(w.AgentSeconds) : "—"),
            ("Sessions", S.Grouped(w.Sessions)),
        };
        if (w.Answered > 0) { cells.Add(("You answered", S.Grouped(w.Answered))); cells.Add(("You said no", S.Grouped(w.Denied))); }
        else if (w.ByRules > 0) { cells.Add(("Rules answered", S.Grouped(w.ByRules))); cells.Add(("Days at work", S.Grouped(w.ActiveDays))); }
        if (w.HandsOff >= 60) cells.Add(("Longest hands-off", HistoryDigest.Duration(w.HandsOff)));
        else if (w.Longest >= 60) cells.Add(("Longest run", HistoryDigest.Duration(w.Longest)));
        if (w.Night >= 60) cells.Add(("Night shift", Wrapped.Hours(w.Night)));
        if (w.Agents.Count > 0) cells.Add(("Top agent", w.Agents[0].Name));
        if (w.Projects.Count > 0) cells.Add(("Top project", w.Projects[0].Name));
        if (cells.Count % 2 == 1) cells.Add(("Days at work", S.Grouped(w.ActiveDays)));
        return cells;
    }

    private static void Summary(Wrapped w, Frame f)
    {
        var c = f.C;
        var y = f.Top + 40 * f.U;
        var ka = f.A(0.05, 0.5);
        y += S.Text(c, $"{w.Year} in AgentBar", S.Font(34 * f.U, FontWeight.Semibold), S.Secondary, f.M, y, f.Inner, alpha: ka);
        y += 50 * f.U;
        var cells = SummaryCells(w);
        var colW = (f.Inner - 40 * f.U) / 2;
        var cellH = 205 * f.U;
        for (var i = 0; i < Math.Min(8, cells.Count); i++)
        {
            var cell = cells[i];
            var a = f.A(0.15 + i * 0.07, 0.45);
            int col = i % 2, row = i / 2;
            var x = f.M + col * (colW + 40 * f.U);
            var cy = y + row * cellH + f.Rise(a, 14);
            if (col == 0)
                S.Fill(c, new RectD(f.M, y + row * cellH, f.Inner, Math.Max(1, 2 * f.U)), Argb.WithAlpha(S.Hairline, a));
            S.Text(c, cell.Label, S.Font(30 * f.U, FontWeight.Regular), S.Secondary, x, cy + 30 * f.U, colW, alpha: a);
            var vf = S.Fitting(c, cell.Value, 84 * f.U, colW, FontWeight.Semibold, tracking: -25);
            S.Text(c, cell.Value, vf, S.Ink, x, cy + 80 * f.U, colW * 2, tracking: -25, alpha: a);
        }
        y += (Math.Min(8, cells.Count) + 1) / 2 * cellH;
        S.Fill(c, new RectD(f.M, y, f.Inner, Math.Max(1, 2 * f.U)), Argb.WithAlpha(S.Hairline, f.A(0.6)));
        var pa = f.A(0.75, 0.5);
        var line = new[]
        {
            new TextRun($"You were {w.Persona.Title}. ", S.Font(38 * f.U, FontWeight.Semibold), Argb.WithAlpha(S.Ink, pa)),
            new TextRun(w.Persona.Reason, S.Font(38 * f.U, FontWeight.Regular), Argb.WithAlpha(S.Secondary, pa)),
        };
        S.Rich(c, line, f.M, y + 40 * f.U + f.Rise(pa, 12), f.Inner, 1.25);
    }

    private static void Empty(Wrapped w, Frame f) =>
        _ = Opening(f, $"{w.Year}, with your agents", "A quiet year.",
                    "Nothing has finished since AgentBar's record began. Come back when your agents have worked.",
                    maxSize: 140);

    // MARK: - Agent Arena

    /// The arena: each ranked agent's four numbers in a block, then the ones with
    /// too little to compare, by name. Ordered by turns finished, and nothing else.
    public static void Arena(AgentArena arena, Frame f, string span)
    {
        var c = f.C;
        var y = f.Top + 40 * f.U;
        var ka = f.A(0.05, 0.5);
        y += S.Text(c, "Agent Arena", S.Font(34 * f.U, FontWeight.Semibold), S.Secondary, f.M, y + f.Rise(ka, 20), f.Inner,
                    alpha: ka);
        y += 26 * f.U;
        var sa = f.A(0.2);
        y += S.Text(c, $"{span} Ordered by turns finished; an agent with fewer than {AgentArena.MinTurns} "
                       + "turns is listed, not ranked.",
                    S.Font(32 * f.U, FontWeight.Regular), S.Secondary, f.M, y + f.Rise(sa, 14), f.Inner,
                    lineHeight: 1.25, alpha: sa);
        y += 50 * f.U;
        var blockH = 236 * f.U;
        var room = Math.Max(0, (int)Math.Floor((f.Bottom - 90 * f.U - y) / blockH));
        if (arena.Ranked.Count == 0)
        {
            S.Text(c, "Not enough data yet.", S.Font(64 * f.U, FontWeight.Semibold), S.Ink, f.M, y + 20 * f.U, f.Inner,
                   alpha: f.A(0.35));
            y += 120 * f.U;
        }
        var shown = Math.Min(room, 5);
        for (var i = 0; i < Math.Min(shown, arena.Ranked.Count); i++)
        {
            var e = arena.Ranked[i];
            var a = f.A(0.35 + i * 0.1, 0.5);
            var by = y + f.Rise(a, 14);
            S.Fill(c, new RectD(f.M, y, f.Inner, Math.Max(1, 2 * f.U)), Argb.WithAlpha(S.Hairline, a));
            // The agent: its mark, its name, its turns.
            var nameFont = S.Font(46 * f.U, FontWeight.Semibold);
            var x = f.M;
            var side = 46 * f.U;
            var key = S.MarkKey(e.Id);
            if (e.Id == "claude")
            {
                var px = side / 12;
                S.Clawd(c, S.ClawdPoses(ClawdScene.Think).FirstOrDefault() ?? "", new PointD(x, by + 30 * f.U + 2 * px), px, a);
                x += 22 * px + 18 * f.U;
            }
            else if (key is not null && c.ImageAspect(key) is { } ratio && ratio <= 1.3)
            {
                var mw = side * ratio;
                S.Image(c, key, new RectD(x, by + 32 * f.U + (side - mw / ratio) / 2, mw, mw / ratio), a);
                x += mw + 18 * f.U;
            }
            else
            {
                // A mark drawn as a wide scene (an animation's strip) reads as noise
                // at this size: the agent's colour instead.
                S.Pill(c, new RectD(x + 6 * f.U, by + 42 * f.U, 30 * f.U, 30 * f.U), Argb.WithAlpha(S.OnPaper(e.Id), a),
                       5 * f.U);
                x += 54 * f.U;
            }
            S.Text(c, e.Name, nameFont, S.Ink, x, by + 26 * f.U, f.Inner * 0.6, alpha: a);
            S.Text(c, Plural(e.Turns, "turn"), S.Font(32 * f.U, FontWeight.Regular), S.Secondary, f.M, by + 36 * f.U,
                   f.Inner, TextAlign.Right, alpha: a);
            // The four numbers, in four columns.
            var cols = ArenaColumns(e);
            var cw = f.Inner / 4;
            for (var k = 0; k < cols.Count; k++)
            {
                var cx = f.M + k * cw;
                S.Text(c, cols[k].Label, S.Font(24 * f.U, FontWeight.Regular), S.Tertiary, cx, by + 112 * f.U,
                       cw - 12 * f.U, alpha: a);
                var vf = S.Fitting(c, cols[k].Value, 42 * f.U, cw - 16 * f.U, FontWeight.Semibold, tracking: -10);
                S.Text(c, cols[k].Value, vf, S.Ink, cx, by + 148 * f.U, cw, tracking: -10, alpha: a);
            }
            y += blockH;
        }
        var rest = arena.Unranked.Concat(arena.Ranked.Skip(shown)).ToList();
        if (rest.Count > 0)
        {
            var a = f.A(0.9, 0.5);
            S.Fill(c, new RectD(f.M, y, f.Inner, Math.Max(1, 2 * f.U)), Argb.WithAlpha(S.Hairline, a));
            var lead = arena.Unranked.Count == 0 ? "Also here: " : "Not enough data: ";
            S.Text(c, lead + AgentArena.NotEnough(rest.Take(6)), S.Font(28 * f.U, FontWeight.Regular), S.Tertiary,
                   f.M, y + 26 * f.U, f.Inner, lineHeight: 1.3, alpha: a);
        }
    }

    /// One ranked agent's four numbers, as the arena prints them.
    public static List<(string Label, string Value)> ArenaColumns(AgentArena.Entry e) => new()
    {
        ("Median turn", e.MedianTurn is { } m ? AgentArena.TurnLength(m) : "—"),
        ("Waited on you", e.WaitedShare is { } w ? AgentArena.Percent(w) : "—"),
        ("Ended in error", $"{e.Errors} of {S.Grouped(e.Sessions)}"),
        ("Cost / work hour", e.CostPerHour is { } c ? AgentArena.Dollars(c) : "—"),
    };

    /// The arena as a card of its own: the header names the span, the signature
    /// sits at the foot — the PNG "Save Agent Arena…" writes.
    public static void DrawArenaCard(ICanvas c, AgentArena a, string title, string span, SizeD size)
    {
        var f = new Frame(c, 99, size, true);
        c.Save();
        c.ClipRect(new RectD(0, 0, size.Width, size.Height));
        S.Fill(c, new RectD(0, 0, size.Width, size.Height), S.Paper);
        var top = 104 * f.U;
        var font = S.Font(30 * f.U, FontWeight.Semibold);
        S.Text(c, "AgentBar", font, S.Ink, f.M, top, f.Inner);
        S.Text(c, title, font, S.Secondary, f.M, top, f.Inner, TextAlign.Right);
        S.Fill(c, new RectD(f.M, top + font.PointSize * 1.25 + 26 * f.U, f.Inner, Math.Max(1, 2 * f.U)), S.Hairline);
        Arena(a, f, span);
        S.Signature(c, f.H, f.U, f.M, f.Inner, false, 1);
        c.Restore();
    }

    /// What a screen reader reads for the sequence.
    public static string Spoken(Wrapped w)
    {
        if (w.Pending) return "AgentBar Wrapped. Adding up the year.";
        if (w.IsEmpty) return $"AgentBar Wrapped, {w.SpanLine}. Nothing has finished yet.";
        var parts = new List<string> { $"AgentBar Wrapped, {w.SpanLine}." };
        if (w.AgentSeconds > 0) parts.Add($"{Wrapped.Hours(w.AgentSeconds)} of agent time across {w.Sessions} sessions.");
        if (w.Answered > 0) parts.Add($"You answered {w.Answered} requests: {w.Allowed} allowed, {w.Denied} denied.");
        if (w.Agents.Count > 0) parts.Add($"Top agent {w.Agents[0].Name}.");
        parts.Add($"You were {w.Persona.Title}. {w.Persona.Reason}");
        parts.AddRange(w.Arena.Ranked.Select(AgentArena.Spoken));
        return string.Join(" ", parts);
    }
}
