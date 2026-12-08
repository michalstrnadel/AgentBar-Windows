using System.Text.Json;
using AgentBar.Core.Agents;
using AgentBar.Core.Games;
using AgentBar.Core.Surfaces;

namespace AgentBar.Core.Settings;

/// The welcome window's decisions, without the window (`WelcomeWindow` on macOS): when it
/// shows, and what each of its lines says.
///
/// First-run window: says where AgentBar lives, lets the person pick the surface it shows
/// itself on, and names the agents whose hooks were wired. Shown on the first launch, on
/// later ones only if the person ticks the box, and from the menu (as Appearance).
public static class WelcomeFlow
{
    public const string ShowKey = "showWelcomeOnLaunch";
    public const string ShownKey = "welcomeShownOnce";

    /// What a launch nobody made by hand passes: a hook starting AgentBar for an agent's
    /// session (Claude Code's after every `/compact` too, when the app had gone), or an
    /// update relaunching it. `ShowOnLaunch` is about the person opening AgentBar; an
    /// agent starting must not put a window over their work — that is a window unfolding
    /// on its own (rule 2, macOS 1.44.3).
    public const string BackgroundLaunchArgument = "--background";

    /// A fresh install gets it once. After that it is the person's choice: a window that
    /// took focus on every launch — including the silent relaunch an update waits for
    /// you to step away to make — is a window unfolding over the screen on its own.
    public static bool ShowOnLaunch(IPrefsStore d) => d.GetBool(ShowKey) ?? !(d.GetBool(ShownKey) ?? false);

    public static void SetShowOnLaunch(IPrefsStore d, bool on) => d.SetBool(ShowKey, on);

    /// Whether this launch shows the window: a first run always does, however it started
    /// — that is the one time it is the point — and after that only a launch the person
    /// made, when they asked for it on every launch.
    public static bool ShowsOnLaunch(IReadOnlyList<string> arguments, IPrefsStore d)
    {
        var firstRun = d.GetBool(ShowKey) is null && !(d.GetBool(ShownKey) ?? false);
        if (firstRun) return true;
        if (arguments.Contains(BackgroundLaunchArgument, StringComparer.OrdinalIgnoreCase)) return false;
        return ShowOnLaunch(d);
    }

    public static void MarkShownOnce(IPrefsStore d) => d.SetBool(ShownKey, true);

    /// An install that has run before has seen this window already. Called before
    /// anything this launch writes a preference, while an empty settings file still
    /// means a copy that has never run here. `domain`: the keys settings.json held when
    /// this launch started (null: no file).
    public static void SeedForExistingInstall(IReadOnlyCollection<string>? domain, IPrefsStore d)
    {
        if (domain is null || domain.Count == 0 || d.GetBool(ShownKey) is not null) return;
        MarkShownOnce(d);
    }

    /// The keys a settings file holds right now; null when there is no readable file.
    /// Read once at launch, before anything writes, so "empty" means "never ran here".
    public static IReadOnlyCollection<string>? Domain(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return Array.Empty<string>();
            return doc.RootElement.EnumerateObject().Select(p => p.Name).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    // MARK: - Words

    /// `firstRun` is the launch that greets a new install. From the menu the same window
    /// is the Appearance window, and greeting someone who has used the app for months as
    /// if they had just installed it reads as a bug.
    public static string WindowTitle(bool firstRun) => firstRun ? "Welcome to AgentBar" : "AgentBar Appearance";
    public static string Headline(bool firstRun) => firstRun ? "AgentBar is running." : "Where AgentBar shows itself";

    public const string Body = "It watches your AI coding sessions and tells you the moment one needs you. "
        + "Pick where it should show them — you can change this any time from the menu.";

    /// Says what the current pair actually produces, rather than describing both and
    /// leaving the reader to work out which half they switched on.
    public static string TodayCaption(bool total, bool bars) => (total, bars) switch
    {
        (true, true) => "\"12 sessions · 3h 40m · 4.1M tokens\", and under it a bar per session — wider the longer it worked, red for what failed.",
        (true, false) => "One line: how many sessions finished, how long they worked, what they cost and what failed.",
        (false, true) => "A bar per session that finished today — wider the longer it worked, red for what failed. Point at one for its numbers.",
        _ => "The island stays as it is. Today's account is still under its ⋯, and in the tray menu's Today row.",
    };

    public enum DisplayState { Missing, Single, Pinned, FollowsPointer }

    public static string DisplayCaption(DisplayState s) => s switch
    {
        DisplayState.Missing => "The display you picked isn't connected — the island follows the pointer until it's back.",
        DisplayState.Single => "One display, so there's nothing to choose yet — this is where you'll pin it once a second one is plugged in.",
        DisplayState.Pinned => "The island stays on this display, wherever the pointer goes.",
        _ => "The island appears on whichever display the pointer is on.",
    };

    /// The install pass runs off the UI thread and usually finishes after this window is
    /// up, so the line fills in when it reports done.
    public static string WiredLine(IReadOnlyList<string> wiredIds, bool finished, bool sandbox = false)
    {
        if (sandbox)
            return "This copy runs with AGENTBAR_HOME set, so it wires no agent — it only reads what the hooks write there.";
        var names = wiredIds.Select(id => Agent.ById(id).Name).ToList();
        if (names.Count > 0)
            return "Hooks wired up for: " + string.Join(", ", names)
                + ". New sessions show up from now on; ones already open started before the hooks.";
        return finished
            ? "No agents wired yet. Install Claude Code, Codex, Gemini CLI or another supported agent and relaunch AgentBar; Settings ▸ Diagnostics shows what it looked for."
            : "Setting up hooks…";
    }

    public const string TryIdle = "A request to answer before any agent asks. Nothing runs.";

    /// While a request raised by "Try an approval" waits.
    public static string TryWaiting(bool real, Presentation p) => (real, p.ShowsIsland()) switch
    {
        (true, true) => "A real request is waiting at the top of the screen — move the pointer up to it and answer.",
        (true, false) => "A real request is waiting in the tray — click AgentBar's icon and answer.",
        (false, true) => "A demo request is waiting at the top of the screen — move the pointer up to it.",
        _ => "A demo request is waiting in the tray — click AgentBar's icon.",
    };

    /// After the real one, raised through the installed hook (`ApprovalSelfTest`).
    public static string TryAnswered(ApprovalSelfTest.Outcome outcome) => outcome is ApprovalSelfTest.Outcome.Answered a
        ? (a.Behavior == "allow" ? "✓ Allowed" : "✕ Denied")
          + " — through the same hook every agent uses. Nothing ran: the command had no agent behind it."
        : outcome.Line;

    /// After the demo (`DemoApproval.OnFinish`).
    public static string DemoFinished(string how)
    {
        var what = how switch
        {
            "allow" or "always" => "✓ Allowed.",
            "deny" => "✕ Denied.",
            "defer" => "Handed back to the terminal.",
            _ => "The demo timed out, the way a real request does.",
        };
        return how == "expired" ? what : what + " That's the whole thing — and nothing ran: it was a demo.";
    }

    /// The real path when the hooks are in (the installed `permission.js` and a node to
    /// run it); the demo otherwise.
    public static bool UsesRealApproval(bool installerFinished, string? node, string permissionHook) =>
        installerFinished && node is not null && File.Exists(permissionHook);
}
