using AgentBar.Core.Sessions;
using AgentBar.Core.Usage;

namespace AgentBar.Core.Surfaces;

/// Which colour a row's dot is. An enum rather than a colour so the mapping is testable
/// without a drawing context.
public enum RowDot { Waiting, Asking, Working, Failed, Quiet, Ended }

/// Everything one session's tray row says, as plain values (macOS
/// `SessionRowView.Content`): the agent's mark, a state dot, `project · branch` and what
/// it is doing on the left, how long it has run and whose it is in two aligned columns
/// on the right. Menu surface only — the island draws its rows its own way.
public sealed record SessionRowContent(RowDot Dot, string Name, string Detail, string Elapsed, string Agent, string AgentId)
{
    /// "ctx 82%" once a session's context is filling up, "" until then.
    public string Context { get; init; } = "";
    public ContextGauge.Level ContextLevel { get; init; } = ContextGauge.Level.Hidden;
    /// "compacts in about 2 turns" when `ContextTrend` has a forecast, else "".
    public string ContextForecast { get; init; } = "";

    public static SessionRowContent For(Session s, bool ended = false, double? now = null)
    {
        var name = string.IsNullOrEmpty(s.Project) ? "session" : s.Project;
        if (s.GitBranch is { } branch) name += " · " + branch;
        var agent = s.Agent.Name.ToUpperInvariant();
        if (ended) return new SessionRowContent(RowDot.Ended, name, "ended", "", agent, s.AgentId);

        var dot = s.State switch
        {
            SessionState.Permission => RowDot.Waiting,
            SessionState.Question => RowDot.Asking,
            SessionState.Thinking or SessionState.Tool => RowDot.Working,
            SessionState.Error => RowDot.Failed,
            _ => RowDot.Quiet,
        };
        var detail = s.State switch
        {
            // A held call's label is the command being held: the one thing worth reading.
            SessionState.Permission => s.HeldByMod ? s.Label : s.PermissionWord,
            SessionState.Error => string.IsNullOrEmpty(s.Label) ? "failed" : "failed — " + s.Label,
            _ => s.Label,
        };
        // A working row that has gone silent says so, ahead of its last label.
        if (QuietWatch.QuietMinutes(s, now) is { } quiet)
            detail = QuietWatch.Label(quiet) + (detail.Length == 0 ? "" : " · " + detail);
        // Done rows say WHAT finished. 60 characters keeps the menu from ballooning; the
        // tooltip carries the full line.
        if (detail.Length == 0 && s.State is SessionState.Done or SessionState.Idle && s.Recap.Length > 0)
            detail = (s.Recap.Length > 60 ? s.Recap[..60] : s.Recap) + (s.Recap.Length > 60 ? "…" : "");
        // …unless the turn left work running: that is the more useful half-line.
        if (s.State == SessionState.Done && s.Background is { } bg) detail = bg.Text;
        // A refusal by auto mode outranks both: the agent did not get what it tried.
        if (s.Blocked is { } b && s.State is not SessionState.Permission and not SessionState.Question) detail = b.Text;
        var soon = ContextTrend.Shared.ForecastFor(s);
        return new SessionRowContent(dot, name, detail, s.Elapsed(now) ?? "", agent, s.AgentId)
        {
            Context = ContextGauge.Text(s.ContextPercent) ?? "",
            ContextLevel = ContextGauge.LevelOf(s.ContextPercent, soon),
            ContextForecast = soon?.Text ?? "",
        };
    }

    /// The same words as one line, for screen readers and type-to-select.
    public string PlainTitle
    {
        get
        {
            var context = Context.Replace("ctx ", "context ")
                + (Context.Length == 0 ? "" : " full")
                + (Context.Length == 0 || ContextForecast.Length == 0 ? "" : ", " + ContextForecast);
            return string.Join(", ", new[] { Name, Detail, context, Elapsed, Agent }.Where(x => x.Length > 0));
        }
    }

    public static uint DotColor(RowDot dot, uint agentColor) => dot switch
    {
        RowDot.Waiting => Palette.AmberDot,
        RowDot.Asking => Palette.QuestionDot,
        RowDot.Working => agentColor,
        RowDot.Failed => Palette.SystemRed,
        RowDot.Quiet => Palette.White(0.35),
        _ => Palette.White(0.2),
    };
}
