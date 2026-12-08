using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AgentBar.Core.Settings;
using AgentBar.Surfaces;

namespace AgentBar.Settings;

/// AgentBar's Settings: a sidebar of pages (`SettingsPage`), each a short column of
/// grouped rows — and What's New, the one page that is a document and scrolls.
///
/// Every control writes its preference directly and then calls
/// `SurfacePrefs.NotifyChanged()`, so changes apply live and `SurfaceHub` fans them out
/// to whichever surfaces care. Diagnostics is the odd one out: it sets nothing, it
/// reports — see `DiagnosticsView`. The furniture (cards, rows, switches) is
/// `SettingsChrome`; the pages' words and the keys they write are Core's
/// (`SettingsToggles`, `AgentsPage`, `WhatsNewPage`); this file owns the window.
///
/// Opened only by the person: a menu row, a link (`agentbar://settings/<page>`), the
/// welcome window. Nothing on a page changes by being shown; every switch still waits
/// for a click (CLAUDE.md rule 2).
public sealed partial class SettingsWindow : Window
{
    private static SettingsWindow? _shared;

    /// The one Settings window, made on first use and kept: closing it hides it, so the
    /// page it was on and the state of its cards survive the next opening.
    public static SettingsWindow Shared => _shared ??= new SettingsWindow();

    /// Whether it exists and is on screen — what `RefreshSettingsIfVisible` asks.
    public static bool IsShowing => _shared is { IsVisible: true };

    public const double SidebarWidth = 208;
    public const double ContentWidth = 560;
    private const double MinHeight_ = 560;

    private readonly StackPanel _sidebar = new() { Margin = new Thickness(10, 14, 10, 10) };
    private readonly Dictionary<SettingsPage, SidebarItem> _items = new();
    private readonly Dictionary<SettingsPage, FrameworkElement> _pages = new();
    private readonly ContentControl _host = new();
    private readonly ScrollViewer _scroll;
    private bool _reloading;

    public SettingsPage Page { get; private set; } = SettingsPage.General;

    private SettingsWindow()
    {
        Title = "AgentBar Settings";
        Width = SidebarWidth + ContentWidth;
        Height = MinHeight_;
        MinWidth = SidebarWidth + 420;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = true;
        Background = SystemColors.WindowBrush;

        BuildControls();

        var sidebarHost = new Border
        {
            Width = SidebarWidth,
            Background = SettingsChrome.Frozen(Color.FromArgb(0x10, 0x80, 0x80, 0x80)),
            BorderBrush = SettingsChrome.Frozen(Color.FromArgb(0x26, 0x80, 0x80, 0x80)),
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _sidebar },
        };

        _host.Margin = new Thickness(24, 18, 24, 24);
        _scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _host,
        };

        var root = new DockPanel();
        DockPanel.SetDock(sidebarHost, Dock.Left);
        root.Children.Add(sidebarHost);
        root.Children.Add(_scroll);
        Content = root;

        RebuildSidebar();
        SizeToScreen();

        // Esc closes it, the way it closes every other small window.
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && e.OriginalSource is not TextBox) { Close(); e.Handled = true; }
        };
        Closing += (_, e) =>
        {
            // Kept, not destroyed: the next opening finds it where it was left.
            e.Cancel = true;
            Hide();
            StopWatching();
        };
        Activated += (_, _) => SyncSoundPack();
    }

    // MARK: - Showing

    /// The window on one page — what `agentbar://settings/<page>` and the menu rows open.
    /// A null or unknown page leaves it on whichever page it was last on. Showing a page
    /// changes nothing on it.
    public void ShowPage(SettingsPage? page)
    {
        RebuildSidebar();
        Reload();
        StartWatching();
        if (page is { } p && _items.ContainsKey(p)) Select(p);
        else Select(_items.ContainsKey(Page) ? Page : SettingsPage.General);
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        // Reopened on the notes: on screen now, so they have been seen.
        if (Page == SettingsPage.WhatsNew) SyncWhatsNew(markingSeen: true);
    }

    /// The menu's quick toggles flip the same preferences this window shows; a visible
    /// stale switch would look like the click didn't land.
    public void RefreshIfVisible()
    {
        if (IsVisible) Reload();
    }

    /// One height for every page that fits the screen: sizing per page would make the
    /// window jump on every click of the sidebar. The page scrolls if it must.
    private void SizeToScreen()
    {
        var area = SystemParameters.WorkArea;
        Height = Math.Min(Math.Max(MinHeight_, 680), area.Height - 40);
    }

    // MARK: - The sidebar

    private void RebuildSidebar()
    {
        var visible = SettingsPages.Visible(SettingsSlots.YourDayPage is not null);
        if (_items.Count == visible.Count && visible.All(_items.ContainsKey)) return;
        _sidebar.Children.Clear();
        _items.Clear();
        foreach (var p in visible)
        {
            var item = new SidebarItem(p);
            item.Click += (_, _) => Select(p);
            _items[p] = item;
            _sidebar.Children.Add(item);
        }
        SyncNotesDot();
    }

    private void Select(SettingsPage page)
    {
        Page = page;
        foreach (var (p, item) in _items) item.IsSelected = p == page;
        if (!_pages.TryGetValue(page, out var view))
        {
            view = BuildPage(page);
            _pages[page] = view;
        }
        if (page == SettingsPage.WhatsNew) SyncWhatsNew(markingSeen: IsVisible);
        if (page == SettingsPage.Diagnostics) _diagnostics.RefreshIfIdle();
        _host.Content = view;
        _scroll.ScrollToTop();
        Title = page.Title() + " — AgentBar Settings";
    }

    /// Every control re-read from what is stored. Re-run on every show: the answer
    /// changes with what the person did outside this window — installed an agent,
    /// upgraded node, wrote a rule by hand.
    private void Reload()
    {
        _reloading = true;
        try
        {
            ReloadPages();
        }
        finally
        {
            _reloading = false;
        }
    }

    /// After a control wrote a preference: the surfaces hear about it, and so does the
    /// rest of this window.
    private void Changed()
    {
        if (_reloading) return;
        SurfacePrefs.NotifyChanged();
    }

    /// One entry in the sidebar: a tinted tile with a glyph, the page's name, and a dot
    /// when the page has something unread (What's New).
    private sealed class SidebarItem : Button
    {
        private static readonly ControlTemplate Plain = MakePlain();

        private static ControlTemplate MakePlain()
        {
            var t = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
            t.Seal();
            return t;
        }

        private readonly Border _back;
        private readonly Border _dot;
        public SettingsPage Page { get; }

        public SidebarItem(SettingsPage page)
        {
            Page = page;
            // Not `Template = null`: a Button with no template has no ContentPresenter,
            // so the tile and the name never drew and the sidebar was an empty column.
            Template = Plain;
            Focusable = true;
            Cursor = Cursors.Hand;
            System.Windows.Automation.AutomationProperties.SetName(this, page.Title());

            var tint = page.Tint();
            var tile = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(5),
                Background = SettingsChrome.Frozen(Color.FromArgb((byte)(tint >> 24), (byte)(tint >> 16), (byte)(tint >> 8), (byte)tint)),
                Child = new TextBlock
                {
                    Text = page.Glyph(),
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 12,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            var title = new TextBlock
            {
                Text = page.Title(),
                FontSize = 13,
                Foreground = SettingsChrome.Text,
                Margin = new Thickness(9, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            _dot = new Border
            {
                Width = 7,
                Height = 7,
                CornerRadius = new CornerRadius(3.5),
                Background = new SolidColorBrush(SettingsChrome.Accent),
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
            };
            var line = new DockPanel();
            DockPanel.SetDock(tile, Dock.Left);
            DockPanel.SetDock(_dot, Dock.Right);
            line.Children.Add(tile);
            line.Children.Add(_dot);
            line.Children.Add(title);
            _back = new Border
            {
                Padding = new Thickness(6, 5, 8, 5),
                CornerRadius = new CornerRadius(6),
                Background = Brushes.Transparent,
                Child = line,
                Margin = new Thickness(0, 0, 0, 2),
            };
            Content = _back;
            MouseEnter += (_, _) => Paint();
            MouseLeave += (_, _) => Paint();
            GotKeyboardFocus += (_, _) => Paint();
            LostKeyboardFocus += (_, _) => Paint();
        }

        private bool _selected;
        public bool IsSelected
        {
            get => _selected;
            set { _selected = value; Paint(); }
        }

        public bool ShowsDot
        {
            set => _dot.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Paint()
        {
            _back.Background = _selected
                ? SettingsChrome.Frozen(Color.FromArgb(0x30, 0x80, 0x80, 0x80))
                : IsMouseOver || IsKeyboardFocused
                    ? SettingsChrome.Frozen(Color.FromArgb(0x16, 0x80, 0x80, 0x80))
                    : Brushes.Transparent;
        }
    }
}

/// Where another port contributes a Settings page. The recap port (Your Day, Wrapped,
/// Replay) sets `YourDayPage` at startup; until then the page is not in the sidebar.
public static class SettingsSlots
{
    /// Builds the page's content. Called once, the first time the page is selected.
    public static Func<FrameworkElement>? YourDayPage { get; set; }
    /// Re-reads that page's controls when the window is shown again.
    public static Action? YourDayReload { get; set; }
}
