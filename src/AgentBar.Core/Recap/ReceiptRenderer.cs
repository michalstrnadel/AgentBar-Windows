using System.Globalization;
using AgentBar.Core.Mascot;
using AgentBar.Core.Text;
using S = AgentBar.Core.Recap.WrapStyle;

namespace AgentBar.Core.Recap;

/// The Trust Receipt: Your Day as a till slip — what the agents did, what was
/// decided about it and by whom, and what was stopped.
///
/// A section of Your Day, never a thing of its own: it is drawn from the same
/// `DayWrap` the card is, leaves only through the Share menu (**Save Receipt…**,
/// **Copy Receipt**), and goes out share-safe unless Include Project Names is on —
/// the command that was stopped and the file two agents crossed on are names too.
///
/// A thermal printer's shape: 576 px wide (80 mm at 203 dpi), as tall as it has
/// lines, monospaced, dashed rules between the sections and a TOTAL line, on the
/// card's own paper and ink. Every line is measured or absent, as on the card.
/// Deterministic: the same recap draws the same pixels. The bitmap is the WPF side's
/// (`RecapBitmap.Render(PixelSize…, c => Draw(c, wrap))`).
public static class ReceiptRenderer
{
    public const double Width = 576;

    public enum LineKind
    {
        /// Large and centred: the heading.
        Title,
        /// Centred, in the body size.
        Center,
        /// A label on the left, a figure on the right.
        Pair,
        /// The same, indented and quieter: the parts of the line above.
        Item,
        /// Words that wrap at the column, indented.
        Note,
        /// A dashed rule between sections.
        Rule,
        /// The double-ruled TOTAL.
        Total,
        Gap,
        /// Clawd, small, in his own pixels.
        Clawd,
    }

    /// One line of the slip. `A` is its text (or label), `B` its figure.
    public sealed record Line(LineKind Kind, string A = "", string B = "")
    {
        public static Line Title(string s) => new(LineKind.Title, s);
        public static Line Center(string s) => new(LineKind.Center, s);
        public static Line Pair(string l, string v) => new(LineKind.Pair, l, v);
        public static Line Item(string l, string v) => new(LineKind.Item, l, v);
        public static Line Note(string s) => new(LineKind.Note, s);
        public static Line Total(string l, string v) => new(LineKind.Total, l, v);
        public static readonly Line Rule = new(LineKind.Rule);
        public static readonly Line Gap = new(LineKind.Gap);
        public static readonly Line Clawd = new(LineKind.Clawd);

        /// The line's words, as a test or a screen reader would read them.
        public string Text => Kind switch
        {
            LineKind.Title or LineKind.Center or LineKind.Note => A,
            LineKind.Pair or LineKind.Item or LineKind.Total => A + " " + B,
            _ => "",
        };
    }

    // MARK: - What it says

    /// The receipt's lines for a recap. Pure: the test reads these, not pixels.
    public static List<Line> Lines(DayWrap w)
    {
        var out_ = new List<Line>
        {
            Line.Title("AGENTBAR"), Line.Center("TRUST RECEIPT"), Line.Gap,
            Line.Center(DateLine(w)), Line.Center(w.Range.Title().ToUpperInvariant()), Line.Rule,
        };
        if (w.Pending) { out_.AddRange(new[] { Line.Center("Still adding up."), Line.Rule, Line.Clawd }); return out_; }
        if (w.IsEmpty)
        {
            out_.AddRange(new[] { Line.Center($"Nothing finished {w.Range.Phrase()}."), Line.Rule, Line.Clawd });
            return out_;
        }

        // What the agents did.
        out_.Add(Line.Pair("SESSIONS", S.Grouped(w.Sessions)));
        if (w.Timed > 0) out_.Add(Line.Pair("AGENT TIME", HistoryDigest.Duration(w.AgentSeconds)));
        if (w.Projects.Count > 0) out_.Add(Line.Pair("TOP PROJECT", w.Projects[0].Name));
        var r = w.Receipt;
        if (r.ToolCalls > 0)
        {
            out_.Add(Line.Pair("TOOL CALLS", S.Grouped(r.ToolCalls)));
            var shown = r.Tools.Take(4).ToList();
            foreach (var t in shown) out_.Add(Line.Item(ToolName(t.Name), S.Grouped(t.Count)));
            var rest = r.Tools.Skip(shown.Count).ToList();
            if (rest.Count > 0)
                out_.Add(Line.Item($"{rest.Count} other tool{(rest.Count == 1 ? "" : "s")}", S.Grouped(rest.Sum(x => x.Count))));
            if (r.ToolsMeasured < w.Sessions)
                out_.Add(Line.Note($"counted in {r.ToolsMeasured} of {w.Sessions} sessions"));
        }
        if (w.ChangeMeasured > 0 && w.LinesAdded + w.LinesRemoved > 0)
            out_.Add(Line.Pair("LINES", $"+{S.Grouped(w.LinesAdded)} −{S.Grouped(w.LinesRemoved)}"));

        // What was decided, and by whom. Nobody asked you about the last one.
        var decided = w.Waits.Answered + w.Waits.ByRules;
        var stopped = w.Waits.AutoRefused.Count + r.ClaudeStopped;
        if (decided + stopped > 0)
        {
            out_.Add(Line.Rule);
            out_.Add(Line.Pair("DECISIONS", S.Grouped(decided + stopped)));
            if (r.Approvals > 0) out_.Add(Line.Item("approved by you", S.Grouped(r.Approvals)));
            if (r.Denials > 0) out_.Add(Line.Item("denied by you", S.Grouped(r.Denials)));
            var other = w.Waits.Answered - r.Approvals - r.Denials;
            if (other > 0) out_.Add(Line.Item("other answers", S.Grouped(other)));
            if (w.Waits.ByRules > 0) out_.Add(Line.Item("by your rules", S.Grouped(w.Waits.ByRules)));
            if (w.Waits.AutoRefused.Count > 0) out_.Add(Line.Item("stopped by auto mode", S.Grouped(w.Waits.AutoRefused.Count)));
            if (r.ClaudeStopped > 0) out_.Add(Line.Item("stopped by Claude Code", S.Grouped(r.ClaudeStopped)));
            if (w.Waits.Waited >= 60) out_.Add(Line.Item("agents waited on you", HistoryDigest.Duration(w.Waits.Waited)));
        }

        // The stopped command that reached furthest — a lower bound when the
        // ledger kept only its start.
        if (r.Riskiest is { } k)
        {
            out_.Add(Line.Rule);
            out_.Add(Line.Pair("RISKIEST STOPPED",
                k.Severity == ReachSeverity.High ? "HIGH" : k.Severity == ReachSeverity.Medium ? "MEDIUM" : "LOW"));
            out_.Add(Line.Note(k.Command.Length == 0 ? "(command not shown)" : "$ " + k.Command + (k.Cut ? "…" : "")));
            out_.Add(Line.Note((k.Cut ? "reaches at least: " : "reaches: ") + string.Join(", ", k.Reaches)));
            out_.Add(Line.Note($"stopped by {k.By}"));
        }

        if (w.Crossings.Count > 0)
        {
            out_.Add(Line.Rule);
            out_.Add(Line.Pair("CROSSED PATHS", S.Grouped(w.Crossings.Count)));
            out_.Add(Line.Note(w.Crossings[^1].Sentence()));
        }

        if (r.CostMeasured > 0)
        {
            out_.Add(Line.Rule);
            out_.Add(Line.Pair("COST, API PRICES", "$" + r.Cost.ToString("0.00", CultureInfo.InvariantCulture)));
            if (r.CostMeasured < w.Sessions) out_.Add(Line.Note($"measured on {r.CostMeasured} of {w.Sessions} sessions"));
        }

        // The record those decisions came from, and whether it still says what it
        // said: the chain head as of the period's end, quoted so anybody holding
        // the file can check the two match (`LedgerVerify`).
        if (w.Ledger is { } l && l.Status != LedgerStatus.Empty)
        {
            out_.Add(Line.Rule);
            out_.Add(Line.Pair("RECORD", l.Status == LedgerStatus.Intact ? "INTACT" : l.Status == LedgerStatus.Partial ? "PARTIAL" : "BROKEN"));
            out_.Add(Line.Item("chain head", l.Head));
            if (l.Rows > 0) out_.Add(Line.Item("sealed", $"{S.Grouped(l.Sealed)} of {S.Grouped(l.Rows)}"));
            if (l.BrokenAt is { } b) out_.Add(Line.Note(b > 0 ? $"broken at line {b}" : "cut short or replaced"));
            out_.Add(Line.Note("check: agentbar ledger verify"));
        }

        out_.Add(Line.Total("TOTAL DECISIONS", S.Grouped(decided + stopped)));
        out_.Add(Line.Clawd);
        out_.Add(Line.Center("THANK YOU FOR WATCHING"));
        out_.Add(Line.Center("AgentBar · free and open source"));
        out_.Add(Line.Center(S.HomeUrl));
        return out_;
    }

    /// A tool as a person would say it: an MCP tool by its server and name
    /// (`mcp__github__create_issue` → "github · create_issue").
    public static string ToolName(string raw)
    {
        var parts = raw.Split("__");
        if (parts.Length < 3 || parts[0] != "mcp") return raw;
        var server = parts[1];
        var tool = string.Join("__", parts.Skip(2));
        return server == tool ? $"{server} (MCP)" : $"{server} · {tool}";
    }

    private static string DateLine(DayWrap w)
    {
        if (w.Range == WrapRange.Today) return RecapTime.Format(w.Start, "ddd d MMM yyyy", w.Zone).ToUpperInvariant();
        return (RecapTime.Format(w.Start, "d MMM", w.Zone) + " – " + RecapTime.Format(w.End, "d MMM yyyy", w.Zone))
            .ToUpperInvariant();
    }

    // MARK: - Drawing

    private const double Margin = 36;
    private static readonly FontSpec Body = S.Mono(20);
    private static readonly FontSpec Bold = S.Mono(20, FontWeight.Semibold);
    private static readonly FontSpec Heading = S.Mono(34, FontWeight.Bold);
    private const double LineHeight = 30;
    /// One character of the body face: SF Mono's advance at 20 pt (0.6 em, a hair over
    /// 12). Fixed rather than measured, so the slip breaks its lines where the Mac's
    /// does and its height is known before anything is drawn; Consolas (0.55 em) only
    /// leaves a little more room at the right.
    private const double CharWidth = 12;
    /// Columns of body text across the slip: what the Mac measures, 504 / 12.002.
    public const int Columns = 41;

    /// How tall the slip is for these lines.
    public static double Height(IReadOnlyList<Line> lines) => Layout(null, lines);

    /// The slip's bitmap size at `scale` (2 for a high-DPI screen or a film).
    public static (int Width, int Height) PixelSize(IReadOnlyList<Line> lines, double scale = 1) =>
        ((int)(Width * scale), (int)(Height(lines) * scale));

    /// The slip, on its paper, at 1 unit per pixel (scale the canvas for more).
    public static void Draw(ICanvas c, DayWrap w) => Draw(c, Lines(w));

    public static void Draw(ICanvas c, IReadOnlyList<Line> lines)
    {
        S.Fill(c, new RectD(0, 0, Width, Height(lines)), S.Paper);
        Layout(c, lines);
    }

    /// Walks the lines, drawing them when `c` is given; returns the height used.
    private static double Layout(ICanvas? c, IReadOnlyList<Line> lines)
    {
        double y = 44;
        var right = Width - Margin;
        void Put(string s, FontSpec font, uint color, double x, TextAlign align = TextAlign.Left, double w = Width - 2 * Margin)
        {
            if (c is not null) S.Text(c, s, font, color, x, y, w, align);
        }
        // A label and a figure on one line: the label gives way when both do not fit.
        void Pair(string label, string value, double indent, FontSpec font, uint color)
        {
            var room = Columns - (int)(indent / CharWidth) - Chars.Count(value) - 1;
            var l = Chars.Count(label) > room ? Chars.Prefix(label, Math.Max(1, room - 1)) + "…" : label;
            Put(l, font, color, Margin + indent);
            Put(value, font, color, Margin, TextAlign.Right);
            y += LineHeight;
        }
        void Dashes(double at)
        {
            c?.StrokePolyline(new[] { new PointD(Margin, at), new PointD(right, at) }, Argb.WithAlpha(S.Ink, 0.55), 2,
                              new double[] { 8, 6 });
        }
        foreach (var line in lines)
        {
            switch (line.Kind)
            {
                case LineKind.Title:
                    Put(line.A, Heading, S.Ink, Margin, TextAlign.Center);
                    y += 48;
                    break;
                case LineKind.Center:
                    Put(line.A, Body, S.Ink, Margin, TextAlign.Center);
                    y += LineHeight;
                    break;
                case LineKind.Pair:
                    Pair(line.A, line.B, 0, Bold, S.Ink);
                    break;
                case LineKind.Item:
                    Pair(line.A, line.B, 24, Body, S.Secondary);
                    break;
                case LineKind.Note:
                    foreach (var part in Wrap(line.A, Columns - 2))
                    {
                        Put(part, Body, S.Secondary, Margin + 24);
                        y += LineHeight;
                    }
                    break;
                case LineKind.Rule:
                    y += 10;
                    Dashes(y);
                    y += 22;
                    break;
                case LineKind.Total:
                    y += 12;
                    if (c is not null)
                    {
                        S.Fill(c, new RectD(Margin, y, right - Margin, 2), S.Ink);
                        S.Fill(c, new RectD(Margin, y + 6, right - Margin, 2), S.Ink);
                    }
                    y += 20;
                    Put(line.A, Bold, S.Ink, Margin);
                    Put(line.B, Bold, S.Ink, Margin, TextAlign.Right);
                    y += LineHeight + 6;
                    if (c is not null)
                    {
                        S.Fill(c, new RectD(Margin, y, right - Margin, 2), S.Ink);
                        S.Fill(c, new RectD(Margin, y + 6, right - Margin, 2), S.Ink);
                    }
                    y += 22;
                    break;
                case LineKind.Gap:
                    y += 10;
                    break;
                case LineKind.Clawd:
                    var pose = S.ClawdPoses(ClawdScene.Think).FirstOrDefault() ?? "";
                    var rows = pose.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
                    const double px = 4;
                    y += 18;
                    if (c is not null) S.Clawd(c, pose, new PointD((Width - 22 * px) / 2, y), px);
                    y += rows * px + 18;
                    break;
            }
        }
        return Math.Ceiling(y + 36);
    }

    /// `s` cut into lines of at most `cols` characters, at spaces where it can be.
    public static List<string> Wrap(string s, int cols)
    {
        if (cols <= 4) return new List<string> { s };
        var out_ = new List<string>();
        var rest = Elements(s);
        while (rest.Count > cols)
        {
            var cut = cols;
            for (var i = cols - 1; i >= 0; i--) if (rest[i] == " ") { cut = i; break; }
            // A word that ends exactly at the column needs no earlier cut.
            var n = rest[cols] == " " ? cols : cut > cols / 3 ? cut : cols;
            out_.Add(string.Concat(rest.Take(n)));
            rest = rest.Skip(n).SkipWhile(e => e == " ").ToList();
        }
        if (rest.Count > 0 || out_.Count == 0) out_.Add(string.Concat(rest));
        return out_;
    }

    private static List<string> Elements(string s)
    {
        var list = new List<string>();
        var e = StringInfo.GetTextElementEnumerator(s);
        while (e.MoveNext()) list.Add(e.GetTextElement());
        return list;
    }
}
