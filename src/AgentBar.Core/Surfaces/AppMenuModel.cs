using AgentBar.Core.Awake;

namespace AgentBar.Core.Surfaces;

/// The update checker's state as the menu reads it (macOS `UpdateChecker.Status`).
public sealed record UpdateStatus(UpdateStatus.Kind State, string Value = "")
{
    public enum Kind { Idle, Checking, UpToDate, Available, Ready, Downloading, Failed }

    public static readonly UpdateStatus Idle = new(Kind.Idle);
    public static readonly UpdateStatus Checking = new(Kind.Checking);
    public static readonly UpdateStatus UpToDate = new(Kind.UpToDate);
    public static UpdateStatus Available(string v) => new(Kind.Available, v);
    public static UpdateStatus Ready(string v) => new(Kind.Ready, v);
    public static UpdateStatus Downloading(string v) => new(Kind.Downloading, v);
    public static UpdateStatus Failed(string reason) => new(Kind.Failed, reason);

    /// An update is on offer: its notes get a row of their own.
    public bool Offered => State is Kind.Available or Kind.Downloading or Kind.Ready;
}

/// What a shared row does when clicked. Surfaces never switch on this to decide titles
/// or state — the model already did — only to run it (`AppMenuActions.Perform` in the app).
public abstract record AppMenuAction
{
    public sealed record ChooseColor(bool System) : AppMenuAction;
    public sealed record ToggleSounds : AppMenuAction;
    public sealed record OpenAppearance : AppMenuAction;
    public sealed record OpenDiagnostics : AppMenuAction;
    public sealed record OpenSettings : AppMenuAction;
    public sealed record CheckForUpdates : AppMenuAction;
    public sealed record InstallUpdate : AppMenuAction;
    public sealed record OpenWhatsNew : AppMenuAction;
    public sealed record SendFeedback : AppMenuAction;
    public sealed record Quit : AppMenuAction;
    public sealed record KeepAwake(KeepAwakeChoice Choice) : AppMenuAction;
    public sealed record KeepAwakeOff : AppMenuAction;
    public sealed record KeepAwakeExtend : AppMenuAction;
    public sealed record KeepAwakeRestoreLid : AppMenuAction;
    public sealed record KeepAwakeToggleDisplay : AppMenuAction;
    public sealed record KeepAwakeToggleLid : AppMenuAction;
    public sealed record KeepAwakeToggleSleepWhenDone : AppMenuAction;
    public sealed record OpenKeepAwakeSettings : AppMenuAction;
}

/// One row of the shared section, as data.
public sealed record AppMenuEntry
{
    public required string Id { get; init; }
    public string Title { get; init; } = "";
    /// Drawn in the accent colour — reserved for an update waiting to be installed.
    public bool Accent { get; init; }
    /// A Segoe Fluent Icons glyph name standing in for macOS's SF Symbol (see `AppMenuGlyphs`).
    public string? Symbol { get; init; }
    /// null renders the row disabled.
    public AppMenuAction? Action { get; init; }
    /// null draws no check state at all.
    public bool? On { get; init; }
    public string? ToolTip { get; init; }
    public string? Badge { get; init; }
    /// Drawn as Keep PC Awake's live status row instead of a plain title.
    public KeepAwakeStatusLine? Status { get; init; }
    /// An access key gesture shown beside the title ("Ctrl+Q"), when there is one.
    public string KeyEquivalent { get; init; } = "";
    public IReadOnlyList<AppMenuEntry> Children { get; init; } = Array.Empty<AppMenuEntry>();
    public bool IsSeparator { get; init; }

    /// Enabled when it does something or opens a submenu.
    public bool Enabled => Action is not null || Children.Count > 0;

    public static AppMenuEntry Separator(string id) => new() { Id = id, IsSeparator = true };

    public bool Equals(AppMenuEntry? other) =>
        other is not null && Id == other.Id && Title == other.Title && Accent == other.Accent && Symbol == other.Symbol
        && Equals(Action, other.Action) && On == other.On && ToolTip == other.ToolTip && Badge == other.Badge
        && Equals(Status, other.Status) && KeyEquivalent == other.KeyEquivalent && IsSeparator == other.IsSeparator
        && Children.SequenceEqual(other.Children);

    public override int GetHashCode() => HashCode.Combine(Id, Title, Action, On);
}

/// What the Keep PC Awake row is drawn from, as plain values.
public sealed record KeepAwakeMenu
{
    public KeepAwakeChoice? Current { get; init; }
    public int UntilMinutes { get; init; } = 18 * 60;
    public string Reason { get; init; } = "Off";
    /// The status row's countdown; `Off` until something is on.
    public KeepAwakeStatusLine Status { get; init; } = KeepAwakeStatusLine.Off;
    public string? Badge { get; init; }
    public bool Display { get; init; }
    public bool Lid { get; init; }
    /// This PC has a lid at all: a desktop gets no lid row.
    public bool HasLid { get; init; } = true;
    public bool LidLeftover { get; init; }
    /// The power plan does nothing on a lid close and nothing of ours is behind it.
    public bool SleepOffElsewhere { get; init; }
    /// The running closed-lid session ended because something else changed the lid action.
    public bool LidInterrupted { get; init; }
    /// A trigger holds the PC up (no click did).
    public bool Held { get; init; }
    public bool SleepWhenDone { get; init; }
    /// When the running closed-lid session ends by itself, which "Add 15 Minutes" cannot move.
    public DateTimeOffset? LidEndsAt { get; init; }
}

/// The part of every menu that is about AgentBar itself rather than about any one
/// session: colour, sounds, Keep Awake, appearance, diagnostics, Settings, the update
/// row, feedback and Quit.
///
/// Both surfaces offer it — the tray menu and the island's ⋯ menu — and in either
/// single-surface mode the one that is up is the only menu there is. On macOS each
/// built its own copy for a long time, and the copies drifted: 1.34.0 shipped an island
/// "Check for Updates…" that checked and then had nowhere to say what it found. This is
/// the one list, so the next divergence is a failing test instead of a release note.
///
/// Plain data computed from `Inputs`; `AppMenuRenderer` (app) turns it into WPF menu
/// items, and each surface's click handler runs the row's `AppMenuAction`.
public static class AppMenuModel
{
    /// Everything the section is drawn from, gathered in one place so a test can feed
    /// both surfaces the same state and compare what they render.
    public sealed record Inputs
    {
        public UpdateStatus Update { get; init; } = UpdateStatus.Idle;
        public string AppVersion { get; init; } = "0.0.0";
        public bool SystemColor { get; init; }
        public bool SoundsOn { get; init; }
        public int DiagnosticsFailures { get; init; }
        public string OsVersion { get; init; } = "";
        /// The version whose notes the menu still offers.
        public string? WhatsNew { get; init; }
        public KeepAwakeMenu KeepAwake { get; init; } = new();
    }

    /// The shared section, top to bottom. Separators are part of it, so the gap between
    /// "how AgentBar looks" and "AgentBar the app" is the same on both.
    public static IReadOnlyList<AppMenuEntry> AppSection(Inputs i)
    {
        var list = new List<AppMenuEntry>
        {
            new()
            {
                Id = "color", Title = "Icon Color", Symbol = "Color",
                Children = new[]
                {
                    new AppMenuEntry { Id = "color.color", Title = "Colorful", Action = new AppMenuAction.ChooseColor(false), On = !i.SystemColor },
                    new AppMenuEntry { Id = "color.system", Title = "Monochrome", Action = new AppMenuAction.ChooseColor(true), On = i.SystemColor },
                },
            },
            // One-click mute/unmute; volume and the cue details live in Settings.
            new()
            {
                Id = "sounds", Title = "Sounds", Symbol = "Volume", Action = new AppMenuAction.ToggleSounds(), On = i.SoundsOn,
                ToolTip = i.SoundsOn
                    ? "Cues when a session needs approval, asks a question or finishes — volume in Settings"
                    : "Off — click for a soft cue when a session needs approval, asks or finishes",
            },
            KeepAwakeEntry(i.KeepAwake),
            // Where AgentBar shows itself (tray / island / both), plus the first-run
            // blurb — the same window, reachable again.
            new() { Id = "appearance", Title = "Appearance…", Symbol = "Personalize", Action = new AppMenuAction.OpenAppearance() },
            DiagnosticsEntry(i.DiagnosticsFailures),
            new() { Id = "settings", Title = "Settings…", Symbol = "Settings", Action = new AppMenuAction.OpenSettings() },
            AppMenuEntry.Separator("sep.app"),
            UpdateEntry(i.Update, i.AppVersion),
        };
        list.AddRange(NotesEntries(i));
        // A way to say something that is not a bug report. It opens the project's
        // Discussions in the browser and nothing else: the app makes no request of its
        // own, and the prefilled body is two version numbers.
        list.Add(new AppMenuEntry
        {
            Id = "feedback", Title = "Send Feedback…", Symbol = "Comment", Action = new AppMenuAction.SendFeedback(),
            ToolTip = "Opens a new discussion on GitHub in your browser",
        });
        list.Add(new AppMenuEntry { Id = "quit", Title = "Quit AgentBar", Action = new AppMenuAction.Quit() });
        return list;
    }

    /// Keep PC Awake: every mode one pick away, the live one ticked, and what is left on
    /// the badge. Picking the ticked mode again turns it off; the island's cup is the
    /// one-click toggle.
    public static AppMenuEntry KeepAwakeEntry(KeepAwakeMenu k)
    {
        // What it is doing, first: the one line that answers "is it on, and why" — and,
        // whenever it will stop by itself, a countdown that ticks while the menu is open.
        var on = k.Current is not null || k.Held;
        var children = new List<AppMenuEntry>
        {
            new() { Id = "awake.status", Title = k.Reason, Symbol = on ? "Cafe" : "QuietHours", Status = k.Status },
        };
        if (k.Status.EndsAt is { } end && k.Current is not null && k.Current != KeepAwakeChoice.WhileAgentsWork)
        {
            var lid = k.LidEndsAt is { } l ? $" Closed-lid mode still ends at {KeepAwakePolicy.Clock(l)}." : "";
            children.Add(new AppMenuEntry
            {
                Id = "awake.extend", Title = "Add 15 Minutes", Symbol = "Add", Action = new AppMenuAction.KeepAwakeExtend(),
                ToolTip = $"Awake until {KeepAwakePolicy.Clock(end.AddSeconds(ExtendStep))} instead of {KeepAwakePolicy.Clock(end)}.{lid}",
            });
        }
        children.Add(AppMenuEntry.Separator("awake.sep0"));
        foreach (var c in KeepAwakeChoices.All)
        {
            children.Add(new AppMenuEntry
            {
                Id = $"awake.{c.RawValue()}", Title = c.Title(k.UntilMinutes), Action = new AppMenuAction.KeepAwake(c),
                On = k.Current == c, ToolTip = k.Current == c ? "On — pick again to turn it off" : Help(c),
            });
        }
        children.Add(AppMenuEntry.Separator("awake.sep"));
        children.Add(new AppMenuEntry
        {
            Id = "awake.display", Title = "Keep Screen On", Action = new AppMenuAction.KeepAwakeToggleDisplay(), On = k.Display,
            ToolTip = k.Display ? "On — the screen stays lit while Keep Awake is on"
                : "Off — the screen dims and locks as usual; the PC keeps working",
        });
        children.Add(new AppMenuEntry
        {
            Id = "awake.sleepdone", Title = "Sleep When Agents Are Done", Action = new AppMenuAction.KeepAwakeToggleSleepWhenDone(),
            On = k.SleepWhenDone,
            ToolTip = "While Agents Work: once they finish and you've been away five minutes, the PC goes to sleep",
        });
        if (k.HasLid)
        {
            if (k.LidInterrupted && !k.Lid)
            {
                // Saying "off" would be true and useless: the person turned it on, and a
                // closed lid would now sleep the PC without them knowing why.
                children.Add(new AppMenuEntry
                {
                    Id = "awake.lid", Title = "Lid Mode Turned Off by Another App — Turn On Again…", Symbol = "Warning",
                    Action = new AppMenuAction.KeepAwakeToggleLid(), On = false,
                    ToolTip = "Something else changed what closing the lid does — another keep-awake app, or Power "
                              + "Options. Closing the lid would put the PC to sleep.",
                });
            }
            else
            {
                // The ellipsis says another step follows: the lid action changes in the
                // power plan, which a policy may refuse.
                children.Add(new AppMenuEntry
                {
                    Id = "awake.lid", Title = k.Lid ? "Stay Awake With Lid Closed" : "Stay Awake With Lid Closed…",
                    Action = new AppMenuAction.KeepAwakeToggleLid(), On = k.Lid,
                    ToolTip = k.Lid ? "On — closing the lid won't stop your agents. Click to turn off."
                        : "Close the lid and your agents keep working. Changes the power plan's lid action; "
                          + "turns off by itself when Keep Awake ends.",
                });
            }
        }
        children.Add(AppMenuEntry.Separator("awake.sep2"));
        if (on)
        {
            children.Add(new AppMenuEntry
            {
                Id = "awake.off", Title = "Turn Off", Action = new AppMenuAction.KeepAwakeOff(),
                ToolTip = k.Held ? "Off until what started it goes away" : null,
            });
        }
        if (k.LidLeftover)
        {
            children.Add(new AppMenuEntry
            {
                Id = "awake.restore", Title = "Closing the Lid Still Does Nothing — Restore…", Symbol = "Warning",
                Action = new AppMenuAction.KeepAwakeRestoreLid(),
                ToolTip = "An earlier closed-lid session left the lid action at \"Do nothing\". Puts it back.",
            });
        }
        else if (k.SleepOffElsewhere)
        {
            children.Add(new AppMenuEntry
            {
                Id = "awake.restore", Title = "This PC Never Sleeps on Lid Close — Restore…", Symbol = "Warning",
                Action = new AppMenuAction.KeepAwakeRestoreLid(),
                ToolTip = "The power plan does nothing when the lid closes, so the PC stays up even with the lid "
                          + "closed. Puts the lid action back to sleep.",
            });
        }
        children.Add(new AppMenuEntry { Id = "awake.settings", Title = "Keep Awake Settings…", Action = new AppMenuAction.OpenKeepAwakeSettings() });
        return new AppMenuEntry
        {
            Id = "awake", Title = "Keep PC Awake", Symbol = on ? "Cafe" : "Cafe", On = on, ToolTip = k.Reason,
            Badge = k.Badge, Children = children,
        };
    }

    /// What "Add 15 Minutes" adds (`KeepAwake.ExtendStep` in the app).
    public const double ExtendStep = 15 * 60;

    /// The tooltip of a choice's menu row.
    public static string Help(KeepAwakeChoice c) => c switch
    {
        KeepAwakeChoice.WhileAgentsWork => "Awake while a session on this PC works, and 5 minutes after its last turn",
        KeepAwakeChoice.FifteenMinutes => "Awake for the next 15 minutes",
        KeepAwakeChoice.ThirtyMinutes => "Awake for the next 30 minutes",
        KeepAwakeChoice.OneHour => "Awake for the next hour",
        KeepAwakeChoice.TwoHours => "Awake for the next two hours",
        KeepAwakeChoice.UntilTime => "Awake until this time — change it in Keep Awake Settings",
        _ => "Awake until you turn it off — no time limit",
    };

    /// Carries the verdict of the last background pass rather than only opening
    /// Settings: a silent failure that waits to be looked for is still silent.
    public static AppMenuEntry DiagnosticsEntry(int failures) => new()
    {
        Id = "diagnostics",
        Title = failures == 0 ? "Diagnostics…" : $"Diagnostics — {failures} problem{(failures == 1 ? "" : "s")}…",
        Symbol = failures == 0 ? "Health" : "Warning",
        Action = new AppMenuAction.OpenDiagnostics(),
        ToolTip = failures == 0
            ? "Check that every agent's hooks are wired and working."
            : "Something is stopping an agent from reporting. Open for the details and the fix.",
    };

    /// One row that is the whole update UI: check → checking → result / install. The
    /// current version rides along as a badge, so no separate "Version" row. While there
    /// is nothing to click (checking, downloading, a fresh "Up to date") the row has no
    /// action and renders disabled, which is the point: a row that looks clickable and
    /// does nothing is worse than a quiet one.
    public static AppMenuEntry UpdateEntry(UpdateStatus status, string appVersion)
    {
        var e = new AppMenuEntry { Id = "update", Symbol = "Sync", Badge = appVersion };
        return status.State switch
        {
            UpdateStatus.Kind.Idle => e with { Title = "Check for Updates…", Action = new AppMenuAction.CheckForUpdates() },
            UpdateStatus.Kind.Checking => e with { Title = "Checking for updates…" },
            UpdateStatus.Kind.UpToDate => e with { Title = "Up to date", Symbol = "Completed" },
            UpdateStatus.Kind.Available => e with
            {
                Title = $"Update to {status.Value} — Install & Relaunch", Accent = true,
                Action = new AppMenuAction.InstallUpdate(), Symbol = "Download", Badge = null,
            },
            // Downloaded and verified, waiting for a quiet moment to install by itself;
            // the click is for whoever would rather not wait.
            UpdateStatus.Kind.Ready => e with
            {
                Title = $"Update to {status.Value} ready — Relaunch now", Accent = true,
                Action = new AppMenuAction.InstallUpdate(), Symbol = "Download", Badge = null,
                ToolTip = "Installs by itself once nothing is waiting on you and you have been away for five minutes.",
            },
            UpdateStatus.Kind.Downloading => e with { Title = $"Downloading {status.Value}…", Symbol = "Download", Badge = null },
            _ => e with
            {
                Title = $"{status.Value} — Retry", Action = new AppMenuAction.CheckForUpdates(), Symbol = "Warning",
                // What to do about it, not only that it happened.
                ToolTip = "Nothing was changed. Check your connection and retry, or get the latest from "
                          + "github.com/michalstrnadel/AgentBar-Windows/releases.",
            },
        };
    }

    /// Release notes, in the menu only while there is something to read: what the
    /// update on offer brings, before it is installed, and — for two weeks after an
    /// update arrived — what it brought, until the notes have been opened. Never more
    /// than one row, and nothing on the tray icon: an update is not news that earns an
    /// interruption (CLAUDE.md rule 2).
    public static IReadOnlyList<AppMenuEntry> NotesEntries(Inputs i)
    {
        if (i.Update.Offered)
            return new[]
            {
                new AppMenuEntry
                {
                    Id = "notes", Title = $"What's in {i.Update.Value}…", Symbol = "Document",
                    Action = new AppMenuAction.OpenWhatsNew(), ToolTip = "The release notes, before you install it",
                },
            };
        if (i.WhatsNew is not { } v) return Array.Empty<AppMenuEntry>();
        return new[]
        {
            new AppMenuEntry { Id = "notes", Title = $"What's New in {v}…", Symbol = "Sparkle", Action = new AppMenuAction.OpenWhatsNew(), Badge = "New" },
        };
    }

    /// Where Send Feedback goes: a new discussion in the General category. The body
    /// carries the two version numbers a reply would ask for first, and nothing else —
    /// no paths, no user name, no session data. It is only a prefill: the person sees it
    /// in the browser and can delete it before posting.
    public static string FeedbackUrl(string appVersion, string osVersion)
    {
        var body = $"\n\n---\nAgentBar for Windows {appVersion} · Windows {osVersion}";
        return "https://github.com/michalstrnadel/AgentBar/discussions/new?category=general&body="
               + Uri.EscapeDataString(body);
    }

    /// Every entry in a tree, depth first — what a refresh matches by id.
    public static IEnumerable<AppMenuEntry> Flatten(IEnumerable<AppMenuEntry> entries)
        => entries.SelectMany(e => new[] { e }.Concat(Flatten(e.Children)));
}
