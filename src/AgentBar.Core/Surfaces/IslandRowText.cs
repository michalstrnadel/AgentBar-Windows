using AgentBar.Core.Sessions;
using AgentBar.Core.Usage;

namespace AgentBar.Core.Surfaces;

/// What one island row says (macOS `IslandRowView`'s text half). The first row is the
/// hero — boxed, with the mark, a bold name and a status line that says in colour what
/// it wants; the rest are quiet one-liners. Words and colours here, drawing in the app.
public static class IslandRowText
{
    public static readonly uint WorkingBlue = Palette.Rgb(0.45, 0.72, 1);
    public static readonly uint DoneGreen = Palette.Rgb(0.40, 0.83, 0.45);

    public static string Name(Session s)
    {
        var name = string.IsNullOrEmpty(s.Project) ? "session" : s.Project;
        return s.GitBranch is { } b ? $"{name} · {b}" : name;
    }

    /// A compact row names the task when the writer carries it — "optimize queries"
    /// places a row faster than a repo name does. The repo stays in the tooltip.
    public static string CompactTitle(Session s) => string.IsNullOrEmpty(s.Prompt) ? Name(s) : s.Prompt;

    public static uint Dot(Session s) => s.State switch
    {
        SessionState.Permission => Palette.AmberDot,
        SessionState.Question => Palette.QuestionDot,
        SessionState.Thinking or SessionState.Tool => DoneGreen,
        SessionState.Error => Palette.SoftRed,
        _ => Palette.White(0.35),
    };

    /// The hero's second line: a coloured head and a quiet tail.
    public static (string Head, uint Tint, string Tail) HeroStatus(Session s)
    {
        switch (s.State)
        {
            case SessionState.Permission:
                return (s.PermissionWord, Palette.AmberDot, s.Label);
            case SessionState.Question:
                var q = s.Label.StartsWith("❓", StringComparison.Ordinal) ? s.Label["❓".Length..].Trim() : s.Label;
                return ($"{s.Agent.Name} asks", Palette.QuestionDot, q);
            case SessionState.Error:
                return ("failed", Palette.SoftRed, s.Label);
            case SessionState.Thinking:
            case SessionState.Tool:
                if (string.IsNullOrEmpty(s.Label)) return ("Working…", WorkingBlue, "");
                // "Bash  npm test" — the tool name carries the colour, the rest is quiet.
                // A label made only of colons reads the way an empty one does.
                var parts = s.Label.Split(':', 2).Select(p => p.Trim()).ToArray();
                if (parts[0].Length == 0 && (parts.Length < 2 || parts[1].Length == 0)) return ("Working…", WorkingBlue, "");
                return (parts[0], WorkingBlue, parts.Length > 1 ? parts[1] : "");
            default:
                return ("Done — click to jump", DoneGreen, "");
        }
    }

    /// `Handoff`: the chip is the way to carry the work over — a click on it opens the
    /// row's "Continue in" menu instead of jumping to the session.
    public sealed record Chip(string Text, uint Tint, string? ToolTip = null, string? Spoken = null, bool Handoff = false);

    /// Only what tells this row apart or wants a look. A compact row keeps only what is
    /// amber; the first row adds the quiet facts (model when it differs, cost).
    public static IReadOnlyList<Chip> Chips(Session s, bool compact, bool showModel, double now)
    {
        var out_ = new List<Chip>();
        var agent = s.Agent;
        if (!compact && showModel && s.ModelChip is { } m) out_.Add(new Chip(m, Palette.White(0.85)));
        var soon = ContextTrend.Shared.ForecastFor(s);
        if (ContextGauge.Text(s.ContextPercent) is { } ctx && (!compact || ContextGauge.LevelOf(s.ContextPercent, soon) != ContextGauge.Level.Notice))
            out_.Add(new Chip(ctx, ContextGauge.IslandTint(ContextGauge.LevelOf(s.ContextPercent, soon)),
                ContextGauge.Detail(s.ContextPercent, soon), ContextGauge.Spoken(s.ContextPercent, soon)));
        if (s.SubagentCount > 0 && !compact && s.SubagentDetails.Count == 0)
        {
            var n = s.SubagentCount;
            var kinds = s.SubagentTypes.Distinct().ToList();
            out_.Add(new Chip(n == 1 ? "1 subagent" : $"{n} subagents", Palette.White(0.85),
                kinds.Count == 0 ? "Working for this session" : string.Join(", ", kinds),
                $"{n} subagents working" + (kinds.Count == 0 ? "" : ": " + string.Join(", ", kinds))));
        }
        if (s.FailedSubagents > 0)
        {
            var n = s.FailedSubagents;
            out_.Add(new Chip(n == 1 ? "1 subagent failed" : $"{n} subagents failed", Palette.AmberDot,
                "A subagent's turn ended in an error or was cancelled"));
        }
        if (compact && s.Blocked is { } b)
            out_.Add(new Chip(b.Count > 1 ? $"{b.Count} refused" : "refused", Palette.AmberDot,
                b.Text + (b.Detail.Length == 0 ? "" : "\n" + b.Detail), b.Text));
        if (CostText.Short(s.CostUsd) is { } cost && (!compact || CostBudget.Note(s.CostUsd) is not null))
        {
            // Over the budget the person set: amber. It only flags; nothing stops it.
            var over = CostBudget.Note(s.CostUsd);
            out_.Add(new Chip(cost, over is null ? Palette.White(0.6) : Palette.AmberDot,
                over is null ? CostText.Note : $"{cost} so far, {over}.\n\n{CostText.Note}",
                $"Cost so far {cost}" + (over is null ? "" : $", {over}")));
        }
        if (s.Entrypoint == "cloud") out_.Add(new Chip("Cloud", Palette.White(1)));
        else if (s.Entrypoint == "claude-desktop") out_.Add(new Chip("Desktop", Palette.White(1)));
        else if (s.Entrypoint == "antigravity-app") out_.Add(new Chip(agent.Name == "Antigravity" ? "App" : agent.Name, Palette.White(1)));
        if (QuietWatch.QuietMinutes(s, now) is { } quiet)
            out_.Add(new Chip(QuietWatch.Label(quiet), Palette.AmberDot,
                $"No word from {agent.Name} for {quiet} minutes. A long command is quiet too — click the row to look.",
                $"Quiet for {quiet} minutes"));
        // The quota this session draws on runs out within half an hour: say when, and
        // make the chip the way to carry the work over (`Handoff`).
        if (Seams.RunningOut(s) is { } f && Extras.Handoff.CanHandOff(s, Directory.Exists))
        {
            var when = UsageCenter.When(f.RunsOutAt);
            out_.Add(new Chip(UsagePace.Short(f) + " ↗", Palette.AmberDot,
                $"{agent.Name}'s limit runs out ~{when} at this pace. Click to carry on in another agent.",
                $"Limit runs out at {when}. Continue in another agent", Handoff: true));
        }
        return out_;
    }
}
