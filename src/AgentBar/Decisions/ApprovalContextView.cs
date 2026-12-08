using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AgentBar.Awake;
using AgentBar.Core.Blast;
using AgentBar.Core.Requests;
using Kind = AgentBar.Core.Blast.ApprovalContextLines.Kind;
using AgentBar.Surfaces;

namespace AgentBar.Decisions;

/// Compact, monospaced view of *what* a permission request will do, shown inline under
/// the request row: the full command, an Edit's diff, or a Write preview. Read-only;
/// approving from the tray becomes as informed as the terminal. The lines are chosen by
/// `ApprovalContextLines` (Core, tested); this only draws them.
///
/// The diff is a **real** one: only what moved, with a line of context and a marker
/// wherever something was skipped. Within a one-line edit the changed middle is drawn at
/// full strength and the shared ends faded, and a line too long for the box is slid so
/// the change is on screen — a `−`/`+` pair by the same amount, so the two still line up
/// column by column.
public sealed class ApprovalContextView : FrameworkElement
{
    private const double LineHeight = 15;
    private const double FontSize = 11;
    private static readonly Typeface Face = new(DecisionsChrome.Mono, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Brush Added = SettingsChrome.Frozen(Color.FromRgb(0x10, 0x8A, 0x3E));
    private static readonly Brush Removed = SettingsChrome.Frozen(Color.FromRgb(0xC4, 0x2B, 0x1C));

    private readonly IReadOnlyList<ApprovalContextLines.Line> _lines;
    /// Indent that lines the text up with the row above it.
    private readonly double _leading;

    public ApprovalContextView(ApprovalContext context, double leading = 22)
    {
        _lines = ApprovalContextLines.Lines(context);
        _leading = leading;
    }

    /// The arguments of a tool the hook carries no structured detail for — an MCP call,
    /// a fetch — one `key: value` a line.
    public ApprovalContextView(string argumentsPretty, double leading = 22)
    {
        _lines = ApprovalContextLines.Arguments(argumentsPretty);
        _leading = leading;
    }

    protected override Size MeasureOverride(Size available) =>
        new(double.IsInfinity(available.Width) ? 300 : available.Width, Math.Max(1, _lines.Count) * LineHeight + 8);

    protected override void OnRender(DrawingContext dc)
    {
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var charWidth = Format("0", SettingsChrome.Text, dpi).WidthIncludingTrailingWhitespace;
        var width = Math.Max(0, ActualWidth - _leading - 14);
        var columns = charWidth > 0 ? (int)(width / charWidth) : 80;
        var starts = ApprovalContextLines.WindowStarts(_lines, columns);
        var y = 4.0;
        for (var i = 0; i < _lines.Count; i++)
        {
            var line = _lines[i];
            var (text, emphasis) = LineDiff.Slide(line.Text, line.Emphasis, starts[i]);
            var colour = line.Kind switch
            {
                Kind.Add => SettingsChrome.Text,
                // A skipped run is neither content nor a change; it is the seam between
                // two of them, and it should read as the quietest thing here.
                Kind.Gap => DecisionsChrome.Quiet,
                _ => SettingsChrome.Secondary,
            };
            if (line.Kind is Kind.Add or Kind.Del)
                dc.DrawText(Format(line.Kind == Kind.Add ? "+" : "−", line.Kind == Kind.Add ? Added : Removed, dpi),
                            new Point(_leading - 12, y));
            var body = Format(text, colour, dpi);
            body.MaxTextWidth = Math.Max(1, width);
            body.MaxLineCount = 1;
            body.Trimming = TextTrimming.CharacterEllipsis;
            if (emphasis is { } e && e.End > e.Start)
            {
                // The shared ends faded, the changed middle at full strength.
                body.SetForegroundBrush(DecisionsChrome.Quiet);
                var start = Math.Clamp(e.Start, 0, text.Length);
                var count = Math.Clamp(e.End, start, text.Length) - start;
                if (count > 0)
                {
                    body.SetForegroundBrush(SettingsChrome.Text, start, count);
                    body.SetFontWeight(FontWeights.SemiBold, start, count);
                }
            }
            dc.DrawText(body, new Point(_leading, y));
            y += LineHeight;
        }
    }

    private static FormattedText Format(string text, Brush brush, double dpi) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, FontSize, brush, dpi);
}
