using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AgentBar.Awake;
using AgentBar.Core.Ledger;
using AgentBar.Core.Rules;
using static AgentBar.Decisions.DecisionsChrome;
using AgentBar.Surfaces;

namespace AgentBar.Decisions;

/// The sheet that writes one rule.
///
/// Its real job is not collecting fields — it is **making the rule's edges visible**
/// before somebody commits to it. A rule is matched by the ledger's `shape`, which
/// carries no arguments, so "allow `git push`" is a sentence whose edges are not obvious
/// from reading it. Two things answer that: a paragraph that says what will never be
/// answered, and a field where you type a real command and are told, right there,
/// whether this rule would have taken it and why not.
///
/// Summoned by a click and gone when it is answered: `Ask` shows it modal to the window
/// the person already opened, and it closes on Add rule, Cancel or Esc. It starts in
/// Watching unless it was opened on a rule that already answers. It saves nothing a
/// suggestion or a ledger row typed in by itself: the person presses Add rule.
public sealed class RuleSheet : UserControl
{
    private const string AnyDirectory = "Any directory";
    private const string ChooseDirectory = "Choose…";

    private readonly RuleText.Prefill _prefill;
    private readonly RadioButton _allow = new() { Content = "Allow", Margin = new Thickness(0, 0, 12, 0) };
    private readonly RadioButton _deny = new() { Content = "Deny" };
    private readonly ComboBox _shape = new() { IsEditable = true, FontFamily = Mono, MinWidth = 300 };
    private readonly ComboBox _place = new() { MinWidth = 300 };
    private readonly ComboBox _mode = new() { MinWidth = 140 };
    private readonly TextBox _note = new();
    private readonly TextBox _tell = new();
    private readonly TextBox _try = new() { FontFamily = Mono };
    private readonly TextBlock _tryResult = Text("", 11, wraps: true);
    private readonly TextBlock _consequence = Text("", 11, SettingsChrome.Secondary, wraps: true);
    private readonly FrameworkElement _tellRow;
    private readonly List<string> _directories;
    private bool _ready;
    private bool _rebuilding;

    /// The rule the person saved, already through `RuleText.Finalised`; null until then.
    public RulesStore.Rule? Result { get; private set; }
    /// The sheet was answered — saved or cancelled. The host closes on it.
    public event Action<RulesStore.Rule?>? Answered;

    public RuleSheet(RuleText.Prefill prefill, IReadOnlyList<DecisionLedger.Record>? ledger = null,
                     IReadOnlyList<string>? historyCwds = null)
    {
        _prefill = prefill;
        ledger ??= DecisionLedger.Cached();
        var editing = prefill.Id.Length != 0;

        var title = Text(editing ? "Change this rule" : "A rule answers for you", 15, weight: FontWeights.SemiBold);
        var blurb = Text(prefill.Display.Length == 0
            ? "AgentBar answers nothing by itself. It answers what you write down here, and every time it does, "
              + "the approval history says so."
            : $"From “{prefill.Display}”. AgentBar will answer prompts of this shape the way you say here, and "
              + "the approval history will name this rule each time.", 11.5, SettingsChrome.Secondary, wraps: true);

        (prefill.Decision == "deny" ? _deny : _allow).IsChecked = true;
        // "Any directory" exists only for a denial; switching to Allow must not leave
        // it selected and quietly mean something it is not allowed to mean.
        _allow.Checked += (_, _) => { if (_ready) RebuildPlaces(SelectedDirectory); Refresh(); };
        _deny.Checked += (_, _) => { if (_ready) RebuildPlaces(SelectedDirectory); Refresh(); };

        foreach (var offered in RuleText.OfferedShapes(ledger)) _shape.Items.Add(offered);
        _shape.Text = prefill.Shape;
        _shape.ToolTip = "What repeats — the command's verb, never its arguments. Type `git status`, or pick "
                         + "one you have decided about before.";
        _shape.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => Refresh()));
        _shape.SelectionChanged += (_, _) => Dispatcher.BeginInvoke(Refresh);

        _directories = RuleText.KnownDirectories(prefill.Cwd, ledger, historyCwds ?? Array.Empty<string>());
        RebuildPlaces(prefill.Cwd);
        _place.SelectionChanged += (_, _) => { if (!_rebuilding) PlaceChanged(); };

        foreach (var m in RulesStore.AllModes)
            _mode.Items.Add(new ComboBoxItem { Content = m.Title(), Tag = m, ToolTip = m.Explanation() });
        _mode.SelectedIndex = RulesStore.AllModes.ToList().IndexOf(prefill.Mode);
        _mode.SelectionChanged += (_, _) => Refresh();

        _note.Text = prefill.Note;
        _note.ToolTip = "Why (optional)";
        _tell.Text = prefill.Tell;
        _tell.ToolTip = "Goes to the agent with every refusal, so it changes course instead of guessing — "
                        + "\"use pnpm in this repo\". Unlike the note, this leaves the file.";
        _tell.TextChanged += (_, _) => Refresh();
        _try.ToolTip = "Type a real command, or a file path, and see whether this rule would have taken it.";
        _try.TextChanged += (_, _) => RefreshTry();

        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80, Margin = new Thickness(0, 0, 10, 0) };
        cancel.Click += (_, _) => Finish(null);
        var add = new Button { Content = editing ? "Save" : "Add rule", IsDefault = true, MinWidth = 80 };
        add.Click += (_, _) => Commit();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(cancel);
        buttons.Children.Add(add);

        _tellRow = Labelled("Tell it", _tell);
        var form = new StackPanel { Margin = new Thickness(20), Width = 460 };
        foreach (var e in new FrameworkElement[]
                 {
                     title, blurb,
                     Labelled("Answer", SettingsChrome.Horizontal(_allow, _deny)), Labelled("When", _shape),
                     Labelled("In", _place), Labelled("Mode", _mode), _tellRow, Labelled("Note", _note),
                     new Separator(), _consequence, Labelled("Try it", _try), _tryResult, buttons,
                 })
        {
            e.Margin = new Thickness(0, 0, 0, 10);
            form.Children.Add(e);
        }
        Content = form;
        _ready = true;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Finish(null); e.Handled = true; } };
        Refresh();
    }

    /// Shows the sheet modal to the window `from` is in, saves what it returns through
    /// `RulesStore.Put`, and returns the saved rule — null when cancelled or when the
    /// write did not land (which is said out loud).
    public static RulesStore.Rule? Ask(DependencyObject? from, RuleText.Prefill prefill, string? path = null,
                                       IReadOnlyList<string>? historyCwds = null)
    {
        var sheet = new RuleSheet(prefill, historyCwds: historyCwds);
        var window = new Window
        {
            Title = prefill.Id.Length == 0 ? "New rule" : "Change rule",
            Content = sheet,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            WindowStartupLocation = from is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            Owner = from is null ? null : Window.GetWindow(from),
        };
        sheet.Answered += _ => window.Close();
        window.ShowDialog();
        if (sheet.Result is not { } rule) return null;
        if (RulesStore.Put(rule, path)) return rule;
        Tell(from ?? window, "The rule was not saved", RuleText.NotSavedText(RulesStore.LoadFile(path)));
        return null;
    }

    private static FrameworkElement Labelled(string label, FrameworkElement control)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var l = Text(label, 12, SettingsChrome.Secondary);
        l.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        grid.Children.Add(l);
        grid.Children.Add(control);
        return grid;
    }

    private bool IsDeny => _deny.IsChecked == true;

    /// What the rule matches, in the file's vocabulary: anything without a kind is a
    /// command, cut to its verb the way the ledger cuts it (`git push --force` is
    /// `bash:git push`).
    private string TypedShape
    {
        get
        {
            var t = (_shape.Text ?? "").Trim(' ', '\t');
            if (t.Length == 0) return "";
            return t.Contains(':') ? t : "bash:" + DecisionLedger.Verb(t);
        }
    }

    private string SelectedDirectory => _place.SelectedItem is ComboBoxItem { Tag: string dir } ? dir : "";

    private RulesStore.Mode SelectedMode =>
        _mode.SelectedItem is ComboBoxItem { Tag: RulesStore.Mode m } ? m : RulesStore.Mode.Watch;

    private void RebuildPlaces(string selecting)
    {
        _rebuilding = true;
        _place.Items.Clear();
        foreach (var d in _directories)
            _place.Items.Add(new ComboBoxItem { Content = d, Tag = d });
        if (IsDeny)
            _place.Items.Add(new ComboBoxItem { Content = AnyDirectory, Tag = "", ToolTip = "Any directory — only a denial may say this" });
        _place.Items.Add(new ComboBoxItem { Content = ChooseDirectory, Tag = null });
        var at = _directories.FindIndex(d => string.Equals(d, selecting,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        // An approval with no directory yet points at the first one known, or at
        // Choose… when there is none: never at "anywhere".
        _place.SelectedIndex = at >= 0 ? at : selecting.Length == 0 && IsDeny ? _directories.Count : 0;
        _rebuilding = false;
    }

    private void PlaceChanged()
    {
        if (_place.SelectedItem is ComboBoxItem { Tag: null })
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "The directory this rule applies in" };
            if (dialog.ShowDialog(Window.GetWindow(this)) == true && dialog.FolderName.Length > 0)
            {
                if (!_directories.Contains(dialog.FolderName)) _directories.Insert(0, dialog.FolderName);
                RebuildPlaces(dialog.FolderName);
            }
            else RebuildPlaces(_prefill.Cwd);
        }
        Refresh();
    }

    private void Refresh()
    {
        _tellRow.Visibility = IsDeny ? Visibility.Visible : Visibility.Collapsed;
        _consequence.Text = RuleText.Consequence(TypedShape, SelectedDirectory, SelectedMode, IsDeny, _tell.Text);
        RefreshTry();
    }

    /// The field that answers "would this rule have taken *that*?" — the one thing a
    /// paragraph cannot do, because the paragraph describes a category and the person
    /// is holding a specific command.
    private void RefreshTry()
    {
        var text = _try.Text.Trim(' ', '\t');
        if (text.Length == 0) { _tryResult.Text = ""; return; }
        var (verdict, tone) = RuleText.TryOut(text, TypedShape, SelectedDirectory, IsDeny);
        _tryResult.Text = verdict;
        _tryResult.Foreground = Tint(tone);
    }

    private void Commit()
    {
        if (TypedShape.Length == 0)
        {
            Tell(this, "A rule needs something to match.",
                 "Pick a prompt you have answered before, or type one — `git status`, `npm test`.");
            return;
        }
        var rule = RuleText.FromSheet(_prefill.Id, IsDeny, TypedShape, SelectedDirectory, _note.Text, _tell.Text, SelectedMode);
        var (saved, refused) = RuleText.Finalised(rule);
        if (refused is not null || saved is null)
        {
            Tell(this, "That rule cannot be saved.", refused ?? "");
            return;
        }
        Finish(saved);
    }

    private void Finish(RulesStore.Rule? rule)
    {
        Result = rule;
        Answered?.Invoke(rule);
    }
}
