namespace AgentBar.Core.Usage;

/// The pure half of `UsageMeterView`: what each provider has left, as rows, and where
/// each piece of the island's single line lands. The WPF menu block and the island's
/// footer draw from this and from nothing else, so what is measured and what is drawn
/// cannot disagree.
///
/// The question the block answers is *how much have I spent and how much is left* —
/// who, which window, a bar, and what remains. Since 1.44 also *will it last*:
/// when `UsagePace` says a window runs out before it resets, a line under it says
/// when. No history and no per-model breakdown; those are other questions.
///
/// It lives in the **menu** (`Style.Menu`) and, folded onto one line, in the
/// island's footer (`Style.IslandFooter`) — the meter instead of the sentence, at the
/// same height, because the island's height is the thing that got pushed back on the
/// last time something new wanted to live down there.
public static class UsageMeterRows
{
    public enum Style { Menu, IslandFooter }

    /// One line of the block. A window row carries a meter; a plain row is a
    /// provider that publishes no ceiling and gets a number instead — which is
    /// the honest shape, not a lesser one.
    public sealed record Row(
        /// "" on a provider's second window: said once.
        string Provider,
        /// "5h" / "weekly" / "" for a plain row.
        string Window,
        /// Null = no meter.
        double? Used,
        string Trailing,
        /// This row is a sentence, not a value: a note under a provider, or a
        /// provider whose whole truth is a phrase because it publishes no
        /// ceiling. It starts at the margin and takes the width, because held in
        /// the numbers column it both reads as a number it isn't and runs out of
        /// room to be read at all — "~654k tok this 5h block · resets 12:00"
        /// arrived as "~654k tok this 5h block…", losing the half that answers
        /// the question.
        bool Spans = false,
        /// Drawn in amber: a window about to run out.
        bool Warn = false);

    // MARK: - The menu's geometry (device-independent pixels, as on macOS)

    public const double RowHeight = 17;
    public const double VPad = 3;
    public const double MeterWidth = 70;
    public const double MeterHeight = 4;
    public const double WindowWidth = 46;
    /// Lines the block up with the menu's own text.
    public const double Leading = 22;
    public const double TrailingPad = 14;
    public const double MenuWidth = 320;
    public const double CompactMeter = 34;
    public const double CompactGap = 14;

    /// Flattens the readings into rows. A provider's name is said once, on its
    /// first window, so two windows read as one thing with two parts rather than
    /// as two providers with similar names.
    public static List<Row> Rows(IEnumerable<UsageCenter.Reading> readings, UsagePace? pace = null,
                                 DateTimeOffset? now = null, TimeZoneInfo? zone = null)
    {
        pace ??= UsagePace.Shared;
        var t = now ?? DateTimeOffset.UtcNow;
        var outp = new List<Row>();
        foreach (var r in readings)
        {
            if (r.Windows.Count == 0)
            {
                outp.Add(new Row(r.Provider, "", null, r.Text, Spans: true));
            }
            else
            {
                for (var i = 0; i < r.Windows.Count; i++)
                {
                    var w = r.Windows[i];
                    // A window past its reset gets no meter. Nobody has written a
                    // number since it rolled over: a full bar would be the last
                    // window's news, and an empty one a zero nobody measured.
                    var expired = w.Expired(t);
                    outp.Add(new Row(i == 0 ? r.Provider : "", w.Name, expired ? null : w.UsedPercent,
                                     UsageCenter.Short(w, t, zone)));
                    if (!expired && pace.ForecastFor(r.Provider, w, t.ToUnixTimeMilliseconds() / 1000.0) is { } f)
                        outp.Add(new Row("", "", null, UsagePace.Sentence(f, t, zone), Spans: true, Warn: true));
                }
            }
            // After either branch on purpose: a provider with no windows is the one
            // most likely to have something to explain, and an early return once
            // swallowed exactly that note.
            if (r.Note is { } note) outp.Add(new Row("", "", null, note, Spans: true));
        }
        return outp;
    }

    /// The island's line has room for one window per provider, and it is the one
    /// about to run out — the same choice the sentence made. Everything else stays
    /// in the ⋯ menu, which is where detail belongs.
    public static List<Row> CompactRows(IEnumerable<UsageCenter.Reading> readings, UsagePace? pace = null,
                                        DateTimeOffset? now = null, TimeZoneInfo? zone = null)
    {
        pace ??= UsagePace.Shared;
        var t = now ?? DateTimeOffset.UtcNow;
        var outp = new List<Row>();
        foreach (var r in readings)
        {
            var w = r.Windows.FirstOrDefault(x => !x.Expired(t)) ?? r.Windows.FirstOrDefault();
            if (w is null)
            {
                if (r.Text.Length == 0) continue;
                // A provider with no meter and a reason for it says the reason
                // here too. The island is meant for numbers, and a missing bar
                // with no explanation is not a number — it is an app that looks
                // broken, which is exactly how it was read.
                var why = r.Note is { } n ? " · " + n : "";
                outp.Add(new Row(r.Provider, "", null, r.Text + why));
                continue;
            }
            if (w.Expired(t))
            {
                outp.Add(new Row(r.Provider, "", null, "window reset"));
                continue;
            }
            // "3%" beside a bar that is almost entirely full reads as a
            // contradiction at a glance — the bar says what is gone, the number
            // says what is left. One word settles it.
            var left = ((long)Math.Round(w.RemainingPercent, MidpointRounding.AwayFromZero))
                .ToString(System.Globalization.CultureInfo.InvariantCulture) + "% left";
            // The pace, only when it ends before the reset — and amber only when
            // that is within the half hour.
            if (pace.ForecastFor(r.Provider, w, t.ToUnixTimeMilliseconds() / 1000.0) is { } f)
            {
                outp.Add(new Row(r.Provider, "", w.UsedPercent, left + " · " + UsagePace.Short(f, t, zone),
                                 Warn: UsagePace.Urgent(f, t)));
                continue;
            }
            outp.Add(new Row(r.Provider, "", w.UsedPercent, left));
        }
        return outp;
    }

    /// The hover text. `tooltipReadings` is what the hover says when the island is
    /// showing a shortlist: the line holds what is running, and the tooltip still
    /// holds everything, so nothing disappears without a way back to it. On the island
    /// the whole line is one tooltip: the full sentence for every provider, including
    /// the window the line had no room for.
    public static string Tooltip(IEnumerable<UsageCenter.Reading> described, Style style) =>
        style == Style.Menu
            ? string.Join("\n\n", described.Where(r => r.Detail is not null).Select(r => r.Provider + "\n" + r.Detail))
            : string.Join("\n", described.Select(r =>
                string.Join("\n", new[] { r.Provider + " " + r.Text }.Concat(r.Detail is { } d ? new[] { d } : Array.Empty<string>()))));

    /// The menu block's columns. The label column is as wide as the widest name and
    /// no wider — a fixed one would leave a gap on a machine running only Codex. A
    /// column exists when some row uses it, and then it is held open for every row —
    /// so each sentence begins in the same place and a missing meter reads as missing
    /// rather than as a shorter line. A block with no meters at all (only Copilot,
    /// say) keeps neither column and sits flush.
    public readonly record struct Columns(double Provider, double Window, double Meter);

    public static Columns MenuColumns(IReadOnlyList<Row> rows, Func<string, double> nameWidth)
    {
        var widths = rows.Where(r => r.Provider.Length > 0).Select(r => nameWidth(r.Provider)).ToList();
        var provider = widths.Count == 0 ? 0 : widths.Max() + 10;
        return new Columns(provider,
                           rows.Any(r => r.Window.Length > 0) ? WindowWidth : 0,
                           rows.Any(r => r.Used is not null) ? MeterWidth + 10 : 0);
    }

    /// The block's height for `style`.
    public static double Height(int rowCount, Style style) =>
        style == Style.Menu ? rowCount * RowHeight + VPad * 2 : RowHeight;

    /// Colour only where it means something. A meter that is orange at every
    /// value has told you nothing; one that turns amber at four fifths and red at
    /// nineteen twentieths is saying the only thing a colour can usefully say here.
    public enum MeterFill { Ink, Amber, Red }

    public static MeterFill FillFor(double used) => used >= 95 ? MeterFill.Red : used >= 80 ? MeterFill.Amber : MeterFill.Ink;

    /// How much of a meter `width` wide and `height` tall is filled: never thinner
    /// than the cap it is drawn with, so 1 % looks like a sliver rather than nothing;
    /// zero when nothing is used or there is no room.
    public static double FillWidth(double used, double width, double height)
    {
        if (width <= 0) return 0;
        var fraction = Math.Min(Math.Max(used, 0), 100) / 100;
        if (fraction <= 0) return 0;
        return Math.Min(width, Math.Max(height, width * fraction));
    }

    // MARK: - The island's single line

    public enum PieceKind { Name, Meter, Trailing, Warning }

    /// One piece of the island's line: a provider's name, its bar, or its number
    /// (`Warning`: a trailing number about to run out, drawn in amber).
    public sealed record Piece(PieceKind Kind, string Text = "", double Used = 0)
    {
        public static Piece Name(string text) => new(PieceKind.Name, text);
        public static Piece Meter(double used) => new(PieceKind.Meter, "", used);
        public static Piece TrailingText(string text) => new(PieceKind.Trailing, text);
        public static Piece Warning(string text) => new(PieceKind.Warning, text);
    }

    public readonly record struct Placed(double X, double Width, Piece Piece);

    /// Where every piece lands, given the width the layout actually handed the
    /// line — which is not always the width the line asked for. The ⋯ button and
    /// the panel's edge are both to the right of it, so each piece gets
    /// `min(what it wants, what is left)` and the one that runs out ends in an
    /// ellipsis.
    ///
    /// That clamp is the whole fix for a line that used to draw straight through
    /// the button and out past the panel. The drawing code draws this list and
    /// nothing else, and `CompactWidth` measures it, so the measurement and the
    /// drawing cannot disagree.
    ///
    /// Text widths come from the caller's font metrics: `nameWidth` measures a
    /// provider's name in the line's label font, `trailingWidth` a number in its
    /// tabular-digit font.
    public static List<Placed> CompactLayout(IReadOnlyList<Row> rows, double limit,
                                             Func<string, double> nameWidth, Func<string, double> trailingWidth)
    {
        var outp = new List<Placed>();
        double x = 0;
        // A piece with nothing left to be drawn into is left out rather than
        // placed at zero width past the edge, so the list is exactly what is on
        // screen and "does it fit" is a question about the list.
        void Place(Piece piece, double want)
        {
            var room = Math.Max(0, Math.Min(want, limit - x));
            if (room > 0) outp.Add(new Placed(x, room, piece));
        }

        foreach (var row in rows)
        {
            // Truncate rather than overflow — but never draw nothing. A line
            // squeezed narrower than its first reading used to come out empty,
            // which looks like a broken app rather than a narrow one.
            if (!(x == 0 || x < limit - 40)) break;

            var name = nameWidth(row.Provider);
            Place(Piece.Name(row.Provider), name);
            x += name + 6;

            if (row.Used is { } used)
            {
                Place(Piece.Meter(used), CompactMeter);
                x += CompactMeter + 6;
            }
            var trailing = trailingWidth(row.Trailing);
            Place(row.Warn ? Piece.Warning(row.Trailing) : Piece.TrailingText(row.Trailing), trailing);
            x += trailing + CompactGap;
        }
        return outp;
    }

    /// What the line wants, measured as the layout that draws it. The island's line
    /// sits beside the ⋯ button with nothing stretching it, so it has to state its own
    /// width — on macOS a line with none was given zero by the layout solver, and the
    /// quota vanished from the island. The gap goes *between* readings; the last one
    /// does not need one after it.
    public static double CompactWidth(IReadOnlyList<Row> rows, Func<string, double> nameWidth, Func<string, double> trailingWidth)
    {
        var placed = CompactLayout(rows, double.MaxValue, nameWidth, trailingWidth);
        return placed.Count == 0 ? 0 : placed[^1].X + placed[^1].Width;
    }
}
