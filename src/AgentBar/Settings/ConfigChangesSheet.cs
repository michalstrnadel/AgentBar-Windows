using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using AgentBar.Core.Settings;
using AgentBar.Core.Wiring;
using AgentBar.Decisions;
using AgentBar.Surfaces;

namespace AgentBar.Settings;

/// The sheet that shows what AgentBar wrote into an agent's settings, line by line
/// (`ConfigChanges` has its words). A dialog, not a window of its own, for the reason
/// `RuleSheet` is one: it is opened by a click in a window the person already has open
/// (Settings ▸ Agents, or the welcome window), it is modal to that window, and it is
/// gone when it is dismissed. There is deliberately no version of this that appears on
/// its own — a launch that rewrote a file backs it up and records it, and waits to be
/// asked.
public sealed class ConfigChangesSheet : Window
{
    private const double Inner = 580;

    private readonly ConfigChanges.Mode _mode;
    private readonly ComboBox _picker = new() { Width = Inner, IsEnabled = false };
    private readonly TextBlock _caption = SettingsChrome.Caption("");
    private readonly Button _reveal;
    private readonly Button _writeNow;
    private readonly Button _done;
    private readonly Button? _apply;
    private readonly TextBlock _empty = new() { FontSize = 12, Foreground = SettingsChrome.Secondary, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly RichTextBox _text = new()
    {
        IsReadOnly = true,
        Height = 280,
        Width = Inner,
        FontFamily = MarkdownView.Mono,
        FontSize = 11,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };
    private List<ConfigChanges.Entry> _entries = new();
    private bool _applied;

    /// Shows the sheet modal to `owner`'s window. True only when a `Toggle` was applied.
    public static bool Present(DependencyObject? owner, ConfigChanges.Mode mode)
    {
        var sheet = new ConfigChangesSheet(mode)
        {
            Owner = owner is null ? null : GetWindow(owner),
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        };
        sheet.Load();
        sheet.ShowDialog();
        return sheet._applied;
    }

    private ConfigChangesSheet(ConfigChanges.Mode mode)
    {
        _mode = mode;
        var (title, blurb) = ConfigChanges.Heading(mode);
        Title = title;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;

        _picker.Items.Add("Looking…");
        _picker.SelectedIndex = 0;
        _picker.SelectionChanged += (_, _) => Pick();
        _caption.TextWrapping = TextWrapping.Wrap;
        _reveal = SettingsChrome.SmallButton("Show in Explorer", Reveal);
        _reveal.Visibility = Visibility.Collapsed;
        // A diff is read column by column, so lines never wrap: a long hook command
        // scrolls sideways instead of folding into something that no longer lines up.
        _text.Document.PageWidth = 4000;

        _writeNow = new Button { Content = "Write it now", Padding = new Thickness(12, 3, 12, 3), Visibility = Visibility.Collapsed,
                                 ToolTip = "Runs the installer now, as a launch would. Each file is backed up first." };
        _writeNow.Click += (_, _) => Write();
        _done = new Button { Content = "Done", Padding = new Thickness(16, 3, 16, 3), IsDefault = mode is ConfigChanges.Mode.All, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        _done.Click += (_, _) => Close();
        var buttons = new DockPanel { Width = Inner, Margin = new Thickness(0, 4, 0, 0) };
        DockPanel.SetDock(_writeNow, Dock.Left);
        buttons.Children.Add(_writeNow);
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(_done);
        if (mode is ConfigChanges.Mode.Toggle t)
        {
            // The change is the default button; walking away is Escape.
            _done.Content = "Cancel";
            _apply = new Button { Content = ConfigChanges.ApplyTitle(t), Padding = new Thickness(16, 3, 16, 3), IsDefault = true,
                                  IsEnabled = false, Margin = new Thickness(8, 0, 0, 0) };   // until the preview is in
            _apply.Click += (_, _) => ApplyToggle(t);
            right.Children.Add(_apply);
        }
        buttons.Children.Add(right);

        var captionRow = new DockPanel { Width = Inner };
        DockPanel.SetDock(_reveal, Dock.Right);
        captionRow.Children.Add(_reveal);
        captionRow.Children.Add(_caption);

        var form = new StackPanel { Margin = new Thickness(20) };
        form.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = SettingsChrome.Text });
        form.Children.Add(new TextBlock { Text = blurb, FontSize = 11.5, Foreground = SettingsChrome.Secondary, TextWrapping = TextWrapping.Wrap, Width = Inner, Margin = new Thickness(0, 6, 0, 14) });
        foreach (var e in new FrameworkElement[] { _picker, captionRow, _empty, _text, buttons })
        {
            e.Margin = new Thickness(0, 0, 0, 10);
            form.Children.Add(e);
        }
        Content = form;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } };
    }

    /// The preview runs the installer's own pass, which can probe for node — off the UI
    /// thread, with the picker saying so meanwhile.
    private void Load(string? selecting = null)
    {
        Task<IReadOnlyList<ConfigBackup.Record>> preview = _mode is ConfigChanges.Mode.Toggle t
            ? HookInstaller.Preview(t.Agent, t.Wire)
            : HookInstaller.Preview();
        preview.ContinueWith(task => Dispatcher.BeginInvoke(() =>
        {
            var pending = task.IsCompletedSuccessfully ? task.Result : Array.Empty<ConfigBackup.Record>();
            if (_mode is ConfigChanges.Mode.Toggle tg)
            {
                ShowEntries(ConfigChanges.Entries(pending.Where(r => r.Agent == tg.Agent), Array.Empty<ConfigBackup.Record>()), selecting);
                if (_apply is not null) _apply.IsEnabled = true;
            }
            else
            {
                ShowEntries(ConfigChanges.Entries(pending, ConfigBackup.Recent()), selecting);
            }
        }), TaskScheduler.Default);
    }

    private void ShowEntries(List<ConfigChanges.Entry> found, string? selecting)
    {
        _entries = found;
        _picker.Items.Clear();
        _writeNow.Visibility = ConfigChanges.ShowsWriteNow(_mode, found) ? Visibility.Visible : Visibility.Collapsed;
        if (found.Count == 0)
        {
            _picker.Items.Add("Nothing to show");
            _picker.SelectedIndex = 0;
            _picker.IsEnabled = false;
            _caption.Text = "";
            _reveal.Visibility = Visibility.Collapsed;
            _empty.Text = ConfigChanges.EmptyText(_mode);
            _empty.Visibility = Visibility.Visible;
            _text.Visibility = Visibility.Collapsed;
            return;
        }
        _empty.Visibility = Visibility.Collapsed;
        _text.Visibility = Visibility.Visible;
        _picker.IsEnabled = true;
        foreach (var e in found) _picker.Items.Add(ConfigChanges.Title(e, DateTimeOffset.Now));
        var i = selecting is null ? 0 : Math.Max(0, found.FindIndex(e => e.Record.Path == selecting));
        _picker.SelectedIndex = i;
        Pick();
    }

    private void Pick()
    {
        var i = _picker.SelectedIndex;
        if (i < 0 || i >= _entries.Count) return;
        var entry = _entries[i];
        _caption.Text = ConfigChanges.Caption(entry, _mode);
        _reveal.Visibility = !entry.Pending && entry.Record.Backup is { } b && File.Exists(b) ? Visibility.Visible : Visibility.Collapsed;
        _text.Document = Colored(entry.Record.Diff);
    }

    /// `diff -u`, coloured the way every terminal colours it. The text stays plain
    /// underneath, so a copy out of this view pastes as a patch.
    private static FlowDocument Colored(string diff)
    {
        var doc = new FlowDocument { PageWidth = 4000, FontFamily = MarkdownView.Mono, FontSize = 11, PagePadding = new Thickness(6) };
        foreach (var line in diff.Split('\n'))
        {
            var tone = ConfigChanges.Tone(line);
            var p = new Paragraph(new Run(line)) { Margin = new Thickness(0) };
            p.Foreground = tone switch
            {
                ConfigChanges.DiffTone.Header => SettingsChrome.Text,
                ConfigChanges.DiffTone.Hunk => SettingsChrome.Frozen(Color.FromRgb(0x00, 0x7A, 0xFF)),
                ConfigChanges.DiffTone.Added => DecisionsChrome.Allow,
                ConfigChanges.DiffTone.Removed => DecisionsChrome.Deny,
                ConfigChanges.DiffTone.Note => DecisionsChrome.Quiet,
                _ => SettingsChrome.Secondary,
            };
            if (tone == ConfigChanges.DiffTone.Header) p.FontWeight = FontWeights.SemiBold;
            doc.Blocks.Add(p);
        }
        return doc;
    }

    private void Reveal()
    {
        var i = _picker.SelectedIndex;
        if (i < 0 || i >= _entries.Count || _entries[i].Record.Backup is not { } backup) return;
        try { System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{backup}\""); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    /// The same pass a launch runs, on demand, then the sheet reads itself again.
    private void Write()
    {
        var i = _picker.SelectedIndex;
        var path = i >= 0 && i < _entries.Count ? _entries[i].Record.Path : null;
        _writeNow.IsEnabled = false;
        _writeNow.Content = "Writing…";
        Task.Run(() => HookInstaller.InstallNow()).ContinueWith(_ => Dispatcher.BeginInvoke(() =>
        {
            _writeNow.IsEnabled = true;
            _writeNow.Content = "Write it now";
            Load(path);
        }), TaskScheduler.Default);
    }

    /// Saves the choice and makes the change, then closes. A failure is said in the
    /// sheet rather than swallowed, and the switch goes back.
    private void ApplyToggle(ConfigChanges.Mode.Toggle t)
    {
        if (_apply is null) return;
        _apply.IsEnabled = false;
        _done.IsEnabled = false;
        _apply.Content = ConfigChanges.ApplyTitle(t, busy: true);
        HookInstaller.SetWired(t.Agent, t.Wire).ContinueWith(task => Dispatcher.BeginInvoke(() =>
        {
            var error = task.IsCompletedSuccessfully ? task.Result : task.Exception?.GetBaseException().Message;
            if (error is not null)
            {
                _done.IsEnabled = true;
                _apply.Content = ConfigChanges.ApplyTitle(t);
                _apply.IsEnabled = true;
                _empty.Text = error;
                _empty.Visibility = Visibility.Visible;
                return;
            }
            _applied = true;
            Close();
        }), TaskScheduler.Default);
    }
}
