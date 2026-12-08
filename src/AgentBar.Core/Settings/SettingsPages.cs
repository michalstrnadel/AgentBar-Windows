using AgentBar.Core.Agents;

namespace AgentBar.Core.Settings;

/// AgentBar's Settings: a sidebar of pages, each a short column of grouped rows — and
/// What's New, the one page that is a document and scrolls (`SettingsWindow.Page` on
/// macOS).
///
/// It used to be one scroll with every section stacked down it, which has two faults
/// that compound: everything is visible at once, so nothing is findable, and each switch
/// carried a paragraph, so the window grew until Diagnostics sat off the bottom of the
/// screen. A page you scroll is a document; this is a window. A new preference joins a
/// page or earns one (CLAUDE.md rule 2).
public enum SettingsPage
{
    General, KeepAwake, AwakeTriggers, Agents, Notifications, Shortcuts, Usage,
    Approvals, Rules, Phone, ClaudeCode, Diagnostics,
    /// Your Day / Wrapped / Replay's preferences. Only in the sidebar once the recap port
    /// has contributed its page (`SettingsPages.Visible`): an empty page is noise.
    YourDay,
    WhatsNew,
}

public static class SettingsPages
{
    /// Every page, in sidebar order.
    public static readonly IReadOnlyList<SettingsPage> All = Enum.GetValues<SettingsPage>();

    /// The pages the sidebar lists: every one, except a contributed page nobody
    /// contributed.
    public static IReadOnlyList<SettingsPage> Visible(bool yourDayContributed) =>
        All.Where(p => p != SettingsPage.YourDay || yourDayContributed).ToList();

    /// Spelled the way `agentbar://settings/claude-code` reads: links are lowercase.
    public static string Raw(this SettingsPage p) => p switch
    {
        SettingsPage.General => "general",
        SettingsPage.KeepAwake => "keep-awake",
        SettingsPage.AwakeTriggers => "awake-triggers",
        SettingsPage.Agents => "agents",
        SettingsPage.Notifications => "notifications",
        SettingsPage.Shortcuts => "shortcuts",
        SettingsPage.Usage => "usage",
        SettingsPage.Approvals => "approvals",
        SettingsPage.Rules => "rules",
        SettingsPage.Phone => "phone",
        SettingsPage.ClaudeCode => "claude-code",
        SettingsPage.Diagnostics => "diagnostics",
        SettingsPage.YourDay => "your-day",
        _ => "whats-new",
    };

    /// A page from a link or a menu row. The raw values, plus the two spellings the
    /// surfaces' shared menu already sends ("awake" for the cup's settings). Unknown is
    /// null: the window opens on whichever page it was last on, as a bare show does.
    public static SettingsPage? FromRaw(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var r = raw.Trim().ToLowerInvariant();
        if (r == "awake") return SettingsPage.KeepAwake;
        if (r == "triggers") return SettingsPage.AwakeTriggers;
        foreach (var p in All) if (p.Raw() == r) return p;
        return null;
    }

    public static string Title(this SettingsPage p) => p switch
    {
        SettingsPage.General => "General",
        SettingsPage.KeepAwake => "Keep Awake",
        SettingsPage.AwakeTriggers => "Awake Triggers",
        SettingsPage.Agents => "Agents",
        SettingsPage.Notifications => "Notifications",
        SettingsPage.Shortcuts => "Shortcuts",
        SettingsPage.Usage => "Usage",
        SettingsPage.Approvals => "Approvals",
        SettingsPage.Rules => "Rules",
        SettingsPage.Phone => "Phone",
        SettingsPage.ClaudeCode => "Claude Code",
        SettingsPage.Diagnostics => "Diagnostics",
        SettingsPage.YourDay => "Your Day",
        _ => "What's New",
    };

    /// The tile colour, the way the system's settings list tells its panes apart at a
    /// glance. Meaning where there is meaning — the one that can interrupt you is red,
    /// the one that reports is orange — and a quiet grey where there is none. ARGB, the
    /// macOS system colours' light values.
    public static uint Tint(this SettingsPage p) => p switch
    {
        SettingsPage.General => 0xFF8E8E93,          // systemGray
        SettingsPage.KeepAwake => 0xFFA2845E,        // systemBrown
        SettingsPage.AwakeTriggers => 0xFFA2845E,
        // The one page that writes into other programs' files.
        SettingsPage.Agents => 0xFF30B0C7,           // systemTeal
        SettingsPage.Notifications => 0xFFFF3B30,    // systemRed
        SettingsPage.Shortcuts => 0xFF555555,        // darkGray
        SettingsPage.Usage => 0xFF007AFF,            // systemBlue
        SettingsPage.Approvals => 0xFF34C759,        // systemGreen
        // The one page where something acts on your behalf, so it does not share a
        // colour with the page that only remembers.
        SettingsPage.Rules => 0xFF5856D6,            // systemIndigo
        // The one page that sends anything off the PC.
        SettingsPage.Phone => 0xFFAF52DE,            // systemPurple
        // Claude's own colour: the one page about one vendor says whose it is.
        SettingsPage.ClaudeCode => Agent.ById("claude").Brand,
        SettingsPage.Diagnostics => 0xFFFF9500,      // systemOrange
        SettingsPage.YourDay => 0xFFFFCC00,          // systemYellow
        _ => 0xFFFF2D55,                             // systemPink
    };

    /// The tile's glyph in Segoe Fluent Icons / Segoe MDL2 Assets (both ship with Windows
    /// 10 and 11 and share these code points), standing in for the SF Symbols.
    public static string Glyph(this SettingsPage p) => p switch
    {
        SettingsPage.General => "",        // Settings
        SettingsPage.KeepAwake => "",      // Coffee-ish: "Cafe"
        SettingsPage.AwakeTriggers => "",  // LightningBolt
        SettingsPage.Agents => "",         // Link
        SettingsPage.Notifications => "",  // Ringer
        SettingsPage.Shortcuts => "",      // Keyboard
        SettingsPage.Usage => "",          // Speedometer
        SettingsPage.Approvals => "",      // CheckMark
        SettingsPage.Rules => "",          // BulletedList
        SettingsPage.Phone => "",          // CellPhone
        SettingsPage.ClaudeCode => "",     // FavoriteStar
        SettingsPage.Diagnostics => "",    // Diagnostic
        SettingsPage.YourDay => "",        // Calendar
        _ => "",                           // Highlight / sparkle stand-in
    };

    /// What's New is a document and scrolls; every other page is sized into the window
    /// together, so the window does not jump on every click of the sidebar.
    public static bool IsDocument(this SettingsPage p) => p == SettingsPage.WhatsNew;
}
