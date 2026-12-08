using AgentBar.Core.Agents;
using AgentBar.Core.Sessions;
using AgentBar.Core.Usage;

namespace AgentBar.Core.Extras;

/// Carry a session's work over to another agent — most of all when its quota is about
/// to run out and the forecast says so.
///
/// It is the launcher, filled in: the same project, another agent, and a prompt that
/// says what the first one was doing. Nothing more. The prompt is on screen in the
/// launcher before anything runs, Return is still the person's, and the new session
/// starts beside the old one rather than replacing it — the old one is not stopped,
/// told anything, or touched.
///
/// The prompt quotes two things: the person's own last prompt, and the agent's last
/// recap. The recap is the agent's words, so it goes in quoted, cut to one short line,
/// and only into a field the person reads before pressing Return.
public static class Handoff
{
    /// The quota a session draws on, as `UsageCenter` names its provider.
    public static string? Provider(string agentId) => agentId switch
    {
        "claude" => "Claude",
        "codex" => "Codex",
        "copilot" => "Copilot",
        _ => null,
    };

    /// When this session's quota runs out at the current pace, if that is within half an
    /// hour — the moment to think about carrying on elsewhere. Null for a session that is
    /// not working, or whose provider says nothing that soon. `forecast` is overridable so
    /// the choice is testable without a live pace; the app passes `UsagePace.Shared`.
    public static UsagePace.Forecast? RunningOut(Session s, IReadOnlyList<UsageCenter.Reading> readings,
                                                 Func<string, UsageWindow, UsagePace.Forecast?>? forecast = null,
                                                 DateTimeOffset? now = null)
    {
        var at = now ?? DateTimeOffset.UtcNow;
        if (!(s.State.IsWorking() || s.State == SessionState.Done) || s.Decayed || s.Entrypoint == "cloud") return null;
        if (Provider(s.AgentId) is not { } p || readings.FirstOrDefault(r => r.Provider == p) is not { } reading) return null;
        var fit = forecast ?? ((provider, w) => UsagePace.Shared.ForecastFor(provider, w));
        return reading.Windows
            .Where(w => !w.Expired(at))
            .Select(w => fit(p, w))
            .OfType<UsagePace.Forecast>()
            .Where(f => UsagePace.Urgent(f, at))
            .OrderBy(f => f.RunsOutAt)
            .FirstOrDefault();
    }

    /// The agents it can go to: every one this PC can start, except the one it is
    /// leaving — those that take a prompt first, because the point is the prompt.
    public static List<Agent> Targets(Session s, IReadOnlyList<Agent> launchable)
    {
        var others = launchable.Where(a => a.Id != s.AgentId).ToList();
        return others.Where(a => a.TakesPrompt).Concat(others.Where(a => !a.TakesPrompt)).ToList();
    }

    /// One line the next agent can start from. One line because the launcher's field is
    /// one line, and what is not on screen is not read.
    public static string Prompt(Session s)
    {
        var task = Clip(s.Prompt, 160);
        var recap = Clip(s.Recap, 140);
        var outp = $"Pick up where {s.Agent.Name} left off in {(s.Project.Length == 0 ? "this project" : s.Project)}.";
        outp += task.Length == 0 ? " I'll tell you what the task was if it isn't clear." : $" The task: “{task}”.";
        if (recap.Length > 0) outp += $" Its last update: “{recap}”.";
        outp += " Look at `git status` and `git diff` first to see what has already changed, then carry on.";
        return outp;
    }

    /// One line, at most `max` characters, cut at a word.
    public static string Clip(string s, int max)
    {
        var one = string.Join(" ", s.Split('\n', '\r').Select(l => l.Trim()).Where(l => l.Length > 0))
            .Replace("“", "\"").Replace("”", "\"");
        if (one.Length <= max) return one;
        var cut = one[..(max - 1)];
        var space = cut.LastIndexOf(' ');
        var word = space >= 0 ? cut[..space] : cut;
        return (word.Length > max / 2 ? word : cut) + "…";
    }

    /// What the launcher is filled with.
    public static URLCommands.Prefill Fill(Session s, Agent to) => new(s.Cwd, to.Id, Prompt(s));

    /// Whether a session can be carried over at all: it has a folder on this PC.
    public static bool CanHandOff(Session s, Func<string, bool> directoryExists) =>
        s.Entrypoint != "cloud" && s.Cwd.Length > 0 && directoryExists(s.Cwd);

    /// One row of the "Continue in" menu both surfaces show. `Agent` null is "Copy Handoff
    /// Prompt"; a header is disabled and plain.
    public sealed record MenuItem(string Title, string? Tooltip, Agent? Agent, bool IsHeader = false, bool IsCopy = false);

    /// The items for `s`, or none when it cannot be carried anywhere. `runsOutIn` is the
    /// quota forecast's "in 20 min" when the usage port says the provider is about to run
    /// out; the menu then says why it is offering this.
    public static List<MenuItem> Menu(Session s, IReadOnlyList<Agent> launchable, Func<string, bool> directoryExists,
                                      string? runsOutIn = null)
    {
        if (!CanHandOff(s, directoryExists)) return new List<MenuItem>();
        var targets = Targets(s, launchable);
        if (targets.Count == 0) return new List<MenuItem>();
        var project = s.Project.Length == 0 ? "this project" : s.Project;
        var items = new List<MenuItem>
        {
            new(runsOutIn is null ? "Continue in" : $"{s.Agent.Name} runs out ~{runsOutIn} — continue in", null, null, IsHeader: true),
        };
        foreach (var agent in targets)
        {
            items.Add(new MenuItem(agent.Name + "…",
                agent.TakesPrompt
                    ? $"Opens the launcher in {project} with {agent.Name} and a prompt that says where {s.Agent.Name} got to. Enter starts it."
                    : $"{agent.Name} takes no prompt on the command line: the launcher opens it in {project}, and the prompt is on the clipboard.",
                agent));
        }
        items.Add(new MenuItem("Copy Handoff Prompt", null, null, IsCopy: true));
        return items;
    }
}
