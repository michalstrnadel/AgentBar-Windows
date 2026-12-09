using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using AgentBar.Awake;
using AgentBar.Core.Awake;
using AgentBar.Core.Extras;
using AgentBar.Core.Ledger;
using AgentBar.Core.Rules;
using AgentBar.Core.Settings;
using AgentBar.Core.Surfaces;
using AgentBar.Decisions;
using AgentBar.Input;
using AgentBar.Island;
using AgentBar.Extras;
using AgentBar.Stores;
using AgentBar.Surfaces;

namespace AgentBar.Settings;

/// Which control lands on which page, and what each one does when clicked. The words
/// and keys are Core's (`SettingsToggles`); every write ends in `Changed()`, which is
/// `SurfacePrefs.NotifyChanged()`.
public sealed partial class SettingsWindow
{
    private readonly List<(SettingsToggle Toggle, AwakeSwitch Switch)> _toggles = new();

    // General
    private Slider _volume = null!;
    private Button _volumeTest = null!;
    private TextBlock _soundPackStatus = null!;
    private ComboBox _presentation = null!;
    private TextBlock _presentationCaption = null!;
    private StackPanel _displayRow = null!;
    private DisplayPicker? _displayPicker;
    private ComboBox _quiet = null!;
    private AwakeSwitch _autostart = null!;

    // Notifications
    private TextBlock _notifyCaption = null!;
    private Button _notifyTest = null!;
    private Button _notifySettings = null!;

    // Shortcuts
    private AwakeSwitch _awakeShortcut = null!;
    private readonly Dictionary<string, ShortcutRecorder> _recorders = new();

    // Usage
    private TextBox _budget = null!;

    // Approvals and rules
    private DecisionWeekView _week = null!;
    private ComboBox _exportRange = null!;
    private RulesView _rulesView = null!;
    private RuleSuggestionsView _suggestions = null!;
    private FrameworkElement? _suggestionsCard;

    // Claude Code
    private AnsweredWithoutYouView _answered = null!;
    private AwakeSwitch _modBand = null!;
    private readonly StackPanel _pluginsHost = new();

    // Agents
    private readonly StackPanel _agentsHost = new();
    private Button _copyExample = null!;
    private Button _configChanges = null!;

    // Hosted pages
    private DiagnosticsView _diagnostics = null!;
    private readonly KeepAwakeSettingsPage _keepAwake = new();
    private readonly KeepAwakeTriggersPage _awakeTriggers = new();
    private PhonePage _phone = null!;

    /// Every control, made once. Which page each one lands on is `BuildPage`'s business.
    private void BuildControls()
    {
        var d = SurfacePrefs.Shared;

        _volume = new Slider { Minimum = 0, Maximum = 1, Width = 168, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(_volume, "Sound volume");
        _volume.ValueChanged += (_, _) =>
        {
            if (_reloading) return;
            ExtrasPrefs.SetSoundVolume(d, _volume.Value);
            Changed();
        };
        // Audition on release, not per tick — matches the system volume slider.
        _volume.PreviewMouseLeftButtonUp += (_, _) => Seams.Sounds.Preview();
        _volumeTest = SettingsChrome.SmallButton("Test", () => Seams.Sounds.Preview());
        _soundPackStatus = SettingsChrome.Caption("");

        _presentation = SettingsChrome.Popup(Presentations.All.Select(p => (p.Title(), p)), () =>
        {
            if (_reloading || !SettingsChrome.TrySelected(_presentation, out Presentation p)) return;
            if (Presentations.SetCurrent(d, p)) Changed();
            SyncPresentation();
        });
        _presentationCaption = SettingsChrome.Caption("");
        _displayRow = new StackPanel();

        _quiet = SettingsChrome.Popup(QuietWatch.Choices.Select(m => (SettingsChoices.QuietTitle(m), m)), () =>
        {
            if (_reloading || !SettingsChrome.TrySelected(_quiet, out int m)) return;
            SettingsChoices.SetQuietMinutes(d, m);
            Changed();
        });
        _autostart = SettingsChrome.Toggle("Start AgentBar when you sign in", () =>
        {
            Autostart.SetEnabled(_autostart.On);
            _autostart.On = Autostart.Enabled;
        });

        _notifyCaption = SettingsChrome.Caption(ExtrasPrefs.NotifyCaption);
        _notifyCaption.TextWrapping = TextWrapping.Wrap;
        // Same affordance the sounds have, for the same reason: "is this reaching me?"
        // deserves an answer that isn't "wait for an agent to need something". It also
        // separates suppressed-by-Focus-assist from broken, which look identical.
        _notifyTest = SettingsChrome.SmallButton("Send a test", () => SettingsSeams.Extras.NotifyPreview());
        _notifyTest.ToolTip = "Nothing appears? Do not disturb is probably on — Windows files the banner in the notification centre instead.";
        // Telling someone where a switch lives is not the same as taking them there.
        // Shown only when Windows has actually refused.
        _notifySettings = SettingsChrome.SmallButton("Open Windows Settings", () => OpenUri("ms-settings:notifications"));

        _awakeShortcut = SettingsChrome.Toggle("Keep this PC awake shortcut", () =>
        {
            KeepAwakePrefs.SetShortcut(_awakeShortcut.On);
            _keepAwake.Reload();
            Changed();
        });

        foreach (var (key, fallback) in ShortcutCombos.All)
        {
            var recorder = new ShortcutRecorder(key, fallback);
            var mine = recorder;
            recorder.Others = () => _recorders.Values.Where(r => r != mine).Select(r => r.Combo);
            recorder.CaptureChanged += (r, capturing) =>
            {
                if (capturing)
                {
                    // One recorder at a time, and while one listens the current chord
                    // must reach it, not the global shortcut.
                    foreach (var other in _recorders.Values) if (other != r) other.Cancel();
                    Shortcuts.Live?.Suspend();
                }
                else Shortcuts.Live?.Apply();
            };
            recorder.Recorded += () =>
            {
                _keepAwake.ShortcutText = KeyCombo.KeepAwake.Display;
                _keepAwake.Reload();
                // Re-registers the new chord, and redraws every place that names one.
                SurfacePrefs.NotifyChanged();
            };
            _recorders[key] = recorder;
        }
        // A capture abandoned by leaving the window must not keep the shortcuts released.
        Deactivated += (_, _) => { foreach (var r in _recorders.Values) r.Cancel(); };

        BuildQuotaControls();

        _budget = new TextBox
        {
            Width = 64,
            FontSize = 12,
            TextAlignment = TextAlignment.Right,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        System.Windows.Automation.AutomationProperties.SetName(_budget, "Session budget in dollars");
        _budget.LostKeyboardFocus += (_, _) => BudgetChanged();
        _budget.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) BudgetChanged(); };

        _week = new DecisionWeekView();
        _week.WriteRuleRequested += prefill => AddRule(prefill);
        _exportRange = SettingsChrome.Popup(new[] { ("Last 7 days", (int?)7), ("Last 30 days", (int?)30), ("Everything kept", (int?)null) }, () => { });
        _rulesView = new RulesView();
        _rulesView.NewRequested += () => AddRule(new RuleText.Prefill());
        _rulesView.EditRequested += rule => AddRule(new RuleText.Prefill(rule));
        _suggestions = new RuleSuggestionsView();
        _suggestions.WriteRequested += prefill => AddRule(prefill);
        _suggestions.RuleSaved += () => { _rulesView.Reload(); SyncSuggestionsCard(); };

        _answered = new AnsweredWithoutYouView();
        _modBand = SettingsChrome.Toggle("Show other agents waiting, above Claude Code's prompt", () =>
        {
            // Written to the file the mod reads; a running session picks it up within
            // half a minute, a new one at once.
            try { ModBandPrefs.Set(_modBand.On); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _modBand.On = ModBandPrefs.IsOn(); }
        });

        _copyExample = SettingsChrome.SmallButton("Copy example", CopyExample);
        _copyExample.ToolTip = "A five-line wrapper that shows any command as a session while it runs.";
        _configChanges = SettingsChrome.SmallButton("Show changes…", () => ConfigChangesSheet.Present(this, ConfigChanges.Mode.Everything));
        _configChanges.ToolTip = "What AgentBar wrote into each agent's settings, as a diff, where it kept the file as it was — and what a re-install would change now.";

        _diagnostics = new DiagnosticsView();
        _keepAwake.Changed += Changed;
        _awakeTriggers.Changed += Changed;
        _phone = new PhonePage();
        _phone.Changed += Changed;
    }

    /// A switch for a `SettingsToggle`, remembered so `Reload` can set it again.
    private FrameworkElement ToggleRow(SettingsToggle t, Action? after = null)
    {
        AwakeSwitch? sw = null;
        sw = SettingsChrome.Toggle(t.Title, () =>
        {
            t.Set(SurfacePrefs.Shared, sw!.On);
            after?.Invoke();
            Changed();
        });
        _toggles.Add((t, sw));
        return SettingsChrome.Row(t.Title, t.Subtitle, sw);
    }

    private static FrameworkElement Note(TextBlock caption)
    {
        caption.TextWrapping = TextWrapping.Wrap;
        return SettingsChrome.CustomRow(caption, minHeight: 0);
    }

    private static FrameworkElement Note(string text) => Note(SettingsChrome.Caption(text));

    private static StackPanel Column(params FrameworkElement[] items)
    {
        var c = new StackPanel();
        foreach (var i in items) c.Children.Add(i);
        return c;
    }

    private FrameworkElement BuildPage(SettingsPage page) => page switch
    {
        SettingsPage.General => GeneralPage(),
        SettingsPage.KeepAwake => _keepAwake,
        SettingsPage.AwakeTriggers => _awakeTriggers,
        SettingsPage.Agents => Column(_agentsHost, SettingsChrome.Header(AgentsPage.Footnote)),
        SettingsPage.Notifications => NotificationsPage(),
        SettingsPage.Shortcuts => ShortcutsPage(),
        SettingsPage.Usage => UsagePage(),
        SettingsPage.Approvals => ApprovalsPage(),
        SettingsPage.Rules => RulesPage(),
        SettingsPage.Phone => _phone,
        SettingsPage.ClaudeCode => ClaudeCodePage(),
        SettingsPage.Diagnostics => Column(SettingsChrome.Card(SettingsChrome.CustomRow(_diagnostics)),
                                           SettingsChrome.Header(DiagnosticsText.Footnote)),
        SettingsPage.YourDay => SettingsSlots.YourDayPage?.Invoke() ?? Column(Note("Your Day is not in this build yet.")),
        _ => _whatsNewHost,
    };

    private FrameworkElement GeneralPage()
    {
        var sounds = Column(SettingsChrome.Horizontal(_volume, _volumeTest));
        var folder = SettingsChrome.SmallButton("Open folder…", OpenSoundFolder);
        folder.ToolTip = @"%USERPROFILE%\.agentbar\sounds — a file named permission, question, done or ack replaces that cue. Up to 2 MB and 3 seconds.";
        var appearance = SettingsChrome.SmallButton("Appearance…", () => AppWindows.Shared.ShowWelcome());
        appearance.ToolTip = "A preview of each, the icon colours, and today's strip along the island.";
        _displayRow.Children.Clear();
        return Column(
            SettingsChrome.Card(
                SettingsChrome.Row("Show AgentBar as", null, _presentation),
                Note(_presentationCaption),
                SettingsChrome.CustomRow(_displayRow, minHeight: 0),
                SettingsChrome.Row("Colours, preview and today's strip", null, appearance)),
            SettingsChrome.Card(
                ToggleRow(SettingsToggles.Sounds[0], () => { SyncSoundControls(); if (Seams.Sounds.Enabled) Seams.Sounds.Preview(); }),
                SettingsChrome.CustomRow(sounds),
                ToggleRow(SettingsToggles.Sounds[1]),
                // Quiet on purpose: one row and one line, in the card it belongs to,
                // rather than a section of its own for something most people never touch.
                SettingsChrome.Row("Your own sounds", null, folder),
                Note(_soundPackStatus)),
            SettingsChrome.Card(SettingsToggles.Island.Select(t => ToggleRow(t)).ToArray()),
            SettingsChrome.Card(
                ToggleRow(SettingsToggles.Rows[0]),
                // Titled alone: a pop-up is wider than the switch the caption column
                // leaves room for, so the sentence goes under it.
                SettingsChrome.Row("Flag a quiet session", null, _quiet),
                Note("A working session with no word from its agent for this long says “quiet 12m?”. "
                     + "A long command is quiet too, so it is a question, not an alarm.")),
            SettingsChrome.Card(
                // The Store installs the Store build's updates; the switch would do nothing.
                StorePackage.IsPackaged ? Note("Updates come from the Microsoft Store.") : ToggleRow(SettingsToggles.Updates[0]),
                SettingsChrome.Row("Start AgentBar when you sign in",
                                   "Without it, agents' sessions still start AgentBar when they need it.", _autostart)));
    }

    private FrameworkElement NotificationsPage() => Column(
        SettingsChrome.Card(SettingsToggles.Notifications.Select(t => ToggleRow(t, () => NotificationToggled(t))).ToArray()),
        SettingsChrome.Card(Note(_notifyCaption), SettingsChrome.CustomRow(SettingsChrome.Horizontal(_notifyTest, _notifySettings))));

    private FrameworkElement ShortcutsPage()
    {
        FrameworkElement Combo(string key) => _recorders[key];
        return Column(
            SettingsChrome.Card(
                ToggleRow(SettingsToggles.ApprovalShortcut),
                SettingsChrome.Row("Allow", null, Combo(ShortcutCombos.AllowKey)),
                SettingsChrome.Row("Deny", null, Combo(ShortcutCombos.DenyKey))),
            SettingsChrome.Card(
                ToggleRow(SettingsToggles.QueueShortcut),
                SettingsChrome.Row("Open the queue", null, Combo(ShortcutCombos.QueueKey))),
            SettingsChrome.Card(
                ToggleRow(SettingsToggles.LauncherShortcut),
                SettingsChrome.Row("Open the launcher", null, Combo(ShortcutCombos.LaunchKey))),
            SettingsChrome.Card(
                SettingsChrome.Row("Keep PC Awake", "The cup in the island's footer, from anywhere: on with your last mode, or off.", _awakeShortcut),
                SettingsChrome.Row("Turn it on or off", null, Combo(ShortcutCombos.AwakeKey))),
            SettingsChrome.Header("Each is off until switched on here: a key that answers a request or changes how the PC "
                                  + "sleeps, from anywhere, is something to choose, never something to discover. "
                                  + "Click a chord to record another; it needs Ctrl, Alt or Win. A chord another app "
                                  + "already holds cannot be registered."));
    }

    private FrameworkElement UsagePage()
    {
        var dollar = SettingsChrome.Caption("$");
        return Column(
            SettingsChrome.Header("What each provider has left is read by the usage meter, under the island's ⋯ and in the "
                                  + "tray menu."),
            QuotaCard(),
            SettingsChrome.Header("Codex and Copilot need none of this — both are read off this PC."),
            SettingsChrome.Card(
                // Titled alone, like the quiet flag: the field is wider than the switch
                // the caption column leaves room for.
                SettingsChrome.Row("Flag a session that has cost more than", null, SettingsChrome.Horizontal(dollar, _budget)),
                Note("Its cost chip turns amber and says so. It only flags — the session carries on. "
                     + "Claude Code only, at API prices. Empty is off.")));
    }

    private FrameworkElement ApprovalsPage()
    {
        var rules = SettingsChrome.SmallButton("Open Rules", () => Select(SettingsPage.Rules));
        var export = SettingsChrome.SmallButton("Export…", ExportDecisions);
        return Column(
            // On this page rather than Rules: it is the ledger read back, and the Rules
            // page with four rules has no room left under it.
            SettingsChrome.Card(SettingsChrome.CustomRow(_week)),
            SettingsChrome.Card(
                ToggleRow(SettingsToggles.Approvals[0]),
                ToggleRow(SettingsToggles.Approvals[1]),
                SettingsChrome.Row("Rules", "What AgentBar may answer on your behalf lives on its own page.", rules),
                SettingsChrome.Row("Export the record",
                                   "Every decision, with its time, the directory, what was asked and who answered — as a "
                                   + "spreadsheet you can hand to somebody who was not there.",
                                   SettingsChrome.Horizontal(_exportRange, export))),
            SettingsChrome.Header(@"Kept in %USERPROFILE%\.agentbar\decisions.jsonl, on this PC and sent nowhere; "
                                  + "`agentbar forget` empties it. It is also what a rule is offered from, so switching it "
                                  + "off means no prompt ever offers one. What a rule answers is written down either way."));
    }

    private FrameworkElement RulesPage()
    {
        var card = SettingsChrome.Card(SettingsChrome.CustomRow(_suggestions));
        _suggestionsCard = card;
        SyncSuggestionsCard();
        return Column(
            SettingsChrome.Card(ToggleRow(SettingsToggles.RulesEnabled)),
            SettingsChrome.Card(SettingsChrome.CustomRow(_rulesView)),
            card,
            SettingsChrome.Header("A rule answers a prompt the way you would have — and only what you wrote. An approving "
                                  + "rule names one directory, and the command is read again before it is answered: anything "
                                  + "chained, elevated, destructive, reaching off this PC, or touching how permission itself is "
                                  + @"set up always comes back to you. Kept in %USERPROFILE%\.agentbar\rules.json; "
                                  + "`agentbar rules` lists them."));
    }

    /// Everything that answers for you inside Claude Code, where AgentBar is never asked:
    /// what it decided itself, and the plugins that can. One vendor's page, because these
    /// are one vendor's mechanisms — the Agents page stays a list of every tool.
    private FrameworkElement ClaudeCodePage() => Column(
        SettingsChrome.Card(SettingsChrome.CustomRow(_answered)),
        SettingsChrome.Card(SettingsChrome.Row("Show other agents waiting, above Claude Code's prompt",
            "One line inside Claude Code while another session needs you, with a key to jump to it. Never answers it. "
            + "Needs the Claude Code mod.", _modBand)),
        _pluginsHost);

    // MARK: - Reload

    private void ReloadPages()
    {
        var d = SurfacePrefs.Shared;
        foreach (var (t, sw) in _toggles) sw.On = t.Get(d);
        _volume.Value = ExtrasPrefs.Read(d).SoundVolume;
        SettingsChrome.Select(_presentation, Presentations.Current(d));
        SyncPresentation();
        SettingsChrome.Select(_quiet, QuietWatch.Read(d));
        _autostart.On = Autostart.Enabled;
        _awakeShortcut.On = KeepAwakePrefs.Shortcut();
        foreach (var r in _recorders.Values) r.Reload();
        SyncQuota();
        _keepAwake.ShortcutText = KeyCombo.KeepAwake.Display;
        _budget.Text = SettingsChoices.BudgetField(SettingsChoices.Budget());
        if (_exportRange.SelectedIndex < 0) _exportRange.SelectedIndex = 2;
        _modBand.On = ModBandPrefs.IsOn();
        _rulesView.Reload();
        _suggestions.Reload();
        SyncSuggestionsCard();
        _week.Reload();
        _answered.Reload();
        _keepAwake.Reload();
        _awakeTriggers.Reload();
        _phone.Reload();
        SyncSoundControls();
        SyncSoundPack();
        SyncNotificationCaption();
        SyncAgents();
        _diagnostics.RefreshIfIdle();
        SettingsSlots.YourDayReload?.Invoke();
        SyncWhatsNew(markingSeen: Page == SettingsPage.WhatsNew && IsVisible);
    }

    private void SyncPresentation()
    {
        var p = Presentations.Current(SurfacePrefs.Shared);
        _presentationCaption.Text = p.Caption();
        // Which display the island lives on. Hidden unless there is an island to place.
        _displayRow.Visibility = p.ShowsIsland() ? Visibility.Visible : Visibility.Collapsed;
        if (!p.ShowsIsland()) return;
        if (_displayPicker is null)
        {
            _displayPicker = new DisplayPicker(ContentWidth - 80);
            _displayPicker.Changed += Changed;
            _displayRow.Children.Add(SettingsChrome.Title("Island on", 12.5));
            _displayRow.Children.Add(_displayPicker);
        }
        else
        {
            _displayPicker.Rebuild(ContentWidth - 80);
        }
    }

    private void SyncSoundControls()
    {
        var on = ExtrasPrefs.Read(SurfacePrefs.Shared).SoundsEnabled;
        _volume.IsEnabled = on;
        _volumeTest.IsEnabled = on;
    }

    /// Which cues are the person's, and which files were passed over and why. Re-read
    /// whenever the window comes forward, because the change it reports is made in
    /// Explorer, behind this window's back.
    private void SyncSoundPack()
    {
        if (_soundPackStatus is null) return;
        _soundPackStatus.Text = SettingsSeams.Extras.SoundPackSummary();
        _soundPackStatus.Visibility = _soundPackStatus.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void NotificationToggled(SettingsToggle t)
    {
        // A banner already on screen must not outlive the setting that allowed it.
        if (t.Id == ExtrasPrefs.Keys.NotifyApprovals && !t.Get(SurfacePrefs.Shared)) SettingsSeams.Extras.NotifyWithdrawAll();
        SyncNotificationCaption();
    }

    /// The caption says why nothing will appear when Windows is the reason; otherwise it
    /// says what the switches promise. The refusal has to *say* something: a switch with
    /// an unchanged caption is indistinguishable from a dead control.
    private void SyncNotificationCaption()
    {
        var d = SurfacePrefs.Shared;
        var any = ExtrasPrefs.Read(d).AnyNotification;
        var problem = any ? SettingsSeams.Extras.NotifyProblem() : null;
        _notifyCaption.Text = problem ?? ExtrasPrefs.NotifyCaption;
        _notifyCaption.Foreground = problem is null ? SettingsChrome.Secondary : DecisionsChrome.Caution;
        _notifySettings.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
        _notifyTest.IsEnabled = any && SettingsSeams.Extras.Available;
    }

    private void BudgetChanged()
    {
        if (_reloading) return;
        var shown = SettingsChoices.SetBudget(_budget.Text);
        if (_budget.Text != shown) _budget.Text = shown;
        Changed();
    }

    // MARK: - Actions

    /// Creates the folder if it is not there yet and opens it in Explorer. That is all it
    /// does: what goes in it is the person's.
    private void OpenSoundFolder()
    {
        var dir = ExtrasPrefs.SoundsFolder();
        try { Directory.CreateDirectory(dir); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            DecisionsChrome.Tell(this, "The folder could not be made", e.Message);
            return;
        }
        OpenUri(dir);
    }

    internal static void OpenUri(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    /// Writes the ledger out. A save dialog rather than a fixed path: this is the
    /// person's own record, and where it goes is their decision like everything else
    /// about it. CSV for a spreadsheet, or every field as JSON Lines for an auditor's
    /// tools; the range from the pop-up beside the button.
    private void ExportDecisions()
    {
        var all = DecisionLedger.Read();
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = "agentbar-approvals.csv",
            Filter = "Spreadsheet (CSV)|*.csv|Every field (JSON Lines)|*.jsonl",
            Title = all.Count == 0
                ? "Nothing has been decided yet — this writes the headings only."
                : $"{all.Count} decision{(all.Count == 1 ? "" : "s")} in decisions.jsonl",
        };
        if (dialog.ShowDialog(this) != true) return;
        SettingsChrome.TrySelected(_exportRange, out int? days);
        var since = DecisionLedger.Since(days);
        var rows = since is { } s ? all.Where(r => r.Ts >= s).ToList() : all;
        var text = dialog.FilterIndex == 2 || dialog.FileName.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)
            ? DecisionLedger.Jsonl(rows, $"AgentBar {UpdateChecker.Shared.CurrentVersion}", since,
                                   LedgerSeal.Shared.Verify(DecisionLedger.FileUrl))
            : DecisionLedger.Csv(rows);
        try { File.WriteAllText(dialog.FileName, text); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            DecisionsChrome.Tell(this, "The record was not written", e.Message);
        }
    }

    /// One rule, written in a sheet. A rule that comes back carrying an id already in the
    /// file replaces it; anything else is appended — `RuleSheet.Ask` saves it and says
    /// so out loud when the file refused it.
    private void AddRule(RuleText.Prefill prefill)
    {
        if (RuleSheet.Ask(this, prefill) is null) return;
        _rulesView.Reload();
        _suggestions.Reload();
        SyncSuggestionsCard();
        _week.Reload();
    }

    /// The suggestions' card only while there is a suggestion in it.
    private void SyncSuggestionsCard()
    {
        if (_suggestionsCard is not null)
            _suggestionsCard.Visibility = _suggestions.IsEmpty ? Visibility.Collapsed : Visibility.Visible;
    }

    /// From a pending approval card: the same sheet, already filled in with what is on
    /// screen. The person still presses the button — an offer is not consent, and this is
    /// the only difference between a rule and the count beside it.
    public void AddRuleFrom(RuleText.Prefill prefill)
    {
        ShowPage(SettingsPage.Rules);
        AddRule(prefill);
    }
}
