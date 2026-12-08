using AgentBar.Core.Surfaces;

namespace AgentBar.Core.Extras;

/// Where a check came from. Only one of them may put a window on screen.
public enum UpdateCheckOrigin
{
    /// A click on "Check for Updates…" (either surface's menu).
    MenuClick,
    /// The wall-clock schedule, every four hours.
    Schedule,
    /// The PC woke from sleep.
    Resume,
    /// Shortly after launch.
    Launch,
}

/// What the Check for Updates… window says in each updater state (macOS
/// `UpdatePrompt.Content`). Pure, so tests can read every state without a window.
public sealed record UpdatePromptContent(string Title, string Message, bool Busy,
                                         IReadOnlyList<UpdatePromptContent.Button> Buttons)
{
    public enum Action { Close, Install, WhatsNew, Retry }
    public sealed record Button(string Title, Action Action);

    /// The menu row used to be the whole answer, but the click that asks also closes the
    /// menu, so the answer landed where nobody was looking. The window opens on that
    /// click and on nothing else — the periodic check, a resume and the automatic install
    /// never show it (CLAUDE.md rule 2).
    public static bool MayOpen(UpdateCheckOrigin origin) => origin == UpdateCheckOrigin.MenuClick;

    /// Value equality including the buttons (Leftmost first; the last one is the
    /// default, Enter), so the window redraws only when the answer changed.
    public bool Equivalent(UpdatePromptContent? other) =>
        other is not null && Title == other.Title && Message == other.Message && Busy == other.Busy
        && Buttons.SequenceEqual(other.Buttons);

    /// null for idle: a menu closing clears "Up to date" back to idle, and the window
    /// keeps the answer it already showed rather than going blank.
    public static UpdatePromptContent? For(UpdateStatus s, string current) => s.State switch
    {
        UpdateStatus.Kind.Idle => null,
        UpdateStatus.Kind.Checking => new("Checking for updates…", $"AgentBar {current}", true,
            new[] { new Button("Cancel", Action.Close) }),
        UpdateStatus.Kind.UpToDate => new("You're up to date!",
            $"AgentBar {current} is the newest version available.", false,
            new[] { new Button("What's New", Action.WhatsNew), new Button("OK", Action.Close) }),
        UpdateStatus.Kind.Available => new($"AgentBar {s.Value} is available",
            $"You have {current}. Installing restarts AgentBar.", false,
            new[] { new Button("Later", Action.Close), new Button("What's New", Action.WhatsNew),
                    new Button("Install & Restart", Action.Install) }),
        UpdateStatus.Kind.Downloading => new($"Downloading AgentBar {s.Value}…",
            "You can close this; the download carries on.", true,
            new[] { new Button("Hide", Action.Close) }),
        UpdateStatus.Kind.Ready => new($"AgentBar {s.Value} is ready",
            "It installs by itself once nothing is waiting on you and you have been away five minutes.", false,
            new[] { new Button("Later", Action.Close), new Button("Restart Now", Action.Install) }),
        UpdateStatus.Kind.Failed => new(s.Value,
            "Nothing was changed. Check your connection and try again, or get the latest from "
            + "github.com/" + UpdateRelease.Repo + ".", false,
            new[] { new Button("OK", Action.Close), new Button("Try Again", Action.Retry) }),
        _ => null,
    };
}

/// When an automatic check is due (macOS `UpdateChecker.isDue` / `checkEvery`).
public static class UpdateSchedule
{
    /// How long after one automatic check the next is due. It was a day, on a timer —
    /// and a timer's clock stops while the PC sleeps, so a laptop that slept every night
    /// checked days apart and sat a whole day of releases behind (macOS 1.51.1 was still
    /// running the evening 1.54.0 shipped). Now the wall clock decides, asked every
    /// quarter of an hour and on every resume.
    public static readonly TimeSpan CheckEvery = TimeSpan.FromHours(4);
    /// How often the wall clock is asked.
    public static readonly TimeSpan Tick = TimeSpan.FromMinutes(15);
    /// The first check, shortly after launch: the network may still be waking.
    public static readonly TimeSpan AfterLaunch = TimeSpan.FromSeconds(20);
    /// After a resume: the network is rarely back the instant the lid opens.
    public static readonly TimeSpan AfterResume = TimeSpan.FromSeconds(30);
    /// While an update is staged, how often the quiet moment is looked for.
    public static readonly TimeSpan QuietTick = TimeSpan.FromMinutes(1);

    /// Due when never checked, when `CheckEvery` has gone by on the wall clock, or when
    /// the clock went backwards (a stored time in the future would otherwise hold every
    /// check off until it came round).
    public static bool IsDue(DateTimeOffset? lastCheck, DateTimeOffset now)
    {
        if (lastCheck is not { } last) return true;
        var since = now - last;
        return since >= CheckEvery || since < TimeSpan.Zero;
    }
}
