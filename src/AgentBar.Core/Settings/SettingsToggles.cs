using AgentBar.Core.Games;
using AgentBar.Core.Ledger;
using AgentBar.Core.Mascot;
using AgentBar.Core.Rules;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;

namespace AgentBar.Core.Settings;

/// One on/off row on a Settings page: what it says, and which stored fact it reads and
/// writes. The window builds its switches from these, so the wording and — more to the
/// point — the key each switch writes are testable without a window: a switch that
/// writes a key nobody reads looks exactly like a switch that works.
public sealed record SettingsToggle(string Id, string Title, string? Subtitle,
                                    Func<IPrefsStore, bool> Get, Action<IPrefsStore, bool> Set)
{
    public static SettingsToggle Bool(string key, bool fallback, string title, string? subtitle = null) =>
        new(key, title, subtitle, d => d.GetBool(key) ?? fallback, (d, v) => d.SetBool(key, v));
}

/// Every plain switch Settings has, by card. What a page does beyond switches (the quiet
/// pop-up, the budget field, the volume, the recorders) is the window's.
public static class SettingsToggles
{
    /// The live feed under the first working session (`LiveFeedView` on macOS).
    /// TODO(port/surfaces): the island has no live feed yet; the switch is kept so the
    /// preference exists when it lands.
    public const string LiveFeedKey = "islandLiveFeed";

    public static readonly IReadOnlyList<SettingsToggle> Sounds = new[]
    {
        SettingsToggle.Bool(ExtrasPrefs.SoundsEnabledKey, false, "Play sounds for agent events",
            "A soft cue when a session needs approval, asks a question, or finishes. Never while one is working."),
        SettingsToggle.Bool(ExtrasPrefs.QuietWhenLookingKey, true, "Quiet while I'm looking at it",
            "No cue and no banner for a session whose terminal window is in front of you."),
    };

    /// One card for both ways the pill can step aside, and one line between them on how
    /// to call it back — the peek is what makes either switch safe in island-only mode.
    public static readonly IReadOnlyList<SettingsToggle> Island = new[]
    {
        new SettingsToggle(IslandVisibility.Prefs.HideWhenEmptyKey, "Hide the island when nothing is running",
            "The pill slips away and returns with the next session. Push the pointer to the top of the screen to peek at it.",
            IslandVisibility.Prefs.HideWhenEmpty, IslandVisibility.Prefs.SetHideWhenEmpty),
        new SettingsToggle(IslandVisibility.Prefs.HideWhenAwayKey, "Hide the island while you're away",
            "After three minutes without keyboard or mouse, even with agents working. Anything waiting on you keeps it up; the first touch brings it back.",
            IslandVisibility.Prefs.HideWhenAway, IslandVisibility.Prefs.SetHideWhenAway),
        // TODO(port/live-feed): "Show what it's doing right now" (`LiveFeedKey`, on by
        // default) joins here when `LiveFeed` is ported. Until something reads it, a switch
        // for it would be a control that does nothing.
        // In the island's card because it is the island's alone — the tray mark never
        // moves for its own amusement.
        new SettingsToggle(MascotPersonality.Prefs.Key, "Let the mascot react",
            "Island only: Clawd's eyes follow the pointer and blink, a long task ends in a sparkle, and clicking a row's mark pokes it instead of jumping to the session. Never with Windows animations off.",
            MascotPersonality.Prefs.Enabled, MascotPersonality.Prefs.SetEnabled),
    };

    /// Beside the quiet flag: both only mark rows, and neither stops anything.
    public static readonly IReadOnlyList<SettingsToggle> Rows = new[]
    {
        SettingsToggle.Bool(Collisions.PrefKey, true, "Show when two sessions edit the same files",
            "A line under each row, on the island and in the menu: the same file, or the same checkout rather than a worktree of its own. A click brings the other forward."),
    };

    public static readonly IReadOnlyList<SettingsToggle> Updates = new[]
    {
        SettingsToggle.Bool(ExtrasPrefs.AutoUpdateKey, true, "Install updates automatically",
            "AgentBar updates itself when nothing is waiting on you."),
    };

    public static readonly IReadOnlyList<SettingsToggle> Notifications = new[]
    {
        SettingsToggle.Bool(ExtrasPrefs.NotifyApprovalsKey, false, "When an agent needs approval"),
        SettingsToggle.Bool(ExtrasPrefs.NotifyFailuresKey, false, "When a session fails"),
        SettingsToggle.Bool(ExtrasPrefs.NotifyQuietKey, false, "When everything goes quiet, and you're away"),
        SettingsToggle.Bool(ExtrasPrefs.NotifyCollisionsKey, false, "When two sessions start editing one file, and you're away"),
    };

    /// Settings ▸ Approvals. "Remember" lives in the decisions area's own store
    /// (`DecisionPrefs`), which the app points at the same settings file at launch.
    public static readonly IReadOnlyList<SettingsToggle> Approvals = new[]
    {
        new SettingsToggle("rememberDecisions", "Remember what I decided",
            "So a prompt you have answered before can say so: “Allowed 23× here”, and so a rule can be offered from it.",
            _ => DecisionLedger.Enabled, (_, v) => DecisionLedger.Enabled = v),
        SettingsToggle.Bool(HoldClock.EnabledKey, true, "Hold Allow for far-reaching requests",
            "Deleting, pushing, the network, secrets, anything outside the project: Allow on the island is held until it fills. The menu can't hold a button, so there it only names them."),
    };

    /// The master switch. Off means no rule fires and none is deleted — the list stays
    /// exactly as it was, which is the difference between "pause" and the thing people
    /// are afraid a switch will do.
    public static readonly SettingsToggle RulesEnabled = new("rulesEnabled", "Answer from my rules",
        "Off stops every rule at once and deletes none. A rule set to Watching never answers either way.",
        _ => RulesStore.Enabled, (_, v) => RulesStore.Enabled = v);

    /// The global shortcuts, each off until switched on (`ShortcutPrefs`). Keep Awake's
    /// lives with its other preferences and is the window's.
    public static readonly SettingsToggle ApprovalShortcut = SettingsToggle.Bool(ShortcutPrefs.ApprovalKey, false,
        "Global Allow / Deny", "Answer the newest pending request from anywhere, without opening the menu.");

    public static readonly SettingsToggle QueueShortcut = SettingsToggle.Bool(ShortcutPrefs.QueueKey, false,
        "Approval queue",
        "Opens the island with the first waiting request picked: Enter allows, Delete denies, N denies with a note, ↑ ↓ pick another, Esc gives the keyboard back.");

    public static readonly SettingsToggle LauncherShortcut = SettingsToggle.Bool(ShortcutPrefs.LauncherKey, false,
        "Launcher", "A project you have worked in, an agent, and what you want it to do. The menu opens it either way.");

    /// Every toggle on every page, for the tests that check each key has a reader.
    public static IEnumerable<SettingsToggle> Every() =>
        Sounds.Concat(Island).Concat(Rows).Concat(Updates).Concat(Notifications).Concat(Approvals)
              .Append(RulesEnabled).Append(ApprovalShortcut).Append(QueueShortcut).Append(LauncherShortcut);
}

/// The two choices on General that are not switches: how long a working session may be
/// silent before its row asks "quiet 12m?", and the per-session budget on Usage.
public static class SettingsChoices
{
    public static string QuietTitle(int minutes) => minutes == 0 ? "Never" : $"{minutes} min";

    public static void SetQuietMinutes(IPrefsStore d, int minutes)
    {
        var m = QuietWatch.Choices.Contains(minutes) ? minutes : 10;
        d.SetInt(QuietWatch.Key, m);
        QuietWatch.Minutes = m;
    }

    /// The stored budget, null when off. Stored as invariant text (the store has no
    /// doubles); "" means off, since the store cannot delete a key.
    public static double? Budget(IPrefsStore d) => CostBudget.Parse(d.GetString(CostBudget.Key));

    /// Whatever was typed, read as a budget or as off — and returned the way it was
    /// understood, so "abc" turns into an empty field rather than staying there.
    public static string SetBudget(IPrefsStore d, string typed)
    {
        var limit = CostBudget.Parse(typed);
        d.SetString(CostBudget.Key, limit is { } l ? l.ToString("R", System.Globalization.CultureInfo.InvariantCulture) : "");
        CostBudget.Limit = limit;
        return BudgetField(limit);
    }

    /// "5", "2.50", or empty: the field holds the number, the "$" sits in front of it.
    public static string BudgetField(double? limit) => limit is { } l ? CostBudget.Amount(l)[1..] : "";

    /// The two values the rows read from Core's statics, loaded from the store — at
    /// launch, and whenever Settings changed something.
    public static void Apply(IPrefsStore d)
    {
        QuietWatch.Minutes = QuietWatch.Read(d);
        CostBudget.Limit = Budget(d);
    }
}
