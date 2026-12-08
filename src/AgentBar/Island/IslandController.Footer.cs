using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AgentBar.Awake;
using AgentBar.Core.Awake;
using AgentBar.Core.Games;
using AgentBar.Core.Surfaces;
using AgentBar.Games;
using AgentBar.Extras;
using AgentBar.Stores;
using AgentBar.Surfaces;
using AgentBar.Tray;

namespace AgentBar.Island;

/// The open panel's pinned footer (macOS `IslandController+Footer` / `+Menu`): the quota
/// meters, the optional day strip, the Keep Awake cup, Take a break, and the ⋯ menu. In
/// Island-only mode the tray icon is gone, so the panel carries the way into Settings,
/// updates and Quit itself — both surfaces render `AppMenuModel.AppSection`.
public sealed partial class IslandController
{
    private FrameworkElement Footer()
    {
        var row = FooterRow();
        if (TodayStripView.Make(RowWidth) is not { } strip) return row;
        var stack = new StackPanel();
        strip.Margin = new Thickness(0, 0, 0, 8);
        stack.Children.Add(strip);
        stack.Children.Add(row);
        return stack;
    }

    private FrameworkElement FooterRow()
    {
        var row = new DockPanel { Width = RowWidth, LastChildFill = true };
        var dots = FooterButton("⋯", "AgentBar menu — Today, Your Day, New task, Take a break, Settings, updates, Quit", 15);
        dots.Click += (_, _) => ShowMenu(dots);
        AutomationProperties.SetName(dots, "AgentBar menu");
        var breakButton = BreakButton();
        var cup = KeepAwakeCup();
        foreach (var b in new FrameworkElement[] { dots, breakButton, cup })
        {
            DockPanel.SetDock(b, Dock.Right);
            row.Children.Add(b);
        }
        // The same line the footer always spent on quota, drawn instead of written: a
        // meter reads at a glance. Only the providers in use here (`UsageCenter.Relevant`).
        var all = Seams.Usage.Readings();
        var active = _host.Sessions.Select(s => Seams.Usage.ProviderForAgent(s.AgentId)).OfType<string>().ToHashSet();
        var shown = Seams.Usage.Relevant(all, active, active.Count == 0 ? Seams.History.LastUsedProvider() : null);
        // The latest screenshot, while it is fresh: off until switched on, because reading
        // the Screenshots folder is the person's to allow. Only inside an open island.
        if (ExtrasHost.Shared?.LatestScreenshot() is { } shot)
        {
            var chip = new ScreenshotChip(shot) { Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            chip.Choose += c => ShowScreenshotTargets(c);
            DockPanel.SetDock(chip, Dock.Right);
            row.Children.Add(chip);
        }
        row.Children.Add(shown.Count > 0 ? new UsageMeterView(shown, dark: true) : new FrameworkElement());
        return row;
    }

    /// A click on the screenshot chip: the sessions it could go to. Picking one hands the
    /// file over the way a drop does (`DropToAgent`); the menu itself does nothing.
    private void ShowScreenshotTargets(ScreenshotChip chip)
    {
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Header = "Hand the screenshot to…", IsEnabled = false });
        foreach (var s in _host.VisibleSessions)
        {
            var target = s;
            var item = new MenuItem { Header = IslandRowText.CompactTitle(s) };
            item.Click += (_, _) => HandFiles(target, new[] { chip.File });
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 1) menu.Items.Add(new MenuItem { Header = "No session to hand it to", IsEnabled = false });
        Open(menu, chip);
    }

    private static Button FooterButton(string glyph, string toolTip, double size, bool accent = false)
    {
        var b = new Button
        {
            Content = glyph,
            FontSize = size,
            ToolTip = toolTip,
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Focusable = false,
        };
        IslandInk.StyleQuietButton(b);
        if (accent) b.Foreground = SystemParameters.WindowGlassBrush;
        return b;
    }

    /// Take a break, one click from the corner — beside ⋯, as quiet as it is. In the
    /// accent colour while a game is put aside, so the way back is visible.
    private FrameworkElement BreakButton()
    {
        var resumable = _game is not null;
        var tip = resumable
            ? GameChoices.BackTitle(_host.BreakChoice ?? GameChoice.SpaceBugs, _game!.Score)
            : "Take a break — Space Bugs, Bug Hunt or the Office, set aside the moment an agent needs you";
        // Segoe MDL2 "Game" glyph.
        var b = FooterButton("", tip, 12, accent: resumable);
        b.FontFamily = new System.Windows.Media.FontFamily("Segoe MDL2 Assets");
        AutomationProperties.SetName(b, tip);
        b.Click += (_, _) =>
        {
            if (_game is null)
            {
                var menu = new ContextMenu();
                foreach (var item in BreakMenuItems()) menu.Items.Add(item);
                Open(menu, b);
                return;
            }
            // After the click has gone: a button still handling it would take the key back.
            _panel.Dispatcher.BeginInvoke(() => BeginBreak(null));
        };
        return b;
    }

    /// Keep Mac Awake — Keep PC Awake here — one click from the corner like Take a break.
    /// Whenever it will stop by itself, the time left counts down beside the cup.
    private FrameworkElement KeepAwakeCup()
    {
        var k = KeepAwake.Shared;
        var hint = k.IsOn
            ? $"{k.Decision.Reason} — click to stop · right-click or hold for options"
            : $"Keep PC awake {KeepAwakePrefs.LastChoice().Title(KeepAwakePrefs.UntilMinutes()).ToLowerInvariant()} — click to start · right-click or hold for options";
        var b = new KeepAwakeButton(k.IsOn, k.Decision.Paused is not null, hint, k.StatusLine.EndsAt)
        {
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        b.Clicked += () => KeepAwake.Shared.Toggle();
        // The same mode list the shared menu's "Keep PC Awake ▸" shows, rendered from the
        // same entries, so the two can never offer different modes.
        b.MenuRequested += anchor =>
        {
            var menu = new ContextMenu();
            foreach (var item in AppMenuRenderer.Items(AppMenuModel.KeepAwakeEntry(AppMenuActions.KeepAwakeMenuNow()).Children, AppMenuActions.Perform))
                menu.Items.Add(item);
            Open(menu, anchor);
        };
        return b;
    }

    /// The ⋯ menu. In Island-only mode it is the only menu there is, so the day's digest,
    /// Your Day and the launcher have to be reachable from it.
    private void ShowMenu(FrameworkElement anchor)
    {
        var menu = new ContextMenu();
        var (headline, entries) = Seams.History.Today();
        var today = new MenuEntry.Today(headline, entries.Take(12).ToList(), Math.Max(0, entries.Count - 12), Seams.Ledger.WaitingLine(DateTimeOffset.Now));
        menu.Items.Add(MenuBuilder.TodayRow(today, today));
        var yourDay = new MenuItem { Header = "Your Day…", ToolTip = "Your day, week or month with your agents, on one card to keep or share" };
        yourDay.Click += (_, _) => Seams.Replay.OpenYourDay();
        menu.Items.Add(yourDay);
        // The launcher: without this row an Island-only user reached it only by a chord
        // that is off by default, or by a link.
        var newTask = new MenuItem { Header = "New Task…", InputGestureText = Seams.Windows.LauncherShortcutEnabled ? AgentBar.Input.KeyCombo.Launch.Display : "" };
        newTask.Click += (_, _) => Seams.Windows.ShowLauncher();
        menu.Items.Add(newTask);
        // Island only: the tray has nowhere to play it.
        foreach (var item in BreakMenuItems()) menu.Items.Add(item);
        menu.Items.Add(new Separator());
        var section = AppMenuModel.AppSection(AppMenuActions.Inputs());
        foreach (var item in AppMenuRenderer.Items(section, AppMenuActions.Perform)) menu.Items.Add(item);
        // A check started from this menu answers while it is still open: redraw the shared
        // rows in place, the way the tray's own menu does.
        void Redraw() => menu.Dispatcher.BeginInvoke(() =>
            AppMenuRenderer.Refresh(menu.Items, AppMenuModel.AppSection(AppMenuActions.Inputs()), AppMenuActions.Perform));
        UpdateChecker.Shared.Changed += Redraw;
        menu.Closed += (_, _) =>
        {
            UpdateChecker.Shared.Changed -= Redraw;
            // "Up to date" and "failed" are answers for the open that saw them.
            UpdateChecker.Shared.ClearTransient();
        };
        Open(menu, anchor);
    }

    private IEnumerable<Control> BreakMenuItems()
    {
        foreach (var e in _host.BreakMenu(GamePrefs.Shared, _game?.Score ?? 0, Now))
        {
            switch (e)
            {
                case IslandHost.BreakMenuEntry.Header h:
                    yield return new MenuItem { Header = h.Title, IsEnabled = false };
                    break;
                case IslandHost.BreakMenuEntry.Pick p:
                {
                    var item = new MenuItem { Header = p.Title, ToolTip = p.ToolTip };
                    var choice = p.Choice;
                    item.Click += (_, _) => _panel.Dispatcher.BeginInvoke(() => BeginBreak(choice));
                    yield return item;
                    break;
                }
                case IslandHost.BreakMenuEntry.Back b:
                {
                    var item = new MenuItem { Header = b.Title };
                    item.Click += (_, _) => _panel.Dispatcher.BeginInvoke(() => BeginBreak(null));
                    yield return item;
                    break;
                }
            }
        }
    }

    /// A menu from the open panel keeps the panel open while it is up: the pointer leaves
    /// the panel to reach the menu, and the grace timer would fold the menu's anchor away.
    /// The menus up now. The hold is read from them on every poll rather than saved and
    /// put back on Closed: a second menu opened before the first one's Closed arrived
    /// used to restore "held" as true, and the island then stayed open for good, over
    /// whatever window was under it.
    private readonly List<ContextMenu> _openMenus = new();

    private void Open(ContextMenu menu, FrameworkElement anchor)
    {
        _openMenus.Add(menu);
        _host.HeldOpen = true;
        menu.PlacementTarget = anchor;
        menu.Placement = PlacementMode.Bottom;
        menu.Closed += (_, _) => ReleaseMenus();
        menu.IsOpen = true;
    }

    /// From the poll and from each menu's Closed: the panel is held while a menu is up.
    private void ReleaseMenus()
    {
        if (_openMenus.Count == 0) return;
        _openMenus.RemoveAll(m => !m.IsOpen);
        if (_openMenus.Count > 0) return;
        _host.HeldOpen = false;
        _host.Refresh(true);
    }
}
