using AgentBar.Core.Agents;

namespace AgentBar.Core.Extras;

/// The launcher panel's decisions, without the window (`LauncherPanel` on macOS keeps
/// them in the view controller; here the WPF panel only draws this).
///
/// A third surface, and the only one the user summons rather than the app showing. It
/// takes no space until a keystroke asks for it, it closes the moment it loses focus,
/// and it never appears on its own — the conditions rule 2 sets for anything beyond the
/// tray icon and the island. What a link may do to it is fill it in, never press Return.
public sealed class LauncherPanelState
{
    public List<(string Project, string Cwd)> Projects { get; private set; } = new();
    public List<Agent> Agents { get; private set; } = new();
    public int ChosenProject { get; private set; }
    public int ChosenAgent { get; private set; }

    /// True while what is in the panel came from an `agentbar://new-task` link rather
    /// than from the person. The hint says so for as long as the panel is open: choosing
    /// another project does not make the prompt theirs.
    public bool FromLink { get; private set; }
    /// False while a link-filled panel has not been confirmed. The field is focused
    /// either way; what changes is what the first Return does. A page that opened the
    /// link can also tell you to "press Enter to continue", so for a link the first
    /// Return only arms the panel — and only once it has been on screen long enough to be
    /// read. Editing the prompt arms it too: then it is your prompt.
    public bool Armed { get; private set; } = true;
    /// The agent a handoff came from (`Handoff`): the prompt was written by AgentBar from
    /// that session, so the hint says so — but it came from a click the person made, so
    /// one Return starts it, as for anything they chose.
    public string? HandedFrom { get; private set; }
    public double ShownAt { get; private set; } = double.NegativeInfinity;

    public const int MaxProjects = 6;

    /// The panel, filled in — or plain. Returns the text the field should now hold, or
    /// null to keep what is typed.
    ///
    /// Filled in and nothing more: the panel still waits for Return, exactly as if the
    /// person had typed it all, because the link that filled it may have come from any
    /// web page (see `URLCommands`). The parser has already refused a `cwd` that is not an
    /// absolute, existing directory; here a directory that is not among the recent
    /// projects joins them at the front, so what will run is on screen and selected
    /// rather than implied. An agent id this PC cannot start is dropped and the usual
    /// first agent stays chosen.
    public string? Show(URLCommands.Prefill? prefill, string? handedFrom, bool visibleWithText,
                        List<(string Project, string Cwd)> projects, List<Agent> agents, double now)
    {
        Projects = projects;
        Agents = agents;
        ChosenProject = 0;
        ChosenAgent = 0;
        if (prefill?.Cwd is { } cwd)
        {
            var i = Projects.FindIndex(p => string.Equals(p.Cwd, cwd, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) ChosenProject = i;
            else
            {
                Projects.Insert(0, (Launcher.LastComponent(cwd), cwd));
                if (Projects.Count > MaxProjects) Projects.RemoveAt(Projects.Count - 1);
            }
        }
        if (prefill?.Agent is { } id)
        {
            var i = Agents.FindIndex(a => a.Id == id);
            if (i >= 0) ChosenAgent = i;
        }
        // A link arriving while the panel is open with something typed in it must not
        // replace what the person wrote. A plain show over a panel that kept its text
        // keeps what that text is: a link-filled prompt opened again from the menu or the
        // hotkey is still one the person did not write, and still owes its second Return.
        var keepTyped = visibleWithText;
        if (prefill is not null || !keepTyped)
        {
            FromLink = prefill is not null && handedFrom is null;
            Armed = !FromLink;
            HandedFrom = keepTyped ? null : handedFrom;
        }
        ShownAt = now;
        return keepTyped ? null : prefill?.Prompt ?? "";
    }

    /// Return in the field. True: start it now.
    public bool Return(double now)
    {
        if (Armed) return true;
        // The first Return confirms you have seen it; a second, deliberate one starts it.
        // A Return inside the first second is the one that was already on its way when
        // the panel appeared, and does nothing.
        if (now - ShownAt > 1) Armed = true;
        return false;
    }

    /// Typing into a link-filled prompt makes it yours: it no longer needs the extra
    /// confirmation a prompt you did not write does.
    public void TextEdited()
    {
        if (FromLink && !Armed) Armed = true;
    }

    public void ChooseProject(int i) { if (i >= 0 && i < Projects.Count) ChosenProject = i; }
    public void ChooseAgent(int i) { if (i >= 0 && i < Agents.Count) ChosenAgent = i; }

    /// The pills by keyboard: ↑ and ↓ walk the projects, Tab and Shift+Tab the agents.
    public void StepProject(int by) => ChosenProject = Step(ChosenProject, by, Projects.Count);
    public void StepAgent(int by) => ChosenAgent = Step(ChosenAgent, by, Agents.Count);
    private static int Step(int i, int by, int count) => count == 0 ? i : (i + by % count + count) % count;

    /// What Return would start, or null when there is nothing to start in.
    public Launcher.Task? Task(string prompt) =>
        ChosenAgent < Agents.Count && ChosenProject < Projects.Count
            ? new Launcher.Task(Agents[ChosenAgent], Projects[ChosenProject].Cwd, prompt) : null;

    /// Says what Return will do, including when it will not do all of it. An agent that
    /// cannot be handed a prompt says so here rather than swallowing what you typed.
    public string Hint()
    {
        if (ChosenAgent >= Agents.Count || ChosenProject >= Projects.Count)
            return Projects.Count == 0 ? "Nothing to start in yet · Esc closes" : "Enter starts · Esc closes";
        var agent = Agents[ChosenAgent];
        var project = Projects[ChosenProject];
        var text = $"Enter opens {agent.Name} in {project.Project}";
        if (!agent.TakesPrompt) text += " — it takes no prompt on the command line, so type it there";
        // Said before anything else, because it is the thing to check first: a prompt the
        // person did not type is one they have to read.
        if (FromLink)
            text = Armed ? "From a link · " + text : "From a link — read it, then Enter twice · " + text;
        else if (HandedFrom is { } from)
            text = $"Carrying on from {from} — read it first · " + text;
        // The keys, once there is more than one thing to choose between.
        var keys = new[] { Projects.Count > 1 ? "↑↓ project" : null, Agents.Count > 1 ? "Tab agent" : null }
            .Where(k => k is not null).ToList();
        return text + (keys.Count == 0 ? "" : " · " + string.Join(" · ", keys)) + " · Esc closes";
    }

    /// The two outcomes that are not "it started" get said out loud. A launcher that
    /// quietly does nothing is worse than no launcher. Null for `Started`.
    public static (string Title, string Body)? Report(Launcher.Outcome outcome) => outcome switch
    {
        Launcher.Outcome.Copied => ("The prompt can't be handed over safely",
            "The command is on your clipboard — paste it into the console that just opened (Ctrl+V)."),
        Launcher.Outcome.NoCli => ("That agent isn't installed here", "AgentBar found no command for it on this PC."),
        _ => null,
    };

    public const string NoAgentTitle = "No agent to start";
    public const string NoAgentBody =
        "AgentBar found no supported agent's command line on this PC. It looks in %USERPROFILE%\\.local\\bin, "
        + "%APPDATA%\\npm and your PATH. Install Claude Code, Codex, Gemini CLI or another supported agent, then try again.";
}
