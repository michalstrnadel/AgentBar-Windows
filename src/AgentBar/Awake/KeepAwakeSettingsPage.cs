using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using AgentBar.Core.Awake;
using AgentBar.Surfaces;

namespace AgentBar.Awake;

/// Settings ▸ Keep Awake. One switch that says what it is doing, the mode it starts, and
/// — in a second card — what happens while it is on. Rows that would only say "nothing
/// to see" are hidden until they have something to say. When it starts or pauses by
/// itself lives on its own page (`KeepAwakeTriggersPage`). The Settings window hosts it.
public sealed class KeepAwakeSettingsPage : UserControl
{
    /// Fired after a control wrote a preference.
    public event Action? Changed;

    /// How the host's Keep Awake shortcut reads ("Ctrl+Alt+Win+K"), for the header; null
    /// until the host registers one.
    public string? ShortcutText { get; set; }

    private readonly AwakeSwitch onBox;
    private readonly TextBlock statusRow = new()
    {
        FontSize = 11.5,
        Foreground = SettingsChrome.Secondary,
        TextTrimming = TextTrimming.CharacterEllipsis,
        Margin = new Thickness(0, 3, 0, 0),
    };
    private readonly ComboBox modePopup;
    private readonly TimeField untilPicker = new();
    private readonly FrameworkElement untilRow;
    private readonly AwakeSwitch displayBox;
    private readonly AwakeSwitch keyboardBox;
    private readonly FrameworkElement keyboardRow;
    private readonly AwakeSwitch lockBox;
    private readonly ComboBox lockPopup;
    private readonly FrameworkElement lockRow;
    private readonly AwakeSwitch nudgeBox;
    private readonly TextBlock header = SettingsChrome.Header("");
    private readonly AwakeSwitch lidBox;
    private readonly FrameworkElement lidRow;
    private readonly TextBlock lidStatus = SettingsChrome.Caption("");
    private readonly Button restoreButton;
    private readonly FrameworkElement lidStatusRow;
    private bool reloading;

    public KeepAwakeSettingsPage()
    {
        onBox = SettingsChrome.Toggle("Keep this PC awake", ToggleOn);
        modePopup = SettingsChrome.Popup(KeepAwakeChoices.All.Select(c => (c.Title(KeepAwakePrefs.UntilMinutes()), c)), ModeChanged);
        untilPicker.Changed += UntilChanged;

        displayBox = SettingsChrome.Toggle("Keep the screen on", () =>
        {
            KeepAwake.Shared.SetKeepDisplayOn(displayBox!.On);
            AfterChange();
        });
        keyboardBox = SettingsChrome.Toggle("Keyboard light off while you're away", () =>
        {
            KeepAwakePrefs.SetKeyboardDark(keyboardBox!.On);
            AfterChange();
        });
        keyboardRow = SettingsChrome.Row("Keyboard light off while you're away",
                                      "Dark 30 seconds after your last keystroke, lit again at the next.", keyboardBox);
        lockBox = SettingsChrome.Toggle("Lock the screen when you leave", () =>
        {
            KeepAwakePrefs.SetLockWhenAway(lockBox!.On);
            AfterChange();
        });
        lockPopup = SettingsChrome.Popup(KeepAwakePrefs.LockChoices.Select(m => ($"After {m} min", m)), () =>
        {
            if (reloading) return;
            KeepAwakePrefs.SetLockMinutes(SettingsChrome.Selected<int>(lockPopup!));
            AfterChange();
        });
        lockRow = SettingsChrome.Row("Lock the screen when you leave", "Agents keep working; the locked screen may turn off.",
                                  SettingsChrome.Horizontal(lockPopup, lockBox));
        nudgeBox = SettingsChrome.Toggle("Stay available in chat apps", () =>
        {
            // Windows needs no permission to move the pointer (macOS asks for
            // Accessibility), so there is no grant row here.
            KeepAwakePrefs.SetNudge(nudgeBox!.On);
            AfterChange();
        });
        lidBox = SettingsChrome.Toggle("Stay awake with the lid closed", () =>
        {
            KeepAwake.Shared.SetLid(lidBox!.On);
            Reload();
            Changed?.Invoke();
        });
        lidRow = SettingsChrome.Row("Stay awake with the lid closed",
                                 "Ends with Keep Awake or after 12 hours. Asks for permission only where a policy requires it.",
                                 lidBox);
        restoreButton = SettingsChrome.SmallButton("Restore Lid Action…", () => LidSleep.Shared.RestoreLeftover(_ => Reload()));
        lidStatusRow = SettingsChrome.CustomRow(SettingsChrome.Line(lidStatus, restoreButton));

        // The switch's row: the status line in place of a subtitle, so the answer to "is
        // it on, and why" sits right under the question.
        var text = new StackPanel();
        text.Children.Add(SettingsChrome.Title("Keep this PC awake", 13.5, FontWeights.Medium));
        text.Children.Add(statusRow);
        untilRow = SettingsChrome.Row("Until", untilPicker);

        var page = new StackPanel();
        page.Children.Add(SettingsChrome.Card(
            SettingsChrome.CustomRow(SettingsChrome.Line(text, onBox), 56),
            SettingsChrome.Row("Mode", modePopup),
            untilRow));
        page.Children.Add(SettingsChrome.Card(
            SettingsChrome.Row("Keep the screen on", "Off: the screen turns off and locks as usual; the PC keeps working.", displayBox),
            keyboardRow,
            lockRow,
            SettingsChrome.Row("Stay available in chat apps", "Keeps Teams and Slack from showing you Away.", nudgeBox),
            lidRow,
            lidStatusRow));
        page.Children.Add(header);
        Content = page;
        // Follows Keep Awake only while shown, so a closed Settings window holds no listener.
        Loaded += (_, _) =>
        {
            KeepAwake.Shared.Changed += Reload;
            Reload();
        };
        Unloaded += (_, _) => KeepAwake.Shared.Changed -= Reload;
    }

    /// Re-reads everything; called whenever the window is shown or refreshed.
    public void Reload()
    {
        reloading = true;
        try
        {
            var k = KeepAwake.Shared;
            onBox.On = k.IsOn;
            statusRow.Text = k.IsOn ? k.Decision.Reason : "Off — the PC sleeps as usual.";

            var untilMinutes = KeepAwakePrefs.UntilMinutes();
            for (var i = 0; i < KeepAwakeChoices.All.Length; i++)
                ((ComboBoxItem)modePopup.Items[i]).Content = KeepAwakeChoices.All[i].Title(untilMinutes);
            var shown = k.CurrentChoice ?? KeepAwakePrefs.LastChoice();
            SettingsChrome.Select(modePopup, shown);
            SettingsChrome.Show(untilRow, shown == KeepAwakeChoice.UntilTime);
            untilPicker.Minutes = untilMinutes;

            header.Text = "Quickest: the cup in the island's footer; right-click it for every mode"
                + (KeepAwakePrefs.Shortcut() && ShortcutText is { } chord ? $", or press {chord} anywhere." : ".");
            var s = KeepAwakePrefs.Settings();
            displayBox.On = s.KeepDisplayOn;
            keyboardBox.On = KeepAwakePrefs.KeyboardDark();
            // No keyboard backlight Windows lets an app reach (`KeyboardLight`).
            SettingsChrome.Show(keyboardRow, KeyboardLight.IsAvailable);
            lockBox.On = s.LockWhenAway;
            SettingsChrome.Select(lockPopup, (int)(s.LockAfter / 60));
            lockPopup.IsEnabled = s.LockWhenAway;
            SettingsChrome.Show(lockRow, ScreenLock.Shared.CanLock);
            nudgeBox.On = s.Nudge;

            var lid = LidSleep.Shared;
            // A desktop has no lid to keep open.
            var hasLid = LidSleep.IsAvailable;
            SettingsChrome.Show(lidRow, hasLid);
            lidBox.On = KeepAwakePrefs.Lid() || lid.IsOn;
            var note = "";
            var leftover = hasLid && lid.HasLeftover;
            if (!hasLid) note = "";
            else if (leftover) note = "Closing the lid still does nothing, left from an earlier session.";
            else if (lid.SleepOffElsewhere) note = "Closing the lid does nothing on this PC (Power Options), so it already stays awake closed.";
            else if (lid.IsStarting) note = "Waiting for permission…";
            else if (lid.IsOn) note = "On — a closed PC stays awake until the mode ends.";
            else if (lid.Interrupted) note = "Turned off by Power Options or another app, which changed what closing the lid does. Switch it on again to resume.";
            else if (lid.LastError.Length > 0) note = $"Not started: {lid.LastError}.";
            lidStatus.Text = note;
            // Only ours is offered for undoing: "Do nothing" somebody chose in Power
            // Options is their setting.
            restoreButton.Visibility = leftover ? Visibility.Visible : Visibility.Collapsed;
            SettingsChrome.Show(lidStatusRow, note.Length > 0);
        }
        finally
        {
            reloading = false;
        }
    }

    // MARK: - Actions

    private void ToggleOn()
    {
        if (onBox.On) KeepAwake.Shared.Start(KeepAwakePrefs.LastChoice()); else KeepAwake.Shared.Stop();
        Reload();
    }

    /// Picking a mode starts it if Keep Awake is on, and only makes it the one the switch
    /// starts if it is off — a pop-up is not a place to switch things on.
    private void ModeChanged()
    {
        if (reloading || !SettingsChrome.TrySelected<KeepAwakeChoice>(modePopup, out var c)) return;
        if (KeepAwake.Shared.IsOn) KeepAwake.Shared.Start(c); else KeepAwakePrefs.SetLastChoice(c);
        Reload();
        Changed?.Invoke();
    }

    private void UntilChanged()
    {
        if (reloading) return;
        KeepAwakePrefs.SetUntilMinutes(untilPicker.Minutes);
        // A running "until" mode keeps the deadline it was started with: changing the
        // default should not quietly move a promise already made.
        Reload();
        Changed?.Invoke();
    }

    private void AfterChange()
    {
        if (reloading) return;
        KeepAwake.Shared.SettingsChanged();
        Reload();
        Changed?.Invoke();
    }
}
