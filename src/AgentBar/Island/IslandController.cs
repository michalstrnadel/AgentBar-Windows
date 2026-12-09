using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AgentBar.Awake;
using AgentBar.Core.Games;
using AgentBar.Core.Requests;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;
using AgentBar.Games;
using AgentBar.Surfaces;

namespace AgentBar.Island;

/// The island (macOS `IslandController`): a black pill flush with the top edge of its
/// monitor that opens downward into the session list when the pointer pushes against
/// that edge and dwells. Every decision — hover intent, the dwell and grace timers, the
/// flash, notes, the keyboard queue, the break and when it steps aside — lives in
/// `IslandHost` (Core, tested). This class only feeds it the pointer, the stores and the
/// clock, and draws what it says.
///
/// Rule 2: nothing here unfolds on its own. The panel is non-activating and click-through
/// while collapsed; it takes the keyboard only on a deliberate act (the queue shortcut, a
/// note, a game) and gives it back on Esc, an empty queue, or losing focus.
public sealed partial class IslandController : IDisposable
{
    private readonly IslandHost _host = new();
    private readonly IslandPanel _panel = new();
    private readonly IslandContentView _content = new();
    private readonly IslandPillView _pill = new();
    private readonly MascotRenderer _mascot;
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(IslandHost.PollInterval) };
    private readonly DispatcherTimer _elapsed = new() { Interval = TimeSpan.FromSeconds(30) };

    private ImageSource? _mark;
    private string _word = "";
    private IslandMonitor? _monitor;
    private IslandRect _frame;
    private bool _started;
    private IntPtr _previousForeground;

    public IslandController(MascotRenderer mascot)
    {
        _mascot = mascot;
        _panel.Content = _content;
        _panel.PreviewMouseLeftButtonUp += (_, _) =>
        {
            // After the click has been handled, so the button the person pressed is the
            // one that hears the release.
            if (_renderDeferred) _panel.Dispatcher.BeginInvoke(Render, System.Windows.Threading.DispatcherPriority.Input);
        };
        _host.Presentation = () => Presentations.Current(SurfacePrefs.Shared);
        _host.HideWhenEmpty = () => IslandVisibility.Prefs.HideWhenEmpty(SurfacePrefs.Shared);
        _host.HideWhenAway = () => IslandVisibility.Prefs.HideWhenAway(SurfacePrefs.Shared);
        _host.IdleSeconds = InputIdleClock.Seconds;
        _host.HasScreen = () => IslandMonitors.All().Count > 0;
        _host.Rebuild += _ => Render();
        _host.KeysTaken += OnKeysTaken;
        _host.KeysHandedBack += OnKeysHandedBack;
        _host.BreakChanged += OnBreakChanged;

        _panel.Deactivated += (_, _) => _host.KeysLost();
        _panel.PreviewKeyDown += OnKeyDown;
        _panel.PreviewKeyUp += OnKeyUp;
        _poll.Tick += (_, _) => Poll();
        // Elapsed times in the open rows ("4m") are the only thing that changes without
        // a store change.
        _elapsed.Tick += (_, _) => { if (_host.Current == IslandHost.Mode.Expanded && !_host.BreakShown) Render(); };
    }

    public bool Showing => _started;

    public void Start()
    {
        if (_started) return;
        _started = true;
        IslandVisibility.Prefs.Migrate(Presentations.Current(SurfacePrefs.Shared), SurfacePrefs.Shared);
        _mascot.Sink("island", (image, word) =>
        {
            _mark = image;
            _word = word;
            if (_host.Current == IslandHost.Mode.Collapsed && !_host.Hidden) ConfigurePill();
        });
        _poll.Start();
        StartMascot();
        _elapsed.Start();
        _host.Refresh(false);
    }

    public void Stop()
    {
        if (!_started) return;
        _started = false;
        _poll.Stop();
        _elapsed.Stop();
        _mascot.Sink("island", null);
        StopMascot();
        _host.EndQueue();
        _host.EndComposing(relayout: false);
        if (_host.HasBreak) _host.EndBreak();
        _host.Stop();
        _panel.Hide();
    }

    /// From the stores, on the UI thread.
    public void Apply(IReadOnlyList<Session> sessions, IReadOnlyList<ApprovalRequest> requests)
    {
        // The office first: the host asks it who has a desk before deciding to yield.
        IReadOnlySet<string>? seated = null;
        if (_game is OfficeView office)
        {
            office.Update(Seats(sessions), requests.GroupBy(r => r.SessionId).ToDictionary(g => g.Key, g => g.First().Display), Now);
            seated = office.Seated;
        }
        var arrived = _host.Apply(sessions, requests, Now, seated);
        foreach (var file in arrived) ForgetCard(file);
        MascotCue(sessions, arrived.Count > 0);
        // Answered elsewhere: its cached card and choices have nothing left to go with.
        var live = requests.Select(r => r.FileName).ToHashSet();
        foreach (var file in _approvalCards.Keys.Where(k => !live.Contains(k)).ToList()) ForgetCard(file);
    }

    /// Settings changed (presentation, hide rules, screen, the day strip): redraw.
    public void SettingsChanged()
    {
        _monitor = null;
        if (!Presentations.Current(SurfacePrefs.Shared).ShowsIsland()) { Stop(); return; }
        Start();
        _host.Refresh(true);
    }

    /// The approval-queue shortcut (off until switched on in Settings).
    public void BeginQueue()
    {
        if (!_host.BeginQueue(Now)) return;
        MarkQueueSelection();
    }

    private static double Now => Session.UnixNow();

    // MARK: - Pointer

    private void Poll()
    {
        var monitor = Monitor();
        if (monitor is null) return;
        if (IslandMonitors.Pointer() is { } px)
        {
            var p = new IslandPoint(px.X / monitor.Scale, px.Y / monitor.Scale);
            var hover = IslandGeometry.HoverZone(monitor.WorkDip);
            // Collapsed, only the edge strip means "open": the pill floats where windows
            // keep their tab strips, and a pill that opened under every pass would flap.
            var inside = hover.Contains(p)
                || (_host.Current == IslandHost.Mode.Expanded && !_host.Hidden && _frame.Contains(p));
            _host.Pointer(inside, Now);
        }
        ReleaseMenus();
        _host.Tick(Now);
        TickAwayRecap();
        LookAround();
        // Hide-when-away has nothing else to wake it: the idle clock crosses its line
        // without any event.
        if (_host.HideWhenAway() && _host.WantsHidden != _host.Hidden) _host.Refresh(true);
    }

    /// The display the island lives on: pinned, or the pointer's. While open it stays
    /// where it is — a panel that followed the pointer off its own edge would run away.
    private IslandMonitor? Monitor()
    {
        if (_monitor is not null && _host.Current == IslandHost.Mode.Expanded) return _monitor;
        var all = IslandMonitors.All();
        var next = IslandScreen.Resolve(IslandScreen.Read(SurfacePrefs.Shared), all, m => m.Id, IslandMonitors.UnderPointer);
        if (next is not null && (_monitor is null || next.Id != _monitor.Id || next.WorkPx != _monitor.WorkPx))
        {
            _monitor = next;
            if (_started) Render();
        }
        return _monitor;
    }

    // MARK: - Keys

    private void OnKeysTaken()
    {
        _panel.ClickThrough = false;
        var previous = _panel.TakeKeys();
        // Taking the keys twice in a row (queue, then a note) must not remember the
        // island itself as the window to hand them back to.
        if (previous != IntPtr.Zero && previous != _panel.Handle) _previousForeground = previous;
        _panel.Dispatcher.BeginInvoke(DispatcherPriority.Input, FocusForKeys);
    }

    private void FocusForKeys()
    {
        if (_game is not null && _host.BreakShown) { _game.Focus(); return; }
        if (_host.Composing is { } file && CardView(file) is { } card) { card.NoteField.Focus(); return; }
        _panel.Focus();
    }

    private void OnKeysHandedBack(bool reactivate)
    {
        _panel.ReleaseKeys(reactivate ? _previousForeground : IntPtr.Zero);
        _previousForeground = IntPtr.Zero;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (_host.Composing is { } composing && key == Key.Escape)
        {
            CardView(composing)?.SetComposing(false);
            e.Handled = true;
            return;
        }
        if (!_host.QueueOpen) return;
        e.Handled = true;
        // A held key repeats; only the first press counts, or holding Enter would read as
        // a hundred presses.
        if (e.IsRepeat) return;
        if (IslandQueueKeys.KeyFor(KeyInterop.VirtualKeyFromKey(key)) is { } k) OnQueueKey(k, down: true);
    }

    private void OnKeyUp(object sender, KeyEventArgs e)
    {
        if (!_host.QueueOpen) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (IslandQueueKeys.KeyFor(KeyInterop.VirtualKeyFromKey(key)) is Core.Surfaces.QueueKey.Allow) OnQueueKey(Core.Surfaces.QueueKey.Allow, down: false);
    }

    private void OnQueueKey(QueueKey key, bool down)
    {
        var before = _host.QueueSelection;
        var card = before is null ? null : CardView(before);
        switch (_host.QueueKeyPressed(key, down))
        {
            case QueueCommand.PressAllow: card?.PressAllow(); break;
            case QueueCommand.ReleaseAllow: card?.ReleaseAllow(); break;
            case QueueCommand.Deny: card?.Choose("deny"); break;
            case QueueCommand.Always: card?.Choose("always"); break;
            case QueueCommand.Compose:
                // The host already moved the keyboard from the queue to the note.
                card?.SetComposing(true, notify: false);
                card?.NoteField.Focus();
                break;
            case QueueCommand.Select:
                card?.CancelHold();
                MarkQueueSelection();
                break;
            case QueueCommand.Beep: Seams.Sounds.Beep(); break;
        }
    }

    private void MarkQueueSelection()
    {
        foreach (var (file, _) in _approvalCards)
            if (CardView(file) is { } v) v.Selected = file == _host.QueueSelection;
    }

    // MARK: - Drawing

    /// A redraw that arrived while a button on the panel was held down.
    private bool _renderDeferred;

    private void Render()
    {
        if (!_started) return;
        // Not under a press. Every redraw builds the rows and the footer anew, and the
        // stores tick about once a second while an agent works: a click whose down and up
        // landed on two different builds of the same button did nothing. The redraw waits
        // for the button to come up (`PreviewMouseLeftButtonUp` below).
        if (_panel.IsVisible && _panel.IsMouseOver && Mouse.LeftButton == MouseButtonState.Pressed)
        {
            _renderDeferred = true;
            return;
        }
        // Nor under an open menu: the rebuild takes the button the menu hangs from out of
        // the panel, and the menu went with it before a mode could be picked. Closing the
        // last menu refreshes (`ReleaseMenus`), which draws what was held back.
        if (_openMenus.Exists(m => m.IsOpen))
        {
            _renderDeferred = true;
            return;
        }
        _renderDeferred = false;
        var monitor = _monitor ?? Monitor();
        if (_host.Hidden || monitor is null)
        {
            _panel.Hide();
            return;
        }

        double width, height, ear;
        if (_host.Current == IslandHost.Mode.Collapsed)
        {
            ConfigurePill();
            _content.Body = _pill;
            width = IslandGeometry.PillWidth;
            height = IslandHost.PillHeight;
            ear = 0;
        }
        else
        {
            // A game already on screen stays where it is. Taking it out and putting it
            // back on every redraw (once a second while an agent works) unloaded it, and
            // an unloaded game stops its clock and loses the keyboard: Space started it
            // and then nothing moved.
            Border wrapper;
            if (_host.BreakShown && _game is not null && _game.Parent is Border kept && ReferenceEquals(_content.Body, kept))
            {
                wrapper = kept;
            }
            else
            {
                var body = _host.BreakShown && _game is not null ? GameBody(_game) : PanelBody(monitor);
                wrapper = new Border { Padding = new Thickness(IslandContentView.HPad, IslandContentView.VPad, IslandContentView.HPad, IslandContentView.VPad), Child = body };
                _content.Body = wrapper;
            }
            var bodyWidth = _host.BreakShown ? IslandGameView.IslandSize.Width + 2 * IslandContentView.HPad : IslandHost.ExpandedWidth;
            wrapper.Measure(new Size(bodyWidth, double.PositiveInfinity));
            height = Math.Max(IslandHost.PillHeight, Math.Ceiling(wrapper.DesiredSize.Height));
            ear = IslandShape.Ear(IslandShape.EarWidth, height, IslandHost.PillHeight);
            width = IslandShape.PanelWidth(bodyWidth, ear);
            wrapper.Width = bodyWidth;
        }

        _content.Ear = ear;
        _content.Width = width;
        _content.Height = height;
        _frame = IslandGeometry.Frame(width, height, monitor.WorkDip);
        _panel.ClickThrough = _host.ClickThrough && !_host.HasKeys;
        _panel.AcceptsKeys = _host.HasKeys;
        if (!_panel.IsVisible) _panel.Show();
        _panel.Width = width;
        _panel.Height = height;
        _panel.Place((int)Math.Round(_frame.X * monitor.Scale), (int)Math.Round(_frame.Y * monitor.Scale),
                     (int)Math.Ceiling(width * monitor.Scale), (int)Math.Ceiling(height * monitor.Scale));
        if (_host.QueueOpen) MarkQueueSelection();
    }

    /// The collapsed pill: the mascot, the line, and how many sessions there are. Amber
    /// while something waits — the pill is the only thing a waiting session gets to say.
    private void ConfigurePill()
    {
        var first = _host.VisibleSessions.FirstOrDefault();
        uint? tint = _host.Flash is { } f ? f.Tint
            : first is not null && first.State.WaitsOnHuman() ? Palette.SystemOrange
            : null;
        _pill.Configure(_mark, _host.PillText(_word, AwayPill), _host.Sessions.Count, tint);
    }

    private FrameworkElement PanelBody(IslandMonitor monitor)
    {
        var stack = new StackPanel();
        var rows = new StackPanel();
        foreach (var row in Rows()) rows.Children.Add(row);
        // A long list scrolls rather than running off the bottom of the screen.
        stack.Children.Add(new ScrollViewer
        {
            Content = rows,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = Math.Max(160, monitor.WorkDip.Height * 0.75),
            Focusable = false,
        });
        var footer = Footer();
        footer.Margin = new Thickness(0, 8, 0, 0);
        stack.Children.Add(footer);
        return stack;
    }

    public void Dispose()
    {
        Stop();
        _panel.Close();
    }
}
