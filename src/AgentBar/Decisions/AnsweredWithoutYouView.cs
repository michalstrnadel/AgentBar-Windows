using System.Windows;
using System.Windows.Controls;
using AgentBar.Awake;
using AgentBar.Core.Ledger;
using static AgentBar.Decisions.DecisionsChrome;
using AgentBar.Surfaces;

namespace AgentBar.Decisions;

/// Settings ▸ Approvals: what was settled before it reached you — by your rules, by
/// Claude Code's own allow list and auto mode, by hooks — today and over the last seven
/// days (`AnsweredWithoutYou`). Read-only: it counts, and it answers nothing.
public sealed class AnsweredWithoutYouView : UserControl
{
    private readonly StackPanel _stack = new();

    public AnsweredWithoutYouView()
    {
        Content = _stack;
        Loaded += (_, _) => Reload();
        Reload();
    }

    public void Reload(double? now = null)
    {
        var model = AnsweredWithoutYou.ModelOf(DecisionLedger.Cached(), AnsweredWithoutYou.ModInstalled(),
                                               DecisionLedger.Enabled, now);
        _stack.Children.Clear();
        _stack.Children.Add(Text("Answered without you", 13.5));
        var lines = AnsweredWithoutYou.Lines(model);
        for (var i = 0; i < lines.Count; i++)
        {
            // The first line is the headline; the blind-spot note at the end is quieter.
            var last = i == lines.Count - 1 && model.Empty is null;
            var t = Text(lines[i], last ? 10.5 : 11.5, last ? Quiet : SettingsChrome.Secondary, wraps: true);
            t.Margin = new Thickness(0, 2, 0, 0);
            _stack.Children.Add(t);
        }
    }
}
