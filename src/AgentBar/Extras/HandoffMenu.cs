using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using AgentBar.Core.Recap;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;
using AgentBar.Core.Usage;

namespace AgentBar.Extras;

/// The menu both surfaces show for a session (macOS `HandoffMenu` + `ReplayMenu`):
/// Continue in ▸ each agent, the prompt to copy, and Replay Last Turn…. Every item is a
/// click's consequence — the launcher opens filled in and Enter is still the person's;
/// a replay opens inside Your Day's window. Nothing here starts, answers or opens on
/// its own (CLAUDE.md rule 2).
public static class HandoffMenu
{
    /// The handoff items for `s`, with the "runs out" header when `runningOut` says so.
    /// Empty when it cannot be carried anywhere (or the extras are not attached).
    public static List<Control> HandoffItems(Session s, UsagePace.Forecast? runningOut)
    {
        var host = ExtrasHost.Shared;
        if (host is null) return new List<Control>();
        var runsOutIn = runningOut is { } f ? UsageCenter.When(f.RunsOutAt) : null;
        var outp = new List<Control>();
        foreach (var spec in host.HandoffItems(s, runsOutIn))
        {
            if (spec.IsHeader)
            {
                outp.Add(new MenuItem { Header = spec.Title, IsEnabled = false });
                continue;
            }
            var item = new MenuItem { Header = spec.Title, ToolTip = spec.Tooltip };
            if (spec.IsCopy) item.Click += (_, _) => host.CopyHandoffPrompt(s);
            else if (spec.Agent is { } agent) item.Click += (_, _) => host.ContinueIn(s, agent);
            outp.Add(item);
        }
        return outp;
    }

    /// Replay Last Turn…, for a session whose transcript says when each step happened.
    public static MenuItem? ReplayItem(Session s)
    {
        if (ReplayMenu.ItemFor(s) is not { } spec) return null;
        var item = new MenuItem { Header = spec.Title, IsEnabled = spec.Enabled, ToolTip = spec.Tooltip };
        item.Click += (_, _) => Seams.Replay.ReplayLastTurn(s);
        return item;
    }

    /// A row's right-click menu: the handoff, then the replay. Null when there is neither.
    public static ContextMenu? RowMenu(Session s)
    {
        var items = HandoffItems(s, Seams.RunningOut(s));
        if (ReplayItem(s) is { } replay)
        {
            if (items.Count > 0) items.Add(new Separator());
            items.Add(replay);
        }
        if (items.Count == 0) return null;
        var menu = new ContextMenu();
        foreach (var i in items) menu.Items.Add(i);
        return menu;
    }
}
