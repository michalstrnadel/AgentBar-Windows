using System.Windows;
using System.Windows.Controls;
using AgentBar.Awake;
using AgentBar.Core.Ledger;
using AgentBar.Core.Rules;
using static AgentBar.Decisions.DecisionsChrome;
using AgentBar.Surfaces;

namespace AgentBar.Decisions;

/// Draws `DecisionWeek` in Settings ▸ Approvals: the prompts that held your agents up
/// most this week, and what the rules you wrote did about them.
///
/// It decides nothing and writes nothing — "Write a rule…" opens a prefilled sheet
/// (`WriteRuleRequested`, or `RuleSheet.Ask` when nobody handles it), and the person
/// saves it or does not.
public sealed class DecisionWeekView : UserControl
{
    /// The person asked to write a rule from one of the rows.
    public event Action<RuleText.Prefill>? WriteRuleRequested;

    private readonly StackPanel _column = new();
    private DecisionWeek.Week? _drawn;

    public DecisionWeekView()
    {
        Content = _column;
        // Shown again, or brought back to the front: a week moves on its own.
        Loaded += (_, _) =>
        {
            Reload();
            if (Window.GetWindow(this) is { } w) w.Activated += (_, _) => Reload();
        };
        Reload();
    }

    public void Reload(double? now = null)
    {
        var week = DecisionWeek.Make(DecisionLedger.Cached(), RulesStore.Cached().RuleList, now);
        if (_drawn is not null && Same(_drawn, week)) return;
        _drawn = week;
        _column.Children.Clear();
        _column.Children.Add(Text("Your week of decisions", 13.5));
        if (week.IsEmpty)
        {
            _column.Children.Add(Text(DecisionWeek.EmptyText(DecisionLedger.Enabled), 11.5, SettingsChrome.Secondary, wraps: true));
            return;
        }
        var summary = Text(DecisionWeek.Summary(week, now), 11.5, SettingsChrome.Secondary, wraps: true);
        summary.Margin = new Thickness(0, 0, 0, 8);
        _column.Children.Add(summary);
        foreach (var item in week.Items) _column.Children.Add(Row(item, now));
        // What the numbers cannot see, said once rather than hidden in a tooltip.
        var foot = "Only prompts answered in AgentBar are counted.";
        if (week.More > 0) foot = $"{week.More} more not shown. " + foot;
        if (!DecisionLedger.Enabled) foot = "Remember what I decided is off, so nothing new is counted. " + foot;
        _column.Children.Add(Text(foot, 10.5, Quiet, wraps: true));
    }

    /// The records hold lists, so a record's own equality would always say "changed".
    private static bool Same(DecisionWeek.Week a, DecisionWeek.Week b) =>
        a.Asked == b.Asked && a.ByRules == b.ByRules && a.More == b.More && a.Since == b.Since
        && a.Items.Count == b.Items.Count
        && a.Items.Zip(b.Items).All(p => p.First.Shape == p.Second.Shape && p.First.Asked == p.Second.Asked
                                         && p.First.Offer == p.Second.Offer && p.First.Rule?.Rule == p.Second.Rule?.Rule);

    private FrameworkElement Row(DecisionWeek.Item item, double? now)
    {
        var what = Text(RuleText.Readable(item.Shape), 11.5, mono: true);
        what.ToolTip = item.Display.Length == 0 ? null : "Latest: " + item.Display;
        var figure = Text(DecisionWeek.Figure(item), 11, SettingsChrome.Secondary);
        if (item.Untimed > 0)
            figure.ToolTip = $"{item.Untimed} of these carry no wait time — written by an older hook — so the total is a floor.";
        var top = new DockPanel();
        DockPanel.SetDock(figure, Dock.Right);
        top.Children.Add(figure);
        top.Children.Add(what);

        var detail = Text(DecisionWeek.Detail(item, now), 10.5, SettingsChrome.Secondary);
        detail.ToolTip = detail.Text;
        var bottom = new DockPanel();
        if (item.Offer is not null && DecisionWeek.Prefill(item) is { } prefill)
        {
            var write = Inline("Write a rule…", (_, _) => WriteRule(prefill),
                               "Opens the rule sheet filled in from this prompt. It starts out Watching, and nothing is "
                               + "saved until you press Add rule.");
            DockPanel.SetDock(write, Dock.Right);
            bottom.Children.Add(write);
        }
        bottom.Children.Add(detail);

        var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
        stack.Children.Add(top);
        stack.Children.Add(bottom);
        return stack;
    }

    private void WriteRule(RuleText.Prefill prefill)
    {
        if (WriteRuleRequested is { } handler) { handler(prefill); return; }
        if (RuleSheet.Ask(this, prefill) is not null) { _drawn = null; Reload(); }
    }
}
