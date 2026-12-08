using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AgentBar.Awake;
using AgentBar.Core.Settings;
using AgentBar.Core.Wiring;
using AgentBar.Surfaces;

namespace AgentBar.Settings;

/// Settings ▸ Agents (one switch per agent, the record of what those switches wrote, and
/// the agents nobody had to wire) and the Claude Code page's plugin card. All three
/// answer "which of my tools does AgentBar see, and what did it do to them".
public sealed partial class SettingsWindow
{
    /// The plugin card's last reading (`PluginInventory`), null until the first lands;
    /// the page shows a loading line meanwhile. Read again when it is older than a
    /// minute, so a plugin installed while Settings was closed shows up.
    private List<PluginInventory.Plugin>? _plugins;
    private DateTime? _pluginsReadAt;
    private bool _pluginsReading;

    /// The Agents card from scratch: one row per `Diagnostics.Integrations`, a switch on
    /// each (disabled where the agent is not installed), and the changes row last.
    private void SyncAgents()
    {
        var off = WiringPrefs.EffectiveDisabled();
        var history = AgentsPage.ReadHistory();
        var last = AgentsPage.LastSessions(history);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        var rows = new List<FrameworkElement>();
        foreach (var i in Diagnostics.Integrations)
        {
            var present = i.IsPresent();
            AwakeSwitch? toggle = null;
            toggle = SettingsChrome.Toggle($"Wire AgentBar into {i.Name}", () => ToggleAgent(i, toggle!));
            toggle.On = present && !off.Contains(i.Id);
            toggle.IsEnabled = present;
            // The mod's line is a sentence, not a status: it is the one switch that
            // starts off, so the line says what turning it on buys. It goes under the
            // name, where a sentence fits, rather than beside the switch.
            if (i.Id == ClaudeModWiring.Id)
            {
                var supported = ClaudeModWiring.Supports(ClaudeModWiring.InstalledCLIVersion());
                toggle.IsEnabled = present && supported;
                if (!supported) toggle.On = false;
                rows.Add(SettingsChrome.Row(i.Name, AgentsPage.ModState(present, supported, off.Contains(i.Id),
                    ClaudeModWiring.NewestReport(), now), toggle));
                continue;
            }
            // The state beside the switch rather than under the name: one line a row
            // keeps eight agents a card, not a page.
            var state = SettingsChrome.Caption(AgentsPage.State(present, off.Contains(i.Id),
                last.TryGetValue(i.Id, out var t) ? t : null, now));
            rows.Add(SettingsChrome.Row(i.Name, null, SettingsChrome.Horizontal(state, toggle)));
        }
        // No subtitle: the caption column leaves room for a switch, not for a button this
        // wide, and the page's footnote says the rest.
        rows.Add(SettingsChrome.Row("Changes to your agents' settings", null, Detach(_configChanges)));

        var note = SettingsChrome.Caption(AgentsPage.OwnAgentsNote(AgentsPage.OwnAgents(history)));
        var own = SettingsChrome.Card(
            SettingsChrome.Row("Your own agent",
                               "Any tool can report itself with `agentbar report` and appear with its own name. Nothing to wire, no switch.",
                               Detach(_copyExample)),
            Note(note));
        _agentsHost.Children.Clear();
        _agentsHost.Children.Add(SettingsChrome.Card(rows.ToArray()));
        _agentsHost.Children.Add(own);
        SyncPlugins();
        RefreshPluginsIfStale();
    }

    /// A control kept across rebuilds leaves its old row before it joins the new one.
    private static T Detach<T>(T element) where T : FrameworkElement
    {
        switch (element.Parent)
        {
            case Panel p: p.Children.Remove(element); break;
            case Decorator d: d.Child = null; break;
            case ContentControl c: c.Content = null; break;
        }
        return element;
    }

    /// A switch is a request, not the change: it opens the changes sheet on what
    /// switching would write, and only **Apply** writes it. Cancel puts it back.
    private void ToggleAgent(Diagnostics.Integration i, AwakeSwitch toggle)
    {
        var wire = toggle.On;
        var applied = ConfigChangesSheet.Present(this, new ConfigChanges.Mode.Toggle(i.Id, i.Name, wire));
        SyncAgents();
        if (applied) _diagnostics.Refresh();
    }

    /// The Claude Code page's plugin card, from the last reading.
    private void SyncPlugins()
    {
        _pluginsHost.Children.Clear();
        _pluginsHost.Children.Add(SettingsChrome.Header(AgentsPage.PluginsTitle));
        _pluginsHost.Children.Add(SettingsChrome.Card(PluginRows().ToArray()));
        var foot = SettingsChrome.Caption(AgentsPage.PluginsFootnote);
        foot.TextWrapping = TextWrapping.Wrap;
        foot.Margin = new Thickness(4, 2, 4, 0);
        _pluginsHost.Children.Add(foot);
    }

    /// One row per plugin that can answer Claude Code's prompts, then a dim line naming
    /// everything else that is loaded — or the loading line, or the empty one.
    private IEnumerable<FrameworkElement> PluginRows()
    {
        if (_plugins is not { } plugins)
        {
            yield return Note(AgentsPage.PluginsLoading);
            yield break;
        }
        var answering = plugins.Where(p => p.CanAnswer).ToList();
        var showDirs = AgentsPage.ShowsDirs(plugins);
        foreach (var p in answering)
            yield return SettingsChrome.Row(p.Name, AgentsPage.PluginDetail(p, showDirs), Badge(AgentsPage.PluginBadge(p)));
        if (answering.Count == 0)
        {
            var empty = SettingsChrome.Title(AgentsPage.PluginsEmpty, 12.5);
            empty.TextWrapping = TextWrapping.Wrap;
            yield return SettingsChrome.CustomRow(empty, minHeight: 0);
        }
        if (AgentsPage.AlsoLoaded(plugins) is { } rest) yield return Note(rest);
    }

    /// A small rounded tag, quiet enough to sit where a switch would.
    private static FrameworkElement Badge(string text) => new Border
    {
        BorderBrush = SettingsChrome.Frozen(Color.FromArgb(0x40, 0x80, 0x80, 0x80)),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(5),
        Padding = new Thickness(7, 2, 7, 2),
        Child = new TextBlock { Text = text, FontSize = 10.5, FontWeight = FontWeights.Medium, Foreground = SettingsChrome.Secondary },
    };

    /// Reads the plugins off the UI thread — `claude plugin validate` may take a few
    /// seconds per mod the first time — and redraws the card when it lands.
    private void RefreshPluginsIfStale()
    {
        if (_pluginsReading || (_pluginsReadAt is { } at && DateTime.UtcNow - at < TimeSpan.FromSeconds(60))) return;
        _pluginsReading = true;
        PluginInventory.Load().ContinueWith(t =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                _pluginsReading = false;
                _pluginsReadAt = DateTime.UtcNow;
                _plugins = t.IsCompletedSuccessfully ? t.Result : new List<PluginInventory.Plugin>();
                SyncPlugins();
            });
        }, TaskScheduler.Default);
    }

    /// The wrapper from `AgentsPage.Example`, on the clipboard. The button says so for a
    /// moment rather than opening anything.
    private void CopyExample()
    {
        try { Clipboard.SetText(AgentsPage.Example); }
        catch (System.Runtime.InteropServices.COMException) { return; }
        _copyExample.Content = "Copied";
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        timer.Tick += (_, _) => { timer.Stop(); _copyExample.Content = "Copy example"; };
        timer.Start();
    }
}
