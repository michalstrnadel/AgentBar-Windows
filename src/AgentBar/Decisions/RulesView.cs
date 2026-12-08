using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using AgentBar.Awake;
using AgentBar.Core.Ledger;
using AgentBar.Core.Rules;
using static AgentBar.Decisions.DecisionsChrome;
using AgentBar.Surfaces;

namespace AgentBar.Decisions;

/// The rules list in **Settings ▸ Rules**: what you told AgentBar to answer for you,
/// whether it is answering yet, and what it has actually done.
///
/// Three things it insists on. A rule's line always carries **what it has done**, not
/// only what it says — a rule that has fired forty times is a different object from one
/// that has never fired, and the difference belongs on the same line. The **mode** is a
/// control on that line rather than a checkbox somewhere else, because "watching" is a
/// state somebody has to be able to see at a glance and get out of. And a rules file
/// that will not parse is shown as exactly that: a refusal, in red, with no rules
/// listed under it, because none are in force.
public sealed class RulesView : UserControl
{
    /// Beyond this the page runs off the bottom of the screen; the file is where a long
    /// list lives, and the last row says so.
    private const int MaxRows = 4;

    /// The person asked for a new rule, or to change one. The sheet belongs to the
    /// window, not here; when nobody handles these, the view opens `RuleSheet` itself.
    public event Action? NewRequested;
    public event Action<RulesStore.Rule>? EditRequested;

    private readonly TextBlock _summary = Text("", 11);
    private readonly StackPanel _rows = new();
    private IReadOnlyList<RulesStore.Rule> _rules = Array.Empty<RulesStore.Rule>();
    private readonly string? _path;

    public RulesView(string? rulesPath = null)
    {
        _path = rulesPath;
        var add = Small("New rule…", (_, _) => NewRule(), "A rule answers a prompt the way you would have. It never widens itself.");
        var reveal = Small("Show file", (_, _) => RevealFile(), "~/.agentbar/rules.json — plain JSON, yours to edit.");
        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 12) };
        var buttons = SettingsChrome.Horizontal(reveal, add);
        DockPanel.SetDock(buttons, Dock.Right);
        header.Children.Add(buttons);
        _summary.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(_summary);

        var stack = new StackPanel();
        stack.Children.Add(header);
        stack.Children.Add(_rows);
        Content = stack;

        RulesStore.FileChanged += OnFileChanged;
        Unloaded += (_, _) => RulesStore.FileChanged -= OnFileChanged;
        Loaded += (_, _) => { RulesStore.FileChanged -= OnFileChanged; RulesStore.FileChanged += OnFileChanged; Reload(); };
        Reload();
    }

    private void OnFileChanged(RulesStore.Load _) => Dispatcher.BeginInvoke(Reload);

    // MARK: - Contents

    public void Reload()
    {
        _rows.Children.Clear();
        switch (RulesStore.LoadFile(_path))
        {
            case RulesStore.Load.Invalid inv:
                _rules = Array.Empty<RulesStore.Rule>();
                _summary.Text = "No rules are in force";
                _summary.Foreground = Deny;
                _rows.Children.Add(Note(inv.Why, Deny));
                _rows.Children.Add(Note(RuleText.InvalidNote, SettingsChrome.Secondary));
                break;
            case RulesStore.Load.Rules { List.Count: > 0 } r:
                _rules = r.List;
                _summary.Text = RuleText.SummaryLine(r.List);
                _summary.Foreground = SettingsChrome.Secondary;
                var ledger = DecisionLedger.Cached();
                foreach (var rule in r.List.Take(MaxRows)) _rows.Children.Add(Row(rule, ledger));
                if (r.List.Count > MaxRows)
                    _rows.Children.Add(Note($"{r.List.Count - MaxRows} more in ~/.agentbar/rules.json.", SettingsChrome.Secondary));
                break;
            default:
                _rules = Array.Empty<RulesStore.Rule>();
                _summary.Text = "No rules yet";
                _summary.Foreground = SettingsChrome.Secondary;
                _rows.Children.Add(Note(RuleText.NoRulesNote, SettingsChrome.Secondary));
                break;
        }
    }

    private static TextBlock Note(string text, System.Windows.Media.Brush colour)
    {
        var t = Text(text, 11, colour, wraps: true);
        t.Margin = new Thickness(0, 0, 0, 6);
        return t;
    }

    /// One rule: what it does, whether it is doing it, and what it has done.
    private FrameworkElement Row(RulesStore.Rule rule, IReadOnlyList<DecisionLedger.Record> ledger)
    {
        var live = rule.Mode != RulesStore.Mode.Off;
        var verb = Text(rule.IsAllow ? "Allow" : "Deny", 11.5, live ? (rule.IsAllow ? Allow : Deny) : Quiet,
                        weight: FontWeights.SemiBold);
        var what = Text(RuleText.Readable(rule.Shape), 11.5, live ? SettingsChrome.Text : Quiet, mono: true);
        var where = Text(RuleText.Place(rule.Cwd), 11.5, live ? SettingsChrome.Secondary : Quiet);
        where.ToolTip = rule.Cwd.Length == 0 ? "Any directory — only a denial may say this" : rule.Cwd;

        // The mode sits on the rule's own line, because "watching" is a state somebody
        // has to be able to see without opening anything.
        var mode = new ComboBox { FontSize = 11, MinWidth = 96, ToolTip = rule.Mode.Explanation() };
        foreach (var m in RulesStore.AllModes)
            mode.Items.Add(new ComboBoxItem { Content = m.Title(), Tag = m, ToolTip = m.Explanation() });
        mode.SelectedIndex = RulesStore.AllModes.ToList().IndexOf(rule.Mode);
        mode.SelectionChanged += (_, _) =>
        {
            if (mode.SelectedItem is ComboBoxItem { Tag: RulesStore.Mode m } && m != rule.Mode) ChangeMode(rule.Id, m);
        };

        var top = new DockPanel();
        DockPanel.SetDock(mode, Dock.Right);
        top.Children.Add(mode);
        top.Children.Add(SettingsChrome.Horizontal(verb, what, where));

        // What it has done — or, while it is watching, what it would have done. Read
        // from the ledger, never from a counter inside the rules file: intent lives in
        // one place and the record in another, and this line is where the two meet.
        var trail = RuleText.Trail(rule, ledger);
        var detail = Text(trail.Text, 10.5, trail.Empty ? Quiet : SettingsChrome.Secondary);
        detail.ToolTip = trail.Tooltip;

        var actions = new List<FrameworkElement>();
        // Shown, never pressed for you: the evidence earns an offer, and the click that
        // takes it is the same one the sheet's Mode menu would be.
        if (RuleText.MayLetItAnswer(rule, ledger))
            actions.Add(Inline("Let it answer", (_, _) => LetItAnswer(rule.Id),
                               "It has matched you every time. Asks before it changes anything."));
        actions.Add(Inline("Edit", (_, _) => EditRule(rule.Id)));
        actions.Add(Inline("Remove", (_, _) => RemoveRule(rule.Id)));
        var bottom = new DockPanel();
        var acts = SettingsChrome.Horizontal(actions.ToArray());
        DockPanel.SetDock(acts, Dock.Right);
        bottom.Children.Add(acts);
        bottom.Children.Add(detail);

        var stack = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        stack.Children.Add(top);
        stack.Children.Add(bottom);
        return stack;
    }

    // MARK: - Actions

    private void NewRule()
    {
        if (NewRequested is { } handler) { handler(); return; }
        if (RuleSheet.Ask(this, new RuleText.Prefill(), path: _path) is not null) Reload();
    }

    private void EditRule(string id)
    {
        if (_rules.FirstOrDefault(r => r.Id == id) is not { } rule) return;
        if (EditRequested is { } handler) { handler(rule); return; }
        if (RuleSheet.Ask(this, new RuleText.Prefill(rule), path: _path) is not null) Reload();
    }

    private void RevealFile()
    {
        var path = _path ?? RulesStore.FileUrl;
        if (!File.Exists(path)) RulesStore.Save(_rules, path);
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    private void ChangeMode(string id, RulesStore.Mode mode)
    {
        if (!RulesStore.Edit(id, r => r with { Mode = mode }, _path)) NotSaved("The rule's mode was not changed");
        Reload();
    }

    /// Off and Remove are the safety exits, so a write that did not land is said out
    /// loud: otherwise the row redraws as it was and the rule keeps answering with
    /// nothing to say why.
    private void NotSaved(string what) => Tell(this, what, RuleText.NotSavedText(RulesStore.LoadFile(_path)));

    /// The one way the rules list turns a rule on by itself being asked to — and it is
    /// still asked: a click, then a confirmation that says what the evidence was. It
    /// then takes the path the sheet's Save takes, with the mode set to Answering.
    /// Everything is re-read at the click, so a disagreement that landed since the row
    /// was drawn still blocks it.
    private void LetItAnswer(string id)
    {
        if (RulesStore.LoadFile(_path) is not RulesStore.Load.Rules fresh
            || fresh.List.FirstOrDefault(r => r.Id == id) is not { Mode: RulesStore.Mode.Watch } rule)
        {
            Reload();
            return;
        }
        var ledger = DecisionLedger.Read();
        var a = DecisionLedger.AgreementOf(rule.Id, ledger, rule.Created);
        if (!DecisionLedger.CanLetItAnswer(a)) { Reload(); return; }
        if (!Confirm(this, "Let this rule answer for you?", RuleText.LetItAnswerText(rule, a), "Let it answer", "Keep watching"))
            return;
        var (saved, refused) = RuleText.Finalised(rule with { Mode = RulesStore.Mode.On });
        if (refused is not null) Tell(this, "That rule cannot be saved.", refused);
        else if (saved is not null && !RulesStore.Put(saved, _path)) NotSaved("The rule was not switched on");
        Reload();
    }

    private void RemoveRule(string id)
    {
        if (_rules.FirstOrDefault(r => r.Id == id) is not { } rule) return;
        // Removing a rule is silent otherwise: the prompts simply start coming back,
        // and a week later nobody remembers why. One confirmation, naming the rule —
        // and it says that switching it off is the other option.
        if (!Confirm(this, "Remove this rule?", RuleText.RemoveText(rule), "Remove", "Cancel")) return;
        if (!RulesStore.Edit(id, _ => null, _path)) NotSaved("The rule was not removed");
        Reload();
    }
}
