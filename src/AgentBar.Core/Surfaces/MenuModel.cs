using AgentBar.Core.Agents;
using AgentBar.Core.Blast;
using AgentBar.Core.Requests;
using AgentBar.Core.Sessions;
using AgentBar.Core.Usage;

namespace AgentBar.Core.Surfaces;

/// One button on an approval strip: (title, behavior, tooltip), drawn the same on the
/// tray menu and the island. `Bold` is the "Always stops the asking" nudge — weight only.
public sealed record ButtonSpec(string Title, string Behavior, string? ToolTip = null, bool Bold = false);

/// macOS `ApprovalButtonsRow`'s two strips, as data.
public static class ApprovalButtons
{
    /// A title without its leading glyph: `✓ Allow` → `Allow`. Screen readers read the
    /// button, not the symbol's name.
    public static string Spoken(string title)
    {
        if (title.Length == 0 || char.IsLetterOrDigit(title[0])) return title;
        var space = title.IndexOf(' ');
        return space < 0 ? title : title[(space + 1)..];
    }

    /// The native-request strip (Claude): Allow / Always / Deny / defer. The nudge, when
    /// the same prompt has been allowed over and over and never refused, is weight only:
    /// a coloured button reads as the safe default, and "make the agent stop asking" is
    /// not a default anyone else gets to pick.
    public static IReadOnlyList<ButtonSpec> Native(bool hasRule, string? ruleToolTip, string deferTitle, bool promoteAlways = false)
    {
        var specs = new List<ButtonSpec> { new("✓ Allow", "allow") };
        if (hasRule) specs.Add(new ButtonSpec("✓ Always", "always", ruleToolTip, promoteAlways));
        specs.Add(new ButtonSpec("✕ Deny", "deny"));
        // "⌨ Terminal" for CLI sessions, "⧉ Claude app" for desktop ones.
        specs.Add(new ButtonSpec(deferTitle, "defer", $"Answer in {deferTitle[2..]} instead"));
        return specs;
    }

    /// A plan is approved in the session's own dialog (the hook can't carry the mode
    /// choice), so Approve is a keystroke — labeled the way keystroke approvals are.
    public static IReadOnlyList<ButtonSpec> Plan(string deferTitle) => new[]
    {
        new ButtonSpec("✓ Approve plan", "allow", "Focuses the session and selects “manually approve edits” in the plan dialog"),
        new ButtonSpec("✎ Keep planning", "deny", "Tells Claude to refine the plan before making changes"),
        new ButtonSpec(deferTitle, "defer", $"Review in {deferTitle[2..]} instead"),
    };

    /// For agents whose approval lives in their own UI: Allow submits the preselected
    /// option via keystroke; the second button jumps to the prompt.
    public static IReadOnlyList<ButtonSpec> Keystroke(Session s, bool trusted)
    {
        var target = s.Entrypoint == "antigravity-app" ? $"⧉ {s.Agent.Name}" : "⌨ Terminal";
        return trusted
            ? new[]
            {
                new ButtonSpec("✓ Allow", "allow", "Brings the prompt forward and submits its preselected option (sends Enter)"),
                new ButtonSpec(target, "open", "Answer there yourself"),
            }
            : new[]
            {
                new ButtonSpec("Allow keystrokes…", "grant", "Needed to send the approval keystroke"),
                new ButtonSpec(target, "open", "Answer there yourself"),
            };
    }
}

/// One row of the tray menu (macOS `MenuBuilder.populate`), as data: the tray renders
/// these, tests read them. Rows that belong to a request carry its `Tag`
/// (`MenuModel.RequestKey`), the way the macOS items carry "req:<key>", so an open menu
/// can tell a strip whose request is gone (`MenuModel.Refresh`).
public abstract record MenuEntry
{
    public sealed record Header(string Title) : MenuEntry;
    public sealed record Separator : MenuEntry;
    /// A disabled line. `Dim` is secondary text (hints, the Today digest's tail).
    public sealed record Note(string Text, bool Dim = false, string? ToolTip = null) : MenuEntry;
    /// A session. `Keystroke` is the info submenu for an agent with no request file
    /// and no keystroke backend (or one with a backend but no strip).
    public sealed record SessionRow(Session Session, string ToolTip, KeystrokeMenu? Keystroke = null) : MenuEntry;
    /// Collision Radar: its click brings the other session forward and nothing else.
    public sealed record Collision(string SessionId, string TargetId, string Text, string ToolTip, string Spoken, bool File) : MenuEntry;

    public abstract record Strip(string Tag) : MenuEntry;
    public enum LineStyle { Summary, Intent, Hint }
    public sealed record RequestLine(string Tag, string Text, string? ToolTip, LineStyle Style) : Strip(Tag);
    /// The mini-diff / full command, when the hook supplied it (or the arguments).
    public sealed record RequestDetail(string Tag, ApprovalRequest Request) : Strip(Tag);
    public sealed record BlastLine(string Tag, IReadOnlyList<BlastChip> Chips) : Strip(Tag);
    /// "Always allow this here…": opens the rule sheet, answers nothing.
    public sealed record RuleOffer(string Tag, string Decision, ApprovalRequest Request, string Cwd) : Strip(Tag);
    /// "Allow all N": the identities on screen when the menu was drawn, and only those.
    public sealed record AllowAll(string Tag, IReadOnlyList<string> Identities, string Title) : Strip(Tag);
    public sealed record Buttons(string Tag, ApprovalRequest Request, Session Session, IReadOnlyList<ButtonSpec> Specs) : Strip(Tag);
    public sealed record QuestionOption(string Tag, ApprovalRequest Request, Session Session, string Label, string Description) : Strip(Tag);
    public sealed record QuestionEscape(string Tag, Session Session, string Title) : Strip(Tag);
    /// Not tagged "req:" on macOS ("kstrip:") — refresh must not mute it.
    public sealed record KeystrokeButtons(Session Session, IReadOnlyList<ButtonSpec> Specs) : MenuEntry;

    public sealed record Usage(IReadOnlyList<UsageReading> Readings) : MenuEntry;
    /// "Continue <project> Elsewhere ▸": the session's quota runs out at `RunsOutAt` at
    /// this pace. A submenu of agents to hand it to; nothing is started by the row.
    public sealed record ContinueElsewhere(Session Session, DateTimeOffset RunsOutAt) : MenuEntry
    {
        public string Title => $"Continue {(Session.Project.Length == 0 ? Session.Agent.Name : Session.Project)} Elsewhere";
        public string ToolTip => $"{Session.Agent.Name} runs out ~{UsageCenter.When(RunsOutAt)} at this pace";
    }
    public sealed record Today(string Headline, IReadOnlyList<HistoryLine> Entries, int More, string? Waiting) : MenuEntry;
    public sealed record YourDay : MenuEntry;
    public sealed record NewTask(string? ToolTip) : MenuEntry;
    public sealed record Open(IReadOnlyList<Agent> Agents, IReadOnlyList<TerminalApp> Terminals, string PreferredExe) : MenuEntry;
    public sealed record Shortcut(bool Enabled, string ToolTip) : MenuEntry;
    public sealed record App(IReadOnlyList<AppMenuEntry> Entries) : MenuEntry;
}

/// The info submenu for a waiting session the app can't show the request of.
public sealed record KeystrokeMenu(string Note, string? ApproveTitle, string OpenTitle);

/// Builds the tray menu from a session snapshot. Stateless: every open rebuilds.
public static class MenuModel
{
    public sealed record Inputs
    {
        public IReadOnlyList<Session> Sessions { get; init; } = Array.Empty<Session>();
        public IReadOnlyList<ApprovalRequest> Requests { get; init; } = Array.Empty<ApprovalRequest>();
        public bool FirstRun { get; init; }
        public bool ShowsIsland { get; init; }
        public bool KeystrokeTrusted { get; init; } = true;
        public IReadOnlyList<TerminalApp> InstalledTerminals { get; init; } = Array.Empty<TerminalApp>();
        public string? ChosenTerminalExe { get; init; }
        public bool ShortcutEnabled { get; init; }
        public string AllowKeys { get; init; } = "Ctrl+Alt+A";
        public string DenyKeys { get; init; } = "Ctrl+Alt+D";
        /// The launcher's chord as recorded in Settings ▸ Shortcuts.
        public string LaunchKeys { get; init; } = "Ctrl+Alt+Space";
        public AppMenuModel.Inputs App { get; init; } = new();
        public DateTimeOffset Now { get; init; } = DateTimeOffset.Now;
    }

    public static IReadOnlyList<MenuEntry> Build(Inputs i)
    {
        var menu = new List<MenuEntry> { new MenuEntry.Header("Sessions") };
        var nowSeconds = i.Now.ToUnixTimeMilliseconds() / 1000.0;
        if (i.Sessions.Count == 0)
        {
            menu.Add(new MenuEntry.Note(EmptyState.Title(i.FirstRun)));
            if (EmptyState.Hint(i.FirstRun) is { } hint) menu.Add(new MenuEntry.Note(Wrapped(hint, 46), Dim: true));
        }
        foreach (var s in i.Sessions)
        {
            var row = new MenuEntry.SessionRow(s, RowToolTip(s, nowSeconds));
            var mine = i.Requests.Where(r => r.SessionId == s.Id).ToList();
            void AddRow(MenuEntry.SessionRow r)
            {
                menu.Add(r);
                // Right under it, before any approval strip: the Collision Radar line.
                if (CollisionEntry(s, nowSeconds) is { } note) menu.Add(note);
            }
            // Cloud rows get no approval affordances: there is no local hook a
            // keystroke or answer file could reach — the plain row (which opens the
            // session's URL) is the whole offer.
            if (s.State == SessionState.Permission && s.Entrypoint != "cloud")
            {
                if (mine.Count > 0)
                {
                    AddRow(row);
                    menu.AddRange(InlineApproval(s, mine, i.Requests, i.Sessions));
                    continue;
                }
                // No request file (non-Claude agent). With a keystroke backend the row
                // gets a Claude-style inline strip; otherwise an info submenu.
                if (s.Agent.ApproveKeys is not null)
                {
                    AddRow(row);
                    menu.Add(new MenuEntry.KeystrokeButtons(s, ApprovalButtons.Keystroke(s, i.KeystrokeTrusted)));
                    continue;
                }
                row = row with { Keystroke = KeystrokeSubmenu(s, i.KeystrokeTrusted) };
            }
            if (s.State == SessionState.Question && mine.FirstOrDefault(r => r.Questions is not null) is { } q)
            {
                AddRow(row);
                menu.AddRange(InlineQuestion(s, q, i.ShowsIsland));
                continue;
            }
            AddRow(row);
        }

        // What each provider has left — shown while the data is fresh enough to be true.
        var readings = Seams.Usage.Readings();
        if (readings.Count > 0) menu.Add(new MenuEntry.Usage(readings));
        // A session whose quota runs out within half an hour gets the way out right under
        // the meter that says so: carry it on in another agent (`Handoff`).
        foreach (var s in i.Sessions)
            if (Seams.RunningOut(s) is { } f)
                menu.Add(new MenuEntry.ContinueElsewhere(s, f.RunsOutAt));
        var (headline, entries) = Seams.History.Today();
        menu.Add(new MenuEntry.Today(headline, entries.Take(12).ToList(), Math.Max(0, entries.Count - 12),
            Seams.Ledger.WaitingLine(i.Now)));
        menu.Add(new MenuEntry.YourDay());
        menu.Add(new MenuEntry.Separator());
        // Start a task, rather than an agent: the launcher, reachable without the global
        // chord — a keystroke nobody has heard of is a feature nobody has.
        menu.Add(new MenuEntry.NewTask(Seams.Windows.LauncherShortcutEnabled ? i.LaunchKeys : null));
        var preferred = TerminalApp.Preferred(i.Sessions, t => i.InstalledTerminals.Contains(t), i.ChosenTerminalExe);
        menu.Add(new MenuEntry.Open(Agent.All, i.InstalledTerminals, preferred.Exe));
        // Opt-in global Allow/Deny shortcut; the row opens Settings. Tray only: it is the
        // chord that answers from anywhere, and the island shows its keys on the card.
        menu.Add(new MenuEntry.Shortcut(i.ShortcutEnabled, ShortcutToolTip(i.ShortcutEnabled, i.AllowKeys, i.DenyKeys)));
        // Colour, sounds, appearance, diagnostics, Settings, updates, feedback, Quit: the
        // island's ⋯ menu renders this same list. See `AppMenuModel`.
        menu.Add(new MenuEntry.App(AppMenuModel.AppSection(i.App)));
        return menu;
    }

    public static string ShortcutToolTip(bool enabled, string allow, string deny) => enabled
        ? $"{allow} allow · {deny} deny the newest pending request — click to configure"
        : "Off — click to enable and pick the keys";

    /// What a strip's tag identifies. The file name alone is NOT enough: names repeat
    /// across the tools of one turn, and a strip left keyed to the old request would
    /// answer the new one while showing the old command.
    public static string RequestKey(ApprovalRequest r) => $"{r.FileName}|{r.Identity}";

    /// The severity of a set of chips: the furthest one.
    public static BlastSeverity Severity(IReadOnlyList<BlastChip> chips)
        => chips.Count == 0 ? BlastSeverity.Low : chips.Max(c => c.Severity);

    public static string DeferTitle(Session s) => s.Entrypoint == "claude-desktop" ? "⧉ Claude app" : "⌨ Terminal";

    /// The pending command and an Allow/Always/Deny/defer strip directly under the
    /// session row — no second navigation level.
    public static IReadOnlyList<MenuEntry> InlineApproval(Session s, IReadOnlyList<ApprovalRequest> requests,
        IReadOnlyList<ApprovalRequest> allRequests, IReadOnlyList<Session> allSessions)
    {
        var out_ = new List<MenuEntry>();
        foreach (var r in requests)
        {
            var tag = RequestKey(r);
            var from = r.Subagent is { } sub ? $"  · from {sub}" : "";
            out_.Add(new MenuEntry.RequestLine(tag, r.Display + from, r.ToolInputPretty, MenuEntry.LineStyle.Summary));
            if (r.Intent.Length > 0)
            {
                var said = r.Intent.Length > 70 ? r.Intent[..69] + "…" : r.Intent;
                out_.Add(new MenuEntry.RequestLine(tag, $"“{said}”", r.Intent, MenuEntry.LineStyle.Intent));
            }
            if (r.Context is not null || (!r.IsPlanRequest && HasArguments(r.ToolInputPretty)))
                out_.Add(new MenuEntry.RequestDetail(tag, r));
            // What it can reach. The menu cannot hold a button down — it closes on the
            // click — so here the chips are the whole of the warning.
            var cwd = r.Cwd.Length == 0 ? s.Cwd : r.Cwd;
            var chips = r.IsPlanRequest ? Array.Empty<BlastChip>() : Seams.BlastRadius.Chips(r, cwd);
            if (chips.Count > 0) out_.Add(new MenuEntry.BlastLine(tag, chips));
            // What you did about this exact prompt before, at the moment you are deciding
            // again — the only place that fact is worth anything.
            var past = Seams.Ledger.Past(r, s.Cwd, r.RuleDescription is not null);
            if (past.Hint is { } hint)
            {
                // Saying, not pressing — a count is not consent.
                var text = past.PromoteAlways ? hint + " — ✓ Always stops the asking" : hint;
                out_.Add(new MenuEntry.RequestLine(tag, text, null, MenuEntry.LineStyle.Hint));
            }
            // Offered, not taken — the click opens a sheet, and the rule exists only once
            // the person presses Add.
            if (!r.IsPlanRequest && past.RuleOffer is { } offer)
                out_.Add(new MenuEntry.RuleOffer(tag, offer, r, s.Cwd));
            // The same request waiting in other sessions: one click for all of them on
            // screen now (`ApprovalBatch`). Never for anything far-reaching.
            var alike = ApprovalBatch.Alike(r, allRequests, q => allSessions.FirstOrDefault(x => x.Id == q.SessionId)?.Cwd ?? "");
            if (alike.Count > 1 && !r.IsPlanRequest && Severity(chips) == BlastSeverity.Low)
                out_.Add(new MenuEntry.AllowAll(tag, alike.Select(a => a.Identity).ToList(),
                    $"{ApprovalBatch.Title(alike.Count)} — the same request in {alike.Count} sessions"));
            var deferTitle = DeferTitle(s);
            out_.Add(new MenuEntry.Buttons(tag, r, s, r.IsPlanRequest
                ? ApprovalButtons.Plan(deferTitle)
                : ApprovalButtons.Native(r.RuleDescription is not null,
                    r.RuleDescription is { } d ? $"Always allow {d}" : null, deferTitle, past.PromoteAlways)));
        }
        return out_;
    }

    /// Whether pretty-printed tool input has anything worth showing beyond the summary.
    public static bool HasArguments(string pretty)
    {
        var t = pretty.Trim();
        return t.Length > 0 && t != "{}" && t != "{ }";
    }

    /// The pending question directly under the session row. The common case — one
    /// question, pick one option — answers on click. multiSelect and multi-question
    /// calls need toggles a menu can't hold open, so they point at the island card.
    public static IReadOnlyList<MenuEntry> InlineQuestion(Session s, ApprovalRequest r, bool showsIsland)
    {
        var qs = r.Questions!;
        var tag = RequestKey(r);
        var out_ = new List<MenuEntry> { new MenuEntry.RequestLine(tag, "❓ " + qs[0].Question, r.ToolInputPretty, MenuEntry.LineStyle.Summary) };
        if (qs.Count == 1 && !qs[0].MultiSelect)
        {
            foreach (var opt in qs[0].Options) out_.Add(new MenuEntry.QuestionOption(tag, r, s, opt.Label, opt.Description));
        }
        else
        {
            var surface = showsIsland ? "answer on the island"
                : s.Entrypoint == "claude-desktop" ? "answer in Claude" : "answer in the terminal";
            out_.Add(new MenuEntry.RequestLine(tag, $"{(qs.Count > 1 ? $"{qs.Count} questions" : "Pick several")} — {surface}",
                null, MenuEntry.LineStyle.Hint));
        }
        // The wizard is already on the terminal's screen; this retires the card here and
        // takes the user to it.
        out_.Add(new MenuEntry.QuestionEscape(tag, s, s.Entrypoint == "claude-desktop" ? "⧉ Answer in Claude" : "⌨ Answer in terminal"));
        return out_;
    }

    public static KeystrokeMenu KeystrokeSubmenu(Session s, bool trusted)
    {
        var agent = s.Agent;
        // Some agents put the tool name in the label even though they write no request
        // file — say what is being asked instead of only that we can't show it.
        var note = string.IsNullOrEmpty(s.Label) ? $"Can't show the request for {agent.Name}" : $"Waiting on: {s.Label}";
        string? approve = null;
        if (agent.ApproveKeys is not null)
        {
            var target = s.Entrypoint == "antigravity-app" ? agent.Name : "terminal";
            approve = trusted ? $"Approve in {target} (sends keystroke)" : "Allow keystrokes…";
        }
        // App-hosted sessions answer the prompt in the app, not a terminal.
        var hostedInApp = s.Entrypoint is "claude-desktop" or "antigravity-app";
        return new KeystrokeMenu(note, approve, hostedInApp ? $"Answer in {agent.Name}" : "Open in terminal");
    }

    public static MenuEntry.Collision? CollisionEntry(Session s, double now)
    {
        if (s.Collision is not { } m) return null;
        return new MenuEntry.Collision(s.Id, m.Target, m.Note, m.Tooltip(now), m.Spoken, m.Kind == Collisions.Kind.File);
    }

    /// cwd, plus the last turn's recap when the writer carries one, its subagents and
    /// what it has cost when the mod reports them.
    public static string RowToolTip(Session s, double now)
    {
        var out_ = string.IsNullOrEmpty(s.Recap) ? s.Cwd : $"{s.Cwd}\n\n{s.Agent.Name}: {s.Recap}";
        if (s.SubagentDetails.Count > 0)
            out_ += "\n\n" + string.Join("\n", s.SubagentDetails.Select(d => "↳ " + SubagentLine.Text(d, now)));
        if (CostText.Short(s.CostUsd) is { } cost)
            out_ += $"\n\n{cost} so far (API prices)" + (CostBudget.Note(s.CostUsd) is { } n ? $", {n}" : "");
        if (ContextGauge.Detail(s.ContextPercent, ContextTrend.Shared.ForecastFor(s)) is { } ctx) out_ += "\n\n" + ctx;
        if (s.Blocked is { } b) out_ += "\n\n" + b.Text + (b.Detail.Length == 0 ? "" : "\n" + b.Detail);
        return out_;
    }

    /// Greedy word wrap for a disabled menu line: a menu item never wraps by itself, it
    /// widens the whole menu to fit.
    public static string Wrapped(string text, int width)
    {
        var lines = new List<string>();
        var line = "";
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Length > 0 && line.Length + 1 + word.Length > width)
            {
                lines.Add(line);
                line = "";
            }
            line += (line.Length == 0 ? "" : " ") + word;
        }
        if (line.Length > 0) lines.Add(line);
        return string.Join("\n", lines);
    }

    /// Reconciling an OPEN menu with fresh state without adding or removing rows. Returns
    /// null when fresh state needs rows that aren't displayed (a new session or request —
    /// growth needs a real rebuild); otherwise the request tags whose strips are gone
    /// (mute them so an answered request can't be answered twice) and the sessions that
    /// ended (show them ended). A request replaced under the same file name counts as a
    /// row not displayed, so the menu rebuilds.
    public static (IReadOnlySet<string> MutedTags, IReadOnlySet<string> EndedSessions)? Refresh(
        IReadOnlyList<MenuEntry> displayed, IReadOnlyList<Session> sessions, IReadOnlyList<ApprovalRequest> requests)
    {
        var shownSessions = displayed.OfType<MenuEntry.SessionRow>().Select(r => r.Session.Id).ToHashSet();
        var shownTags = displayed.OfType<MenuEntry.Strip>().Select(r => r.Tag).ToHashSet();
        if (!sessions.All(s => shownSessions.Contains(s.Id))) return null;
        if (!requests.All(r => shownTags.Contains(RequestKey(r)))) return null;
        var live = requests.Select(RequestKey).ToHashSet();
        var liveSessions = sessions.Select(s => s.Id).ToHashSet();
        return (shownTags.Where(t => !live.Contains(t)).ToHashSet(),
                shownSessions.Where(id => !liveSessions.Contains(id)).ToHashSet());
    }
}
