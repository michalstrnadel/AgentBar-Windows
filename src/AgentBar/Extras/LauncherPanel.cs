using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using AgentBar.Core.Agents;
using AgentBar.Core.Extras;
using AgentBar.Core.Sessions;

namespace AgentBar.Extras;

/// The launcher: a repo, an agent, a line of what you want, and Enter.
///
/// A third surface, and the only one the user summons rather than the app showing. It
/// takes no space until a keystroke (off until switched on), a menu click or an
/// `agentbar://new-task` link asks for it; it closes the moment it loses focus; and it
/// never appears on its own — the conditions rule 2 sets for anything beyond the tray
/// icon and the island. Everything it decides is `LauncherPanelState`; this only draws.
public sealed class LauncherPanel
{
    private readonly Func<IReadOnlyList<Session>> _sessions;
    private readonly Func<IEnumerable<Launcher.HistoryRecord>> _history;
    private readonly LauncherPanelState _state = new();
    private Window? _window;
    private TextBox _field = null!;
    private WrapPanel _projectRow = null!;
    private WrapPanel _agentRow = null!;
    private TextBlock _hint = null!;
    private bool _settingText;

    public LauncherPanel(Func<IReadOnlyList<Session>> sessions, Func<IEnumerable<Launcher.HistoryRecord>> history)
    {
        _sessions = sessions;
        _history = history;
    }

    public bool IsVisible => _window?.IsVisible == true;

    public void Toggle()
    {
        if (IsVisible) Close(); else Show(null);
    }

    /// The launcher, filled in or plain. Filled in and nothing more: Enter is still the
    /// person's, because the link that filled it may have come from any web page.
    public void Show(URLCommands.Prefill? prefill, string? handedFrom = null)
    {
        var find = LauncherRunner.Finder();
        var agents = Launcher.LaunchableAgents(find);
        if (agents.Count == 0)
        {
            // Nothing on this PC could be started. Saying so beats a panel whose buttons
            // all do nothing — and beats a beep, which says only no.
            Note(LauncherPanelState.NoAgentTitle, LauncherPanelState.NoAgentBody);
            return;
        }
        var projects = Launcher.RecentProjects(_sessions(), _history(), Directory.Exists);
        if (_window is null) Build();
        var text = _state.Show(prefill, handedFrom, IsVisible && _field.Text.Length > 0, projects, agents,
                               Environment.TickCount64 / 1000.0);
        if (text is not null)
        {
            _settingText = true;
            _field.Text = text;
            _field.CaretIndex = text.Length;
            _settingText = false;
        }
        Rebuild();
        PlaceOnActiveScreen();
        _window!.Show();
        _window.Activate();
        _field.Focus();
        Keyboard.Focus(_field);
    }

    public void Close() => _window?.Hide();

    private void Build()
    {
        _field = new TextBox
        {
            FontSize = 15,
            Padding = new Thickness(6, 4, 6, 4),
            MinWidth = 420,
            AcceptsReturn = false,
            ToolTip = "What should it do?",
        };
        _field.PreviewKeyDown += OnKey;
        _field.TextChanged += (_, _) =>
        {
            if (_settingText) return;
            _state.TextEdited();
            _hint.Text = _state.Hint();
        };
        _projectRow = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        _agentRow = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        _hint = new TextBlock { FontSize = 11, Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap, Opacity = 0.6 };
        var stack = new StackPanel { Margin = new Thickness(18) };
        stack.Children.Add(_field);
        stack.Children.Add(_projectRow);
        stack.Children.Add(_agentRow);
        stack.Children.Add(_hint);
        _window = new Window
        {
            Title = "AgentBar — New Task",
            Width = 460,
            SizeToContent = SizeToContent.Height,
            WindowStyle = WindowStyle.ToolWindow,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Topmost = true,
            Content = stack,
        };
        // Closing on blur is what makes it a launcher rather than a window: it is either
        // the thing you are doing or it is gone.
        _window.Deactivated += (_, _) => Close();
        _window.Closing += (_, e) => { e.Cancel = true; Close(); };
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.Enter:
                if (_state.Return(Environment.TickCount64 / 1000.0)) Start();
                else _hint.Text = _state.Hint();
                break;
            // The pills by keyboard: ↑ and ↓ walk the projects, Tab and Shift+Tab the
            // agents. The field keeps the focus, so typing carries on where it was.
            case Key.Up: _state.StepProject(-1); Sync(); break;
            case Key.Down: _state.StepProject(1); Sync(); break;
            case Key.Tab: _state.StepAgent(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1); Sync(); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Rebuild()
    {
        _projectRow.Children.Clear();
        _agentRow.Children.Clear();
        for (var i = 0; i < _state.Projects.Count; i++)
        {
            var index = i;
            var (project, cwd) = _state.Projects[i];
            _projectRow.Children.Add(Pill(project, cwd, () => _state.ChooseProject(index)));
        }
        if (_state.Projects.Count == 0)
            _projectRow.Children.Add(new TextBlock { Text = "No project yet — run any agent in a folder once", FontSize = 11, Opacity = 0.6 });
        for (var i = 0; i < _state.Agents.Count; i++)
        {
            var index = i;
            _agentRow.Children.Add(Pill(_state.Agents[i].Name, null, () => _state.ChooseAgent(index)));
        }
        Sync();
    }

    /// Six long project names in one row overflowed the panel; the middle of a name is the
    /// part least needed to tell it apart, and the tooltip has it all.
    private ToggleButton Pill(string title, string? tooltip, Action choose)
    {
        var b = new ToggleButton
        {
            Content = new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 100 },
            Margin = new Thickness(0, 0, 6, 0),
            Padding = new Thickness(8, 2, 8, 2),
            FontSize = 11,
            ToolTip = tooltip,
            Focusable = false,
        };
        b.Click += (_, _) => { choose(); Sync(); _field.Focus(); };
        return b;
    }

    private void Sync()
    {
        for (var i = 0; i < _projectRow.Children.Count; i++)
            if (_projectRow.Children[i] is ToggleButton t) t.IsChecked = i == _state.ChosenProject;
        for (var i = 0; i < _agentRow.Children.Count; i++)
            if (_agentRow.Children[i] is ToggleButton t) t.IsChecked = i == _state.ChosenAgent;
        _hint.Text = _state.Hint();
    }

    /// A third of the way down the screen the pointer is on, where a launcher belongs:
    /// high enough to read without covering what you were looking at.
    private void PlaceOnActiveScreen()
    {
        var area = SystemParameters.WorkArea;
        _window!.UpdateLayout();
        var height = double.IsNaN(_window.ActualHeight) || _window.ActualHeight == 0 ? 160 : _window.ActualHeight;
        _window.Left = area.Left + (area.Width - _window.Width) / 2;
        _window.Top = area.Top + area.Height / 3 - height / 2;
    }

    private void Start()
    {
        if (_state.Task(_field.Text) is not { } task) return;
        Close();
        // Off the UI thread: a process start can stall on a slow antivirus scan.
        Task.Run(() => LauncherRunner.Start(task)).ContinueWith(t =>
        {
            if (t.Result is Launcher.Outcome o && LauncherPanelState.Report(o) is { } words) Note(words.Title, words.Body);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private static void Note(string title, string body) =>
        MessageBox.Show(body, title, MessageBoxButton.OK, MessageBoxImage.Information);
}

/// Starting the task: `CreateProcess` directly, no shell in between.
public static class LauncherRunner
{
    public static Func<string, string?> Finder()
    {
        var env = Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>()
            .ToDictionary(e => (string)e.Key, e => e.Value as string, StringComparer.OrdinalIgnoreCase);
        return cli => Launcher.Resolve(cli, env, File.Exists);
    }

    public static Launcher.Outcome Start(Launcher.Task task)
    {
        if (Launcher.PlanFor(task, Finder()) is not { } plan) return Launcher.Outcome.NoCli;
        if (plan.Direct && Spawn(plan.Tool, plan.Arguments, task.Cwd)) return Launcher.Outcome.Started;
        // The honest fallback: a console opens where the work is, the command is on the
        // clipboard, and the caller says so out loud.
        Application.Current?.Dispatcher.Invoke(() =>
        {
            try { Clipboard.SetText(plan.Shell); } catch (System.Runtime.InteropServices.ExternalException) { }
        });
        Spawn("powershell.exe", "-NoLogo", task.Cwd);
        return Launcher.Outcome.Copied;
    }

    /// A console program started from a GUI app gets a console of its own — hosted by
    /// whichever terminal Windows is set to use (Windows Terminal on Windows 11).
    private static bool Spawn(string tool, string arguments, string cwd)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(tool, arguments)
            {
                UseShellExecute = false,
                WorkingDirectory = cwd,
                CreateNoWindow = false,
            });
            return p is not null;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or FileNotFoundException or DirectoryNotFoundException)
        {
            Debug.WriteLine("AgentBar: launch failed: " + e.Message);
            return false;
        }
    }
}
