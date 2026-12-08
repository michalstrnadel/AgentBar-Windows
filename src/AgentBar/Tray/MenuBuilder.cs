using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AgentBar.Core.Agents;
using AgentBar.Core.Requests;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;
using AgentBar.Rendering;
using AgentBar.Surfaces;

namespace AgentBar.Tray;

/// Renders `MenuModel` (Core) into the tray's WPF menu (macOS `MenuBuilder` and its
/// Inline, Collisions, Marks and Refresh parts). Stateless: every open rebuilds, and an
/// open menu is kept true in place (`UpdateInPlace`).
///
/// Every row keeps the `MenuEntry` it was drawn from in `Tag`, so refresh can tell which
/// rows a fresh snapshot still needs and which to mute.
public static class MenuBuilder
{
    /// Indent that lines a strip's text up with the row's text above it.
    private const double StripIndent = 22;

    public static void Populate(ContextMenu menu, IReadOnlyList<MenuEntry> entries, StatusItemController c)
    {
        menu.Items.Clear();
        foreach (var e in entries)
            foreach (var item in Render(e, c)) menu.Items.Add(item);
    }

    private static IEnumerable<Control> Render(MenuEntry e, StatusItemController c)
    {
        switch (e)
        {
            case MenuEntry.Header h:
                yield return new MenuItem { Header = new TextBlock { Text = h.Title, FontWeight = FontWeights.SemiBold, Foreground = SystemColors.GrayTextBrush }, IsHitTestVisible = false, Tag = e };
                break;
            case MenuEntry.Separator:
                yield return new Separator { Tag = e };
                break;
            case MenuEntry.Note n:
                yield return Quiet(n.Text, e, n.Dim ? 11 : 12, n.Dim, n.ToolTip);
                break;
            case MenuEntry.SessionRow r:
            {
                var row = new SessionRowView(r.Session);
                var item = new MenuItem { Header = row, ToolTip = r.ToolTip, Tag = e };
                if (r.Keystroke is { } k) AddKeystrokeSubmenu(item, r.Session, k, c);
                else item.Click += (_, _) => c.SessionRowClicked(r.Session);
                yield return item;
                break;
            }
            case MenuEntry.Collision col:
            {
                var item = new MenuItem
                {
                    Header = new TextBlock { Text = col.Text, FontSize = 11, Foreground = col.File ? SystemColors.ControlTextBrush : SystemColors.GrayTextBrush },
                    ToolTip = col.ToolTip,
                    Icon = new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, Fill = col.File ? Ink.Brush(Palette.AmberDot) : Brushes.Transparent, Stroke = Ink.Brush(Palette.AmberDot) },
                    Tag = e,
                };
                System.Windows.Automation.AutomationProperties.SetName(item, col.Spoken);
                // Brings the other session forward and does nothing else.
                item.Click += (_, _) => c.CollisionNoteClicked(col.TargetId);
                yield return item;
                break;
            }
            case MenuEntry.RequestLine l:
                yield return Quiet(l.Style == MenuEntry.LineStyle.Intent ? l.Text : l.Text, e,
                    l.Style == MenuEntry.LineStyle.Intent ? 12 : 11, l.Style == MenuEntry.LineStyle.Hint, l.ToolTip, StripIndent);
                break;
            case MenuEntry.RequestDetail d:
                yield return new MenuItem { Header = new ApprovalContextView(d.Request, dark: false, leading: 0), StaysOpenOnClick = true, Tag = e, Focusable = false };
                break;
            case MenuEntry.BlastLine b:
                if (BlastChipsView.Row(b.Chips, dark: false) is { } chips)
                    yield return new MenuItem { Header = chips, StaysOpenOnClick = true, Tag = e, Focusable = false, Padding = new Thickness(StripIndent, 0, 0, 0) };
                break;
            case MenuEntry.RuleOffer o:
            {
                var item = Accent($"Always {o.Decision} this here…", e,
                    "Writes a rule of your own. It answers this prompt and nothing wider, and every time it does the approval history says so.");
                // Opens a sheet; answers nothing.
                item.Click += (_, _) => Seams.Windows.AddRule(o.Decision, o.Request, o.Cwd);
                yield return item;
                break;
            }
            case MenuEntry.AllowAll a:
            {
                var item = Accent(a.Title, e, "Each one is written to the approval history as your own answer. A request that arrives after this menu opened is not included.");
                item.Click += (_, _) => c.AllowAllAlike(a.Identities);
                yield return item;
                break;
            }
            case MenuEntry.Buttons b:
                yield return new MenuItem
                {
                    Header = new ApprovalButtonsRow(b.Specs, behavior => c.Answer(new ApprovalAction(b.Request, behavior, b.Session)), leading: 0),
                    StaysOpenOnClick = true,
                    Tag = e,
                    Focusable = false,
                };
                break;
            case MenuEntry.QuestionOption q:
            {
                var header = new TextBlock { Margin = new Thickness(StripIndent - 22, 0, 0, 0) };
                header.Inlines.Add(new System.Windows.Documents.Run(q.Label));
                if (q.Description.Length > 0)
                    header.Inlines.Add(new System.Windows.Documents.Run("  " + q.Description) { FontSize = 11, Foreground = SystemColors.GrayTextBrush });
                var item = new MenuItem { Header = header, Tag = e, Padding = new Thickness(StripIndent, 0, 0, 0) };
                item.Click += (_, _) => c.QuestionOptionClicked(q.Request, q.Label);
                yield return item;
                break;
            }
            case MenuEntry.QuestionEscape q:
            {
                var item = new MenuItem { Header = q.Title, Tag = e, Padding = new Thickness(StripIndent, 0, 0, 0) };
                item.Click += (_, _) => c.SessionRowClicked(q.Session);
                yield return item;
                break;
            }
            case MenuEntry.KeystrokeButtons k:
                yield return new MenuItem
                {
                    Header = new ApprovalButtonsRow(k.Specs, behavior => AgentActions.Shared.Keystroke(behavior, k.Session), leading: 0),
                    StaysOpenOnClick = true,
                    Tag = e,
                    Focusable = false,
                };
                break;
            case MenuEntry.Usage u:
                yield return new MenuItem { Header = new UsageMeterView(u.Readings, dark: false), IsHitTestVisible = false, Tag = e };
                break;
            case MenuEntry.ContinueElsewhere ce:
            {
                // Right under the meter that says so: carry it on in another agent. The
                // submenu opens the launcher filled in; Enter is still the person's.
                var items = Extras.HandoffMenu.HandoffItems(ce.Session, Seams.RunningOut(ce.Session));
                if (items.Count == 0) break;
                var item = new MenuItem { Header = ce.Title, ToolTip = ce.ToolTip, Tag = e };
                foreach (var sub in items) item.Items.Add(sub);
                yield return item;
                break;
            }
            case MenuEntry.Today t:
                yield return TodayRow(t, e);
                break;
            case MenuEntry.YourDay:
            {
                var item = new MenuItem { Header = "Your Day…", ToolTip = "Your day, week or month with your agents, on one card to keep or share", Tag = e };
                item.Click += (_, _) => Seams.Replay.OpenYourDay();
                yield return item;
                break;
            }
            case MenuEntry.NewTask n:
            {
                var item = new MenuItem { Header = "New Task…", InputGestureText = n.ToolTip ?? "", Tag = e };
                item.Click += (_, _) => Seams.Windows.ShowLauncher();
                yield return item;
                break;
            }
            case MenuEntry.Open o:
                yield return OpenRow(o, e, c);
                break;
            case MenuEntry.Shortcut s:
            {
                var item = new MenuItem { Header = "Global Allow / Deny Shortcut…", IsChecked = s.Enabled, ToolTip = s.ToolTip, Tag = e };
                item.Click += (_, _) => Seams.Windows.ShowSettings("shortcuts");
                yield return item;
                break;
            }
            case MenuEntry.App a:
                foreach (var item in AppMenuRenderer.Items(a.Entries, AppMenuActions.Perform)) yield return item;
                break;
        }
    }

    private static MenuItem Quiet(string text, MenuEntry tag, double size, bool dim, string? toolTip, double indent = 0) => new()
    {
        Header = new TextBlock
        {
            Text = text,
            FontSize = size,
            Foreground = dim ? SystemColors.GrayTextBrush : SystemColors.ControlTextBrush,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 420,
        },
        ToolTip = toolTip,
        IsHitTestVisible = toolTip is not null,
        StaysOpenOnClick = true,
        Padding = new Thickness(indent, 0, 0, 0),
        Tag = tag,
    };

    private static MenuItem Accent(string text, MenuEntry tag, string toolTip) => new()
    {
        Header = new TextBlock { Text = text, FontSize = 11, Foreground = SystemColors.HotTrackBrush },
        ToolTip = toolTip,
        Padding = new Thickness(StripIndent, 0, 0, 0),
        Tag = tag,
    };

    private static void AddKeystrokeSubmenu(MenuItem item, Session s, KeystrokeMenu k, StatusItemController c)
    {
        item.Items.Add(new MenuItem { Header = k.Note, IsEnabled = false });
        if (k.ApproveTitle is { } approve)
        {
            var a = new MenuItem { Header = approve };
            a.Click += (_, _) => AgentActions.Shared.Keystroke("allow", s);
            item.Items.Add(a);
        }
        var open = new MenuItem { Header = k.OpenTitle };
        open.Click += (_, _) => c.SessionRowClicked(s);
        item.Items.Add(open);
    }

    /// What finished today, as one line with the sessions behind it. Read fresh on every
    /// open: a digest recomputed when asked for is cheap; one kept in sync all day is a
    /// store nobody needed.
    internal static MenuItem TodayRow(MenuEntry.Today t, MenuEntry tag)
    {
        var header = new TextBlock();
        header.Inlines.Add(new System.Windows.Documents.Run("Today  "));
        header.Inlines.Add(new System.Windows.Documents.Run(t.Headline) { FontSize = 11, Foreground = SystemColors.GrayTextBrush });
        var item = new MenuItem { Header = header, Tag = tag };
        if (t.Entries.Count == 0)
        {
            item.IsEnabled = false;
            item.ToolTip = "Sessions are recorded as they end; this fills up as the day goes on.";
            return item;
        }
        foreach (var line in t.Entries)
        {
            var row = new MenuItem
            {
                Header = line.Text,
                Foreground = line.Failed ? Ink.Brush(Palette.SystemRed) : SystemColors.ControlTextBrush,
                IsEnabled = line.Cwd.Length > 0,
                ToolTip = line.Cwd.Length > 0 ? $"Open {line.Cwd}" : null,
                Icon = new Image { Source = SpriteCatalog.For(line.AgentId).Resting, Width = 14, Height = 14 },
            };
            row.Click += (_, _) => OpenFolder(line.Cwd);
            item.Items.Add(row);
        }
        if (t.More > 0) item.Items.Add(new MenuItem { Header = $"…and {t.More} more — `agentbar history`", IsEnabled = false });
        // The other half of the day: how long the machine waited for you.
        if (t.Waiting is { } waiting)
        {
            item.Items.Add(new Separator());
            item.Items.Add(new MenuItem { Header = waiting, IsEnabled = false });
        }
        return item;
    }

    private static MenuItem OpenRow(MenuEntry.Open o, MenuEntry tag, StatusItemController c)
    {
        var open = new MenuItem { Header = "Open", Tag = tag };
        foreach (var agent in o.Agents)
        {
            var item = new MenuItem { Header = agent.Name, Icon = new Image { Source = SpriteCatalog.For(agent.Id).Resting, Width = 14, Height = 14 } };
            item.Click += (_, _) => AgentActions.Shared.Open(agent);
            open.Items.Add(item);
        }
        open.Items.Add(new Separator());
        // Terminal ▸ every installed terminal; the ticked one is what terminal agents open
        // into. Clicking opens it and remembers it as the preferred terminal.
        var terms = new MenuItem { Header = "Terminal" };
        foreach (var t in o.Terminals)
        {
            var item = new MenuItem { Header = t.Name, IsChecked = string.Equals(t.Exe, o.PreferredExe, StringComparison.OrdinalIgnoreCase) };
            item.Click += (_, _) => c.OpenTerminalClicked(t);
            terms.Items.Add(item);
        }
        if (terms.Items.Count > 0) open.Items.Add(terms);
        return open;
    }

    public static void OpenFolder(string cwd)
    {
        if (cwd.Length == 0 || !Directory.Exists(cwd)) return;
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{cwd}\"") { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    // MARK: - Live refresh of an open menu

    /// Reconciles an OPEN menu with fresh state without adding or removing rows: rows
    /// still live update in place, strips whose request is gone are muted so an answered
    /// request can't be answered twice, and ended sessions say so. Returns false when the
    /// snapshot needs rows that aren't displayed — growth needs a real populate.
    public static bool UpdateInPlace(ContextMenu menu, IReadOnlyList<Session> sessions, IReadOnlyList<ApprovalRequest> requests)
    {
        var shown = menu.Items.OfType<FrameworkElement>().Select(i => i.Tag).OfType<MenuEntry>().ToList();
        if (MenuModel.Refresh(shown, sessions, requests) is not { } diff) return false;
        var live = sessions.ToDictionary(s => s.Id);
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            switch (item.Tag)
            {
                case MenuEntry.Strip strip when diff.MutedTags.Contains(strip.Tag):
                    Mute(item);
                    break;
                case MenuEntry.SessionRow row when item.Header is SessionRowView view:
                    if (live.TryGetValue(row.Session.Id, out var s))
                    {
                        view.Update(s);
                        item.ToolTip = MenuModel.RowToolTip(s, Session.UnixNow());
                    }
                    else view.ShowEnded(row.Session);
                    break;
            }
        }
        return true;
    }

    /// A vanished strip: faded and disarmed, so an already-answered request can't be
    /// answered twice.
    public static void Mute(MenuItem item)
    {
        item.Opacity = 0.5;
        item.IsEnabled = false;
    }
}
