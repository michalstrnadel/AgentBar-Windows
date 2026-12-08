using System.Globalization;
using System.Text.Json;
using AgentBar.Core.Agents;
using AgentBar.Core.Home;
using AgentBar.Core.Wiring;

namespace AgentBar.Core.Settings;

/// What Settings ▸ Agents says, worked out from history and the wiring switches without
/// a window — so every sentence on the page can be tested. The window builds the rows;
/// this decides their words.
///
/// The page answers the two questions someone has about an agent: is AgentBar wired
/// into it, and is it actually reporting. The second is what the switch alone cannot
/// say — a wired agent that never shows up is the shape of a broken integration, and
/// "last session today" beside the switch settles it at a glance.
public static class AgentsPage
{
    /// One finished session, as much of `history.jsonl` as this page reads. The history
    /// store itself is the recap port's (`HistoryStore`); the page reads only these.
    public sealed record HistoryRow(string Agent, string AgentName, double EndedAt)
    {
        public string ResolvedName => AgentBar.Core.Agents.Agent.ById(Agent, AgentName).Name;
    }

    /// `history.jsonl` for those three fields; a line that will not parse is skipped.
    public static List<HistoryRow> ReadHistory(string? path = null)
    {
        path ??= AgentBarHome.PathOf("history.jsonl");
        var rows = new List<HistoryRow>();
        try
        {
            if (!File.Exists(path)) return rows;
            foreach (var line in File.ReadLines(path))
            {
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var o = doc.RootElement;
                    if (o.ValueKind != JsonValueKind.Object) continue;
                    if (!o.TryGetProperty("agent", out var a) || a.ValueKind != JsonValueKind.String) continue;
                    var name = o.TryGetProperty("agentName", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
                    var ended = o.TryGetProperty("endedAt", out var e) && e.ValueKind == JsonValueKind.Number ? e.GetDouble() : 0;
                    rows.Add(new HistoryRow(a.GetString() ?? "", name, ended));
                }
                catch (JsonException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return rows;
    }

    /// The line beside an integration's switch.
    public static string State(bool present, bool off, double? lastSession, double now, TimeZoneInfo? zone = null)
    {
        if (!present) return "Not on this PC";
        if (off) return "Off — your choice";
        if (lastSession is not { } last || last <= 0) return "Wired · no session yet";
        return "Wired · " + Ago(last, now, zone);
    }

    /// "today", "yesterday", "3 days ago" — in calendar days, because "last session 1 day
    /// ago" for something that happened at 23:50 yesterday reads as a lie.
    public static string Ago(double t, double now, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var then = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds((long)(t * 1000)), zone).Date;
        var today = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds((long)(now * 1000)), zone).Date;
        var days = Math.Max(0, (int)(today - then).TotalDays);
        return days switch
        {
            0 => "last session today",
            1 => "last session yesterday",
            _ => $"last session {days} days ago",
        };
    }

    /// The newest end per agent id, for every agent in `records`.
    public static Dictionary<string, double> LastSessions(IEnumerable<HistoryRow> records)
    {
        var output = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var r in records)
            if (r.EndedAt > output.GetValueOrDefault(r.Agent)) output[r.Agent] = r.EndedAt;
        return output;
    }

    /// Agents that reported through `agentbar report` (or any bridge) rather than a hook
    /// AgentBar installed, newest first, each by the name it gave itself. They have no
    /// switch — nothing was wired into them — so this list is the only place the page can
    /// show that they are there.
    public static List<string> OwnAgents(IEnumerable<HistoryRow> records, int limit = 6)
    {
        var known = Agent.All.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        var newest = new Dictionary<string, (string Name, double At)>(StringComparer.Ordinal);
        foreach (var r in records)
        {
            if (known.Contains(r.Agent) || r.Agent.Length == 0) continue;
            if (r.EndedAt >= (newest.TryGetValue(r.Agent, out var n) ? n.At : -1))
                newest[r.Agent] = (r.ResolvedName, r.EndedAt);
        }
        return newest.Values.OrderByDescending(v => v.At).Take(limit).Select(v => v.Name).ToList();
    }

    /// The line under "Your own agent".
    public static string OwnAgentsNote(IReadOnlyList<string> names) => names.Count == 0
        ? "None yet. Anything that can run a command can appear here — it shows up under its own name, with nothing to switch on."
        : "Seen this month: " + string.Join(", ", names) + ".";

    // MARK: - The Claude Code mod

    /// The line under the mod's switch. It starts off, so the off line is the one most
    /// people read, and it says what switching on buys rather than only that it is off.
    public static string ModState(bool present, bool supported, bool off, double? lastReport, double now,
                                  TimeZoneInfo? zone = null)
    {
        if (!present) return "Not on this PC";
        if (!supported) return $"Needs Claude Code {ClaudeModWiring.MinimumVersion} or later";
        if (off) return "Off — turn on to see what Claude Code runs without asking you, and its live quota";
        if (lastReport is not { } last || last <= 0) return "On · no report yet — it starts with the next Claude Code session";
        return "On · " + Ago(last, now, zone).Replace("last session", "reported");
    }

    // MARK: - Plugins that can answer for you

    public const string PluginsTitle = "Claude Code plugins that can answer for you";
    public const string PluginsLoading = "Reading your Claude Code plugins…";
    public const string PluginsEmpty = "No plugin can answer Claude Code's prompts for you.";
    /// Under the card: why the card exists at all.
    public const string PluginsFootnote = "A plugin that answers settles the prompt inside Claude Code: it never "
        + "reaches AgentBar, and no rule of yours was asked. With the Claude Code mod on, what "
        + "one decides before a prompt is due lands in your record, marked as a hook's; a hook "
        + "that answers the prompt itself does not.";

    /// The line under a plugin's name: what it can do, and where it is enabled when more
    /// than one Claude config dir is in play.
    public static string PluginDetail(PluginInventory.Plugin p, bool showDirs, string? home = null)
    {
        home ??= AgentBarHome.RealHome;
        var sentence = p.Sentence;
        var s = sentence.Length == 0 ? "" : char.ToUpper(sentence[0], CultureInfo.InvariantCulture) + sentence[1..];
        if (showDirs && p.ConfigDirs.Count > 0)
            s += " · in " + string.Join(", ", p.ConfigDirs.Select(d => Tilde(d, home)));
        return s + ".";
    }

    /// The small tag beside a plugin: what kind of thing it is, and whether its hooks
    /// were read by Claude Code or guessed from the source.
    public static string PluginBadge(PluginInventory.Plugin p) => p.Kind switch
    {
        PluginInventory.Kind.Mod => p.Estimated ? "Mod · from source" : "Mod",
        PluginInventory.Kind.Hooks => "Hook",
        _ => "Plugin",
    };

    /// Whether to name config dirs: only when the plugins span more than one.
    public static bool ShowsDirs(IEnumerable<PluginInventory.Plugin> plugins) =>
        plugins.SelectMany(p => p.ConfigDirs).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;

    /// The dim line after the answering ones: everything else that is loaded, each with a
    /// word on what it does when there is one. Null when there is nothing.
    public static string? AlsoLoaded(IReadOnlyList<PluginInventory.Plugin> plugins, int limit = 8)
    {
        var rest = plugins.Where(p => !p.CanAnswer).ToList();
        if (rest.Count == 0) return null;
        var named = rest.Take(limit).Select(p =>
        {
            var note = p.Ours ? "observes only" : PluginInventory.Note(p.Kind, p.Events);
            return note is null ? p.Name : $"{p.Name} ({note})";
        });
        var more = rest.Count > limit ? $", and {rest.Count - limit} more" : "";
        return "Also loaded: " + string.Join(", ", named) + more + ".";
    }

    /// `~\…` rather than `C:\Users\name\…`: the part of the path that says something.
    public static string Tilde(string path, string home)
    {
        if (string.Equals(path, home, StringComparison.OrdinalIgnoreCase)) return "~";
        foreach (var sep in new[] { '\\', '/' })
            if (path.StartsWith(home + sep, StringComparison.OrdinalIgnoreCase)) return "~" + path[home.Length..];
        return path;
    }

    /// What **Copy example** puts on the clipboard: a wrapper that shows any command as a
    /// session for as long as it runs. PowerShell, the shell every Windows has; short
    /// enough to read before pasting.
    public const string Example =
        "# Show any command in AgentBar while it runs — e.g. aider, goose, a script.\r\n"
        + "agentbar report --agent aider --name Aider --state thinking --label \"Working\" --pid $PID\r\n"
        + "aider @args; $code = $LASTEXITCODE\r\n"
        + "agentbar report --agent aider --state end\r\n"
        + "exit $code\r\n";

    /// The note under the page: what a switch does to an agent's files.
    public const string Footnote = "Before AgentBar writes into an agent's settings it keeps the file as it was, "
        + "beside it. Switching an agent off takes out only AgentBar's own entries; sessions already "
        + "running keep their hooks until they end.";
}
