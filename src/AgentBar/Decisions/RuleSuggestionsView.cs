using System.Windows;
using System.Windows.Controls;
using AgentBar.Awake;
using AgentBar.Core.Ledger;
using AgentBar.Core.Rules;
using static AgentBar.Decisions.DecisionsChrome;
using AgentBar.Surfaces;

namespace AgentBar.Decisions;

/// Settings ▸ Rules, under the list: up to two rules your own answers suggest
/// (`RuleSuggestions`). Each line says what you did and how often; "Write it…" opens
/// the sheet filled in and set to Watching; × puts that one away for good. Collapsed
/// when there is nothing to suggest.
///
/// A suggestion never becomes a rule by itself. Nothing here writes the rules file:
/// "Write it…" opens a sheet, and only the person's Add rule in that sheet saves.
public sealed class RuleSuggestionsView : UserControl
{
    private const int Shown = 2;

    /// The person asked to write one. When nobody handles it, `RuleSheet.Ask` opens.
    public event Action<RuleText.Prefill>? WriteRequested;
    /// A rule was saved from a sheet this view opened, so the list above can redraw.
    public event Action? RuleSaved;

    private readonly StackPanel _stack = new();
    private List<RuleSuggestions.Suggestion> _suggestions = new();

    public RuleSuggestionsView()
    {
        Content = _stack;
        Loaded += (_, _) => Reload();
        Reload();
    }

    public bool IsEmpty => _suggestions.Count == 0;

    public void Reload()
    {
        _suggestions = RuleSuggestions.Make(DecisionLedger.Cached(), RulesStore.Cached().RuleList, RuleSuggestions.Dismissed);
        _stack.Children.Clear();
        Visibility = _suggestions.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (_suggestions.Count == 0) return;
        _stack.Children.Add(Text("Suggested from your answers", 11, SettingsChrome.Secondary, weight: FontWeights.SemiBold));
        foreach (var s in _suggestions.Take(Shown)) _stack.Children.Add(Row(s));
        if (_suggestions.Count > Shown)
            _stack.Children.Add(Text($"{_suggestions.Count - Shown} more after these", 11, Quiet));
    }

    private FrameworkElement Row(RuleSuggestions.Suggestion s)
    {
        var verb = s.Decision == "allow" ? "Allowed" : "Denied";
        var what = Text($"{verb} {RuleText.Readable(s.Shape)} {s.Count}× in {RuleText.Leaf(s.Cwd)}, every time", 12);
        what.ToolTip = $"{s.Display}\n{s.Cwd}";
        var write = Small("Write it…", (_, _) => Write(s), "Opens a rule set to Watching: it answers nothing until you let it.");
        var dismiss = Inline("×", (_, _) => { RuleSuggestions.Dismiss(s); Reload(); }, "Don't suggest this again");
        System.Windows.Automation.AutomationProperties.SetName(dismiss, "Don't suggest this again");
        var buttons = SettingsChrome.Horizontal(write, dismiss);
        var line = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Right);
        line.Children.Add(buttons);
        line.Children.Add(what);
        return line;
    }

    private void Write(RuleSuggestions.Suggestion s)
    {
        // Prefill only: the sheet opens in Watching, and the person saves it or does not.
        var prefill = RuleSuggestions.Prefill(s) with { Mode = RulesStore.Mode.Watch };
        if (WriteRequested is { } handler) { handler(prefill); return; }
        if (RuleSheet.Ask(this, prefill) is not null) { RuleSaved?.Invoke(); Reload(); }
    }
}
