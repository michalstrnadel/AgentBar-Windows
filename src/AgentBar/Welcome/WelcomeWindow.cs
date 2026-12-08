using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AgentBar.Core.Blast;
using AgentBar.Core.Home;
using AgentBar.Core.Settings;
using AgentBar.Core.Surfaces;
using AgentBar.Core.Wiring;
using AgentBar.Island;
using AgentBar.Settings;
using AgentBar.Surfaces;

namespace AgentBar.Welcome;

/// The first-run window, and from the menu the Appearance window (macOS `WelcomeWindow`):
/// where AgentBar shows itself, which display the island lives on, what the island says
/// about today, the icon's colours, which agents got wired, and a request to answer
/// before any agent asks.
///
/// It opens on the launch that greets a new install and when the person asks for it, and
/// never on a `--background` launch (a hook relaunching the app) — `WelcomeFlow`.
/// Every choice it makes is stored at once and announced with `SurfacePrefs.NotifyChanged`,
/// so the surfaces change while the window is still up.
public sealed class WelcomeWindow : Window
{
    private static WelcomeWindow? _shared;
    public static WelcomeWindow Shared => _shared ??= new WelcomeWindow();

    private const double ContentWidth = 520;
    private const double RowWidth = ContentWidth - 40;

    private readonly TextBlock _headline = SettingsChrome.Title("", 17, FontWeights.SemiBold);
    private readonly PresentationPreview _preview = new();
    private readonly RadioButton[] _modes;
    private readonly TextBlock _modeCaption = Wrapped("");
    private readonly StackPanel _displayRow = new();
    private readonly TextBlock _displayCaption = Wrapped("");
    private DisplayPicker? _displayPicker;
    private readonly StackPanel _todayRow = new();
    private readonly CheckBox _todayTotal = new() { Content = "The day's total" };
    private readonly CheckBox _todayBars = new() { Content = "A bar per session" };
    private readonly TextBlock _todayCaption = Wrapped("");
    private readonly RadioButton _agentColours = new() { Content = "Each agent's colours", GroupName = "colour" };
    private readonly RadioButton _systemColour = new() { Content = "Follow the taskbar", GroupName = "colour" };
    private readonly TextBlock _wired = Wrapped("");
    private readonly Button _changes;
    private readonly Button _try;
    private readonly TextBlock _tryCaption = Wrapped(WelcomeFlow.TryIdle);
    private readonly CheckBox _showOnLaunch = new() { Content = "Show this window on launch" };
    private readonly Button _quit = new() { Content = "Quit", MinWidth = 80 };
    private bool _reloading;

    private WelcomeWindow()
    {
        Width = ContentWidth + SystemParameters.VerticalScrollBarWidth;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = true;

        _modes = Presentations.All.Select(p =>
        {
            var r = new RadioButton { Content = p.Title(), GroupName = "presentation", Margin = new Thickness(0, 0, 16, 0) };
            r.Checked += (_, _) => PickMode(p);
            return r;
        }).ToArray();
        _todayTotal.Click += (_, _) => TodayChanged();
        _todayBars.Click += (_, _) => TodayChanged();
        _agentColours.Checked += (_, _) => PickColour(system: false);
        _systemColour.Checked += (_, _) => PickColour(system: true);
        _showOnLaunch.Click += (_, _) => WelcomeFlow.SetShowOnLaunch(SurfacePrefs.Shared, _showOnLaunch.IsChecked == true);
        _changes = SettingsChrome.SmallButton("See what changed…", () => ConfigChangesSheet.Present(this, ConfigChanges.Mode.Everything));
        _try = SettingsChrome.SmallButton("Try an approval", TryApproval);
        _quit.Click += (_, _) => Application.Current.Shutdown();
        var close = new Button { Content = "Close", MinWidth = 80, IsDefault = true, Margin = new Thickness(8, 0, 0, 0) };
        close.Click += (_, _) => Close();

        var stack = new StackPanel { Margin = new Thickness(20) };
        stack.Children.Add(Section(Header()));
        stack.Children.Add(Section(_preview));
        var modes = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var r in _modes) modes.Children.Add(r);
        stack.Children.Add(Section(modes, _modeCaption));

        _displayRow.Children.Add(SettingsChrome.Title("Island on", 12.5));
        _displayRow.Children.Add(_displayCaption);
        stack.Children.Add(Section(_displayRow));

        _todayRow.Children.Add(SettingsChrome.Title("Under the island's sessions", 12.5));
        _todayRow.Children.Add(SettingsChrome.Horizontal(_todayTotal, _todayBars));
        _todayRow.Children.Add(_todayCaption);
        stack.Children.Add(Section(_todayRow));

        stack.Children.Add(Section(SettingsChrome.Title("Icon colours", 12.5),
                                   SettingsChrome.Horizontal(_agentColours, _systemColour)));
        stack.Children.Add(Section(_wired, SettingsChrome.Horizontal(_changes)));
        stack.Children.Add(Section(SettingsChrome.Horizontal(_try), _tryCaption));

        var buttons = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 4, 0, 0) };
        DockPanel.SetDock(_quit, Dock.Left);
        buttons.Children.Add(_quit);
        DockPanel.SetDock(close, Dock.Right);
        buttons.Children.Add(close);
        stack.Children.Add(Section(_showOnLaunch));

        // The sections scroll; Quit and Close stay pinned under them. Picking the island
        // adds two sections, and on a 768-pixel screen the window used to grow past the
        // taskbar with its buttons out of reach.
        var footer = new Border
        {
            Padding = new Thickness(20, 12, 20, 16),
            BorderThickness = new Thickness(0, 1, 0, 0),
            BorderBrush = System.Windows.SystemColors.ControlLightBrush,
            Child = buttons,
        };
        buttons.Margin = new Thickness(0);
        stack.Margin = new Thickness(20, 20, 20, 4);
        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(new ScrollViewer
        {
            Content = stack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        });
        Content = root;
        FitToWorkArea();
        SizeChanged += (_, _) => FitToWorkArea();

        // The install pass reports late; the line and the changes button fill in then.
        HookInstaller.Finished += () => Dispatcher.BeginInvoke(RefreshWired);
        DemoApproval.Shared.OnFinish = how => Dispatcher.BeginInvoke(() => DemoFinished(how));
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } };
        Closing += (_, e) =>
        {
            // Kept for the next Appearance… click; the app has no main window to fall back to.
            e.Cancel = true;
            Hide();
        };
    }

    /// Never taller than the work area, and never hanging below it: the window grows
    /// downward when a section appears, so its top moves up as far as that needs.
    private void FitToWorkArea()
    {
        var work = SystemParameters.WorkArea;
        MaxHeight = Math.Max(240, work.Height - 24);
        if (!IsLoaded || double.IsNaN(Top)) return;
        var overflow = Top + ActualHeight - (work.Bottom - 12);
        if (overflow > 0) Top = Math.Max(work.Top + 12, Top - overflow);
    }

    /// `firstRun` is the launch that greets a new install; otherwise this is the
    /// Appearance window and does not greet anybody.
    public void ShowWindow(bool firstRun)
    {
        Title = WelcomeFlow.WindowTitle(firstRun);
        _headline.Text = WelcomeFlow.Headline(firstRun);
        _quit.Visibility = firstRun ? Visibility.Visible : Visibility.Collapsed;
        Reload();
        RefreshWired();
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private FrameworkElement Header()
    {
        var text = new StackPanel { Width = RowWidth };
        text.Children.Add(_headline);
        var body = Wrapped(WelcomeFlow.Body);
        body.Margin = new Thickness(0, 4, 0, 0);
        text.Children.Add(body);
        return text;
    }

    private void Reload()
    {
        _reloading = true;
        try
        {
            var d = SurfacePrefs.Shared;
            var p = Presentations.Current(d);
            for (var i = 0; i < _modes.Length; i++) _modes[i].IsChecked = Presentations.All[i] == p;
            _preview.Mode = p;
            _modeCaption.Text = p.Caption();

            _displayRow.Visibility = p.ShowsIsland() ? Visibility.Visible : Visibility.Collapsed;
            if (p.ShowsIsland()) SyncDisplay();

            _todayRow.Visibility = p.ShowsIsland() ? Visibility.Visible : Visibility.Collapsed;
            var total = d.GetBool(TodayStripView.TotalKey) ?? false;
            var bars = d.GetBool(TodayStripView.BarsKey) ?? false;
            _todayTotal.IsChecked = total;
            _todayBars.IsChecked = bars;
            _todayCaption.Text = WelcomeFlow.TodayCaption(total, bars);

            var system = IconColor.System(d);
            _agentColours.IsChecked = !system;
            _systemColour.IsChecked = system;
            _showOnLaunch.IsChecked = WelcomeFlow.ShowOnLaunch(d);
        }
        finally { _reloading = false; }
    }

    private void SyncDisplay()
    {
        if (_displayPicker is null)
        {
            _displayPicker = new DisplayPicker(RowWidth);
            _displayPicker.Changed += () => { SurfacePrefs.NotifyChanged(); SyncDisplay(); };
            _displayRow.Children.Insert(1, _displayPicker);
        }
        else _displayPicker.Rebuild(RowWidth);

        var monitors = IslandMonitors.All();
        var choice = IslandScreen.Read(SurfacePrefs.Shared);
        var state = IslandScreen.PinnedDisplayMissing(choice, monitors.Select(m => (string?)m.Id))
            ? WelcomeFlow.DisplayState.Missing
            : monitors.Count <= 1 ? WelcomeFlow.DisplayState.Single
            : choice is IslandScreen.Choice.Pinned ? WelcomeFlow.DisplayState.Pinned
            : WelcomeFlow.DisplayState.FollowsPointer;
        _displayCaption.Text = WelcomeFlow.DisplayCaption(state);
    }

    private void RefreshWired()
    {
        _wired.Text = WelcomeFlow.WiredLine(HookInstaller.Wired, HookInstaller.HasFinished, AgentBarHome.IsSandbox);
        // Only once there is something to show: a machine where every file was already
        // wired has no diff, and a button that opens an empty sheet is noise.
        _changes.Visibility = System.IO.File.Exists(ConfigBackup.DefaultLog) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PickMode(Presentation p)
    {
        if (_reloading) return;
        if (Presentations.SetCurrent(SurfacePrefs.Shared, p)) SurfacePrefs.NotifyChanged();
        Reload();
    }

    private void TodayChanged()
    {
        if (_reloading) return;
        SurfacePrefs.Shared.SetBool(TodayStripView.TotalKey, _todayTotal.IsChecked == true);
        SurfacePrefs.Shared.SetBool(TodayStripView.BarsKey, _todayBars.IsChecked == true);
        SurfacePrefs.NotifyChanged();
        Reload();
    }

    private void PickColour(bool system)
    {
        if (_reloading) return;
        if (IconColor.SetSystem(SurfacePrefs.Shared, system)) SurfacePrefs.NotifyChanged();
    }

    /// A real one when the hooks are in: the installed permission hook raises a request
    /// exactly as an agent's would, the card is the real card, and the answer goes back
    /// through the real path — to a command nobody runs. Until the hooks are in, the demo
    /// stands in, and says it is one.
    private void TryApproval()
    {
        var presentation = Presentations.Current(SurfacePrefs.Shared);
        var node = HookInstaller.ResolvedNode;
        if (WelcomeFlow.UsesRealApproval(HookInstaller.HasFinished, node, ApprovalSelfTest.PermissionHook()))
        {
            _try.IsEnabled = false;
            _tryCaption.Text = WelcomeFlow.TryWaiting(real: true, presentation);
            Task.Run(() => ApprovalSelfTest.Run(timeout: 120, node: node)).ContinueWith(t =>
                Dispatcher.BeginInvoke(() =>
                {
                    _try.IsEnabled = true;
                    _tryCaption.Text = t.IsCompletedSuccessfully
                        ? WelcomeFlow.TryAnswered(t.Result)
                        : new ApprovalSelfTest.Outcome.Failed(t.Exception?.GetBaseException().Message ?? "").Line;
                }));
            return;
        }
        DemoApproval.Shared.Start();
        if (!DemoApproval.Shared.IsActive) return;
        _try.IsEnabled = false;
        _tryCaption.Text = WelcomeFlow.TryWaiting(real: false, presentation);
    }

    /// The window may be hidden by now; the demo ended all the same.
    private void DemoFinished(string how)
    {
        _try.IsEnabled = true;
        _tryCaption.Text = WelcomeFlow.DemoFinished(how);
    }

    private static TextBlock Wrapped(string text)
    {
        var t = SettingsChrome.Caption(text);
        t.TextWrapping = TextWrapping.Wrap;
        t.MaxWidth = RowWidth;
        return t;
    }

    private static StackPanel Section(params FrameworkElement[] items)
    {
        var s = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
        foreach (var i in items)
        {
            if (s.Children.Count > 0) i.Margin = new Thickness(i.Margin.Left, 6, i.Margin.Right, i.Margin.Bottom);
            s.Children.Add(i);
        }
        return s;
    }
}
