using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using AgentBar.Core.Blast;
using AgentBar.Core.Requests;

namespace AgentBar.Decisions;

/// `BlastRadius` chips: a row of small outlined boxes above a request's buttons.
/// Colour carries severity and nothing else — red text for what is held longest,
/// amber for what is held at all, no fills, no glow. Display only; it answers nothing.
public sealed class BlastChipsView : UserControl
{
    private const int Shown = 5;
    private readonly WrapPanel _row = new();

    public BlastChipsView()
    {
        Content = _row;
        ToolTip = "What this can reach. Allow is held longer the more it can reach.";
    }

    public BlastChipsView(ApprovalRequest request, string cwd) : this() => Show(BlastRadius.Chips(request, cwd));

    /// Redraws for `chips`; collapses when the request reaches nothing worth naming.
    public void Show(IReadOnlyList<BlastRadius.Chip> chips)
    {
        _row.Children.Clear();
        Visibility = chips.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var c in chips.Take(Shown))
        {
            var tint = DecisionsChrome.Tint(c.Severity);
            var box = new Border
            {
                BorderBrush = tint,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(4, 0, 4, 1),
                Margin = new Thickness(0, 0, 5, 3),
                Child = new TextBlock
                {
                    Text = c.Label,
                    FontFamily = DecisionsChrome.Mono,
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = tint,
                },
            };
            AutomationProperties.SetName(box, $"{c.Label}, {Risk(c.Severity)} risk");
            _row.Children.Add(box);
        }
    }

    private static string Risk(BlastRadius.Severity s) => s switch
    {
        BlastRadius.Severity.High => "high",
        BlastRadius.Severity.Medium => "medium",
        _ => "low",
    };

    /// "deletes, outside repo" for a toast or a phone push.
    public static string Plain(IReadOnlyList<BlastRadius.Chip> chips) =>
        string.Join(", ", chips.Take(Shown).Select(c => c.Label));
}
