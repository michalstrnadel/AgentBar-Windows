using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using AgentBar.Awake;
using AgentBar.Core.Surfaces;

namespace AgentBar.Tray;

/// Turns `AppMenuModel` entries into WPF menu items (macOS `AppMenuRenderer`). Both the
/// tray menu and the island's ⋯ menu render through here, so the two lists cannot drift:
/// each row carries its entry id in `Tag`, which is how an open menu finds the rows to
/// refresh in place.
public static class AppMenuRenderer
{
    public static IReadOnlyList<Control> Items(IReadOnlyList<AppMenuEntry> entries, Action<AppMenuAction> perform)
        => entries.Select(e => Item(e, perform)).ToList();

    public static Control Item(AppMenuEntry e, Action<AppMenuAction> perform)
    {
        if (e.IsSeparator) return new Separator { Tag = e.Id };
        if (e.Status is { } status)
        {
            // The live line: what Keep Awake is doing, with its countdown.
            return new MenuItem
            {
                Tag = e.Id,
                Header = new KeepAwakeStatusView(status),
                StaysOpenOnClick = true,
                IsHitTestVisible = false,
            };
        }
        var item = new MenuItem
        {
            Tag = e.Id,
            Header = e.Title,
            ToolTip = e.ToolTip,
            InputGestureText = e.Badge ?? e.KeyEquivalent,
            IsEnabled = e.Enabled,
            FontWeight = e.Accent ? FontWeights.SemiBold : FontWeights.Normal,
        };
        if (e.On is { } on)
        {
            item.IsCheckable = false;
            item.IsChecked = on;
        }
        foreach (var child in e.Children) item.Items.Add(Item(child, perform));
        if (e.Action is { } action && e.Children.Count == 0) item.Click += (_, _) => perform(action);
        return item;
    }

    /// Re-applies a fresh model to an open menu's shared rows: titles, ticks, badges and
    /// the update row change in place; the rows themselves stay.
    public static void Refresh(ItemCollection items, IReadOnlyList<AppMenuEntry> entries, Action<AppMenuAction> perform)
    {
        var byId = Flatten(entries).ToDictionary(e => e.Id);
        foreach (var item in items.OfType<MenuItem>())
        {
            if (item.Tag is not string id || !byId.TryGetValue(id, out var e)) continue;
            if (e.Status is { } status && item.Header is KeepAwakeStatusView view) { view.Update(status); continue; }
            item.Header = e.Title;
            item.ToolTip = e.ToolTip;
            item.InputGestureText = e.Badge ?? e.KeyEquivalent;
            item.IsEnabled = e.Enabled;
            if (e.On is { } on) item.IsChecked = on;
            if (item.Items.Count > 0) Refresh(item.Items, e.Children, perform);
        }
    }

    private static IEnumerable<AppMenuEntry> Flatten(IEnumerable<AppMenuEntry> entries)
        => entries.SelectMany(e => new[] { e }.Concat(Flatten(e.Children)));
}
