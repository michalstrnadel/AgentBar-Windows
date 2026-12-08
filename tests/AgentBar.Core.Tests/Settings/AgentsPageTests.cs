using AgentBar.Core.Settings;
using AgentBar.Core.Wiring;
using static AgentBar.Core.Settings.AgentsPage;

namespace AgentBar.Core.Tests.Settings;

/// The words on Settings ▸ Agents. The switch says what AgentBar did; the line beside
/// it says whether that worked, and that is the part worth pinning down.
public class AgentsPageTests
{
    private const double Now = 1_790_000_000;
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;

    private static HistoryRow Row(string agent, double ended, string name = "") => new(agent, name, ended);

    private static PluginInventory.Plugin Plugin(string name, PluginInventory.Kind kind,
                                                 PluginInventory.Event[]? events = null, params string[] dirs) => new()
    {
        Key = name + "@m", Name = name, InstallPath = "/p/" + name, Kind = kind,
        Events = events ?? Array.Empty<PluginInventory.Event>(), ConfigDirs = dirs.ToList(),
    };

    /// The mod starts off, so its off line is the one most people read: it says what
    /// switching on buys, not merely that it is off.
    [Fact]
    public void TheModsLineSaysWhatTurningItOnBuys()
    {
        string S(bool present = true, bool supported = true, bool off = false, double? last = null) =>
            ModState(present, supported, off, last, Now, Utc);
        Assert.Equal("Not on this PC", S(present: false));
        Assert.Equal($"Needs Claude Code {ClaudeModWiring.MinimumVersion} or later", S(supported: false, off: true));
        Assert.Equal("Off — turn on to see what Claude Code runs without asking you, and its live quota", S(off: true));
        Assert.StartsWith("On · reported today", S(last: Now - 30));
        Assert.StartsWith("On · no report yet", S());
    }

    [Fact]
    public void ThePluginsCardSpeaksForEveryState()
    {
        Assert.Equal("No plugin can answer Claude Code's prompts for you.", PluginsEmpty);
        Assert.Null(AlsoLoaded(Array.Empty<PluginInventory.Plugin>()));
        var weather = Plugin("token-weather", PluginInventory.Kind.Mod,
            new[] { new PluginInventory.Event("ui.render", "component", "AbovePrompt") }, "/h/.claude-work");
        var figma = Plugin("figma", PluginInventory.Kind.Other);
        Assert.Equal("Also loaded: token-weather (draws in the terminal), figma.", AlsoLoaded(new[] { weather, figma }));
        var blast = Plugin("blast-radius", PluginInventory.Kind.Mod,
            new[] { new PluginInventory.Event("tool.call", "tool", "Bash") }, "/h/.claude-work", "/h/.claude");
        Assert.Equal("Can hold or refuse Bash commands before they run · in ~/.claude-work, ~/.claude.",
            PluginDetail(blast, showDirs: true, home: "/h"));
        Assert.Equal("Can hold or refuse Bash commands before they run.", PluginDetail(blast, showDirs: false, home: "/h"));
        Assert.Equal("Mod", PluginBadge(blast));
        Assert.True(ShowsDirs(new[] { blast }));
        Assert.False(ShowsDirs(new[] { weather }));
        var many = Enumerable.Range(0, 10).Select(i => Plugin($"p{i}", PluginInventory.Kind.Other)).ToList();
        Assert.EndsWith(", and 2 more.", AlsoLoaded(many));
    }

    [Fact]
    public void TheLineSaysWhatTheSwitchCannot()
    {
        Assert.Equal("Not on this PC", State(false, false, null, Now, Utc));
        Assert.Equal("Off — your choice", State(true, true, Now, Now, Utc));
        Assert.Equal("Wired · no session yet", State(true, false, null, Now, Utc));
        Assert.StartsWith("Wired · last session", State(true, false, Now - 30, Now, Utc));
    }

    /// Calendar days: 23:50 yesterday is "yesterday", not "today" and not "0 days".
    [Fact]
    public void AgoCountsCalendarDays()
    {
        var now = Now - Now % 86_400 + 600;
        Assert.Equal("last session today", Ago(now - 300, now, Utc));
        Assert.Equal("last session yesterday", Ago(now - 1_200, now, Utc));
        Assert.Equal("last session 3 days ago", Ago(now - 3 * 86_400, now, Utc));
        Assert.Equal("last session today", Ago(now + 500, now, Utc));
    }

    [Fact]
    public void TheNewestSessionWins()
    {
        var last = LastSessions(new[] { Row("claude", 10), Row("claude", 30), Row("codex", 20) });
        Assert.Equal(new Dictionary<string, double> { ["claude"] = 30, ["codex"] = 20 }, last);
    }

    /// Only agents with no integration of their own, newest first, by the name each
    /// gave itself — a known agent is already on the card with its switch.
    [Fact]
    public void OwnAgentsAreTheOnesNobodyWired()
    {
        var names = OwnAgents(new[]
        {
            Row("claude", 50), Row("aider", 10, "Aider"), Row("goose", 40, "Goose"), Row("aider", 30, "Aider"),
        });
        Assert.Equal(new[] { "Goose", "Aider" }, names);
        Assert.Equal("Seen this month: Goose, Aider.", OwnAgentsNote(names));
        Assert.StartsWith("None yet.", OwnAgentsNote(Array.Empty<string>()));
    }

    [Fact]
    public void HistoryIsReadForItsThreeFieldsAndBadLinesSkipped()
    {
        using var dir = new TempDir("agentbar-agents");
        var p = dir.File("history.jsonl",
            "{\"agent\":\"aider\",\"agentName\":\"Aider\",\"endedAt\":5}\nnot json\n{\"agent\":7}\n{\"agent\":\"codex\"}\n");
        Assert.Equal(new[] { new HistoryRow("aider", "Aider", 5), new HistoryRow("codex", "", 0) }, ReadHistory(p));
        Assert.Empty(ReadHistory(Path.Combine(dir.Path, "missing.jsonl")));
    }

    /// The example is pasted into a shell; it must use only what `report` accepts.
    [Fact]
    public void TheExampleUsesTheRealFlags()
    {
        Assert.Contains("agentbar report --agent aider", Example);
        Assert.Contains("--state end", Example);
        Assert.DoesNotContain("--state permission", Example);
    }

    [Fact]
    public void PathsUnderTheHomeAreShortened()
    {
        Assert.Equal("~\\.codex\\hooks.json", Tilde("C:\\Users\\me\\.codex\\hooks.json", "C:\\Users\\me"));
        Assert.Equal("~/.claude", Tilde("/h/.claude", "/h"));
        Assert.Equal("~", Tilde("/h", "/h"));
        Assert.Equal("/hx/.claude", Tilde("/hx/.claude", "/h"));
    }
}
