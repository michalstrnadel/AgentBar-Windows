using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AgentBar.Core.Integration;
using AgentBar.Core.Settings;
using AgentBar.Core.Wiring;
using AgentBar.Decisions;
using AgentBar.Extras;
using AgentBar.Stores;
using AgentBar.Surfaces;

namespace AgentBar.Settings;

/// The Diagnostics page: what `Diagnostics` found, and the button that copies all of it
/// for a bug report. It shows **only what needs attention** (`DiagnosticsText`); the
/// copied report always carries every check.
///
/// Its own file rather than another method on `SettingsWindow` for the same reason
/// `DisplayPicker` is: a section that builds a variable number of rows and re-lays itself
/// out is not a switch.
public sealed class DiagnosticsView : UserControl
{
    private readonly TextBlock _summary = SettingsChrome.Caption("");
    private readonly Button _copy;
    private readonly Button _recheck;
    private readonly Button _test;
    private readonly TextBlock _testResult = SettingsChrome.Caption("");
    private readonly StackPanel _rows = new();
    private IReadOnlyList<Diagnostics.Check> _checks = Array.Empty<Diagnostics.Check>();
    private bool _running;
    private bool _ranOnce;

    public DiagnosticsView()
    {
        _copy = SettingsChrome.SmallButton("Copy report", CopyReport);
        _copy.ToolTip = DiagnosticsText.CopyTip;
        _recheck = SettingsChrome.SmallButton("Re-check", Refresh);
        _test = SettingsChrome.SmallButton("Test an approval", SelfTest);
        _test.ToolTip = DiagnosticsText.TestTip;
        _testResult.TextWrapping = TextWrapping.Wrap;
        _testResult.Visibility = Visibility.Collapsed;
        _testResult.Margin = new Thickness(0, 8, 0, 0);
        _summary.TextTrimming = TextTrimming.CharacterEllipsis;

        var header = SettingsChrome.Line(_summary, SettingsChrome.Horizontal(_test, _recheck, _copy));
        var stack = new StackPanel();
        stack.Children.Add(header);
        stack.Children.Add(_testResult);
        _rows.Margin = new Thickness(0, 10, 0, 0);
        stack.Children.Add(_rows);
        Content = stack;
    }

    /// Runs the checks the first time the page is looked at, and again on Re-check.
    public void RefreshIfIdle()
    {
        if (!_ranOnce) Refresh();
    }

    /// Re-runs the checks. Off the UI thread: the node probe can shell out, which is
    /// hundreds of milliseconds, and a Settings window that hangs while opening is its
    /// own bug report.
    public void Refresh()
    {
        if (_running) return;
        _running = true;
        _ranOnce = true;
        _summary.Text = "Checking…";
        _summary.Foreground = SettingsChrome.Secondary;
        _copy.IsEnabled = false;
        var version = UpdateChecker.Shared.CurrentVersion;
        Task.Run(() => Diagnostics.Run(probes: DecisionWiring.Probes(version))).ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            _running = false;
            _copy.IsEnabled = true;
            Apply(t.IsCompletedSuccessfully ? t.Result : new List<Diagnostics.Check>
            {
                new("diagnostics.run", "Diagnostics", Diagnostics.Status.Fail) { Detail = t.Exception?.GetBaseException().Message },
            });
        }), TaskScheduler.Default);
    }

    public void Apply(IReadOnlyList<Diagnostics.Check> found)
    {
        _checks = found;
        var s = DiagnosticsText.Summarise(found);
        _summary.Text = s.Text;
        _summary.Foreground = s.Broken ? DecisionsChrome.Deny : SettingsChrome.Secondary;
        _rows.Children.Clear();
        foreach (var check in s.Shown) _rows.Children.Add(Row(check));
        if (s.More is { } more)
        {
            var t = SettingsChrome.Caption(more);
            t.Foreground = DecisionsChrome.Quiet;
            _rows.Children.Add(t);
        }
    }

    private FrameworkElement Row(Diagnostics.Check check)
    {
        var fail = check.Status == Diagnostics.Status.Fail;
        var dot = new TextBlock
        {
            Text = fail ? "✕" : "!",
            FontWeight = FontWeights.Bold,
            FontSize = 11,
            Width = 14,
            Foreground = fail ? DecisionsChrome.Deny : DecisionsChrome.Caution,
        };
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = check.Title, FontSize = 11.5, FontWeight = FontWeights.Medium, Foreground = SettingsChrome.Text });
        // The detail says what is wrong; the fix says what to do. Both, or the row is
        // just a nicer way of saying "something is broken".
        if (check.Detail is { } detail) text.Children.Add(Wrapped(detail, SettingsChrome.Secondary));
        if (check.Fix is { } fix) text.Children.Add(Wrapped("→ " + fix, DecisionsChrome.Quiet));

        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(dot, Dock.Left);
        row.Children.Add(dot);
        // A fix AgentBar can carry out itself gets a button, and only then: the three
        // things the app already does at launch, offered on demand.
        if (check.Repair is { } repair)
        {
            var button = SettingsChrome.SmallButton(repair.Title(), () => { });
            button.Click += (_, _) => Fix(button, repair);
            button.VerticalAlignment = VerticalAlignment.Top;
            button.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(button, Dock.Right);
            row.Children.Add(button);
        }
        row.Children.Add(text);
        return row;
    }

    private static TextBlock Wrapped(string s, System.Windows.Media.Brush colour) => new()
    {
        Text = s, FontSize = 10.5, Foreground = colour, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0),
    };

    /// Does the thing the row's sentence describes, then re-checks — because the answer
    /// to "did that work" is the same report, and saying so is the whole point of a
    /// button here.
    private void Fix(Button sender, Diagnostics.Repair repair)
    {
        if (_running) return;
        var was = sender.Content;
        sender.IsEnabled = false;
        sender.Content = "Fixing…";
        Task.Run(() => Diagnostics.Apply(repair)).ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            var problems = t.IsCompletedSuccessfully ? t.Result : new[] { t.Exception?.GetBaseException().Message ?? "failed" };
            sender.Content = problems.Count == 0 ? was : "Could not";
            sender.ToolTip = problems.Count == 0 ? null : string.Join("\n", problems);
            sender.IsEnabled = true;
            // What did not happen, in the words the pass logged it with: "Could not"
            // alone sends somebody to the event log to find out.
            if (problems.Count > 0) DecisionsChrome.Tell(this, $"{repair.Title()} did not finish", string.Join("\n", problems));
            Refresh();
        }), TaskScheduler.Default);
    }

    /// The one check that does not read a file and reason about it: it raises a real
    /// approval through the real hook and waits for the human to answer it. Every other
    /// row can pass while the thing they describe has never actually run.
    private void SelfTest()
    {
        _test.IsEnabled = false;
        _test.Content = "Answer it…";
        _testResult.Text = DiagnosticsText.TestWaiting;
        _testResult.Foreground = SettingsChrome.Secondary;
        _testResult.Visibility = Visibility.Visible;
        ApprovalSelfTest.Run().ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            var outcome = t.IsCompletedSuccessfully ? t.Result : new ApprovalSelfTest.Outcome.Failed(t.Exception?.GetBaseException().Message ?? "");
            _test.IsEnabled = true;
            _test.Content = "Test an approval";
            _testResult.Text = outcome.Line;
            _testResult.Foreground = outcome is ApprovalSelfTest.Outcome.Answered ? SettingsChrome.Secondary : DecisionsChrome.Caution;
        }), TaskScheduler.Default);
    }

    private void CopyReport()
    {
        try { Clipboard.SetText(Diagnostics.Report(_checks, UpdateChecker.Shared.CurrentVersion)); }
        catch (System.Runtime.InteropServices.COMException) { return; }
        var was = _copy.Content;
        _copy.Content = "Copied";
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        timer.Tick += (_, _) => { timer.Stop(); _copy.Content = was; };
        timer.Start();
    }
}
