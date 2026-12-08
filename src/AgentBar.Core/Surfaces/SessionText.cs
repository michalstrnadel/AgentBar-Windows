using System.Globalization;
using AgentBar.Core.Games;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Surfaces;

/// A working session that has gone quiet: no word from its agent for a while.
///
/// A question, not a verdict — a long test run is quiet too, and it is fine. So
/// the flag says **"quiet 12m?"**, never "stuck", and it only offers the jump to
/// the session that a click on the row already makes. Every hook write moves a
/// session's `ts`, so silence is measured from the last one.
public static class QuietWatch
{
    public const string Key = "quietWatchMinutes";
    public static readonly IReadOnlyList<int> Choices = new[] { 0, 10, 20, 30 };

    /// Minutes of silence before the flag, 0 for never. Ten unless changed. The host
    /// sets it from its preferences; Core keeps the value so every row reads one.
    public static int Minutes { get; set; } = 10;

    public static int Read(IPrefsStore d) => d.GetInt(Key) ?? 10;

    /// How long `s` has been quiet, in whole minutes, when that is long enough to say
    /// so; null otherwise. Only a session that is working and on this PC: one waiting
    /// on you is quiet because of you, a decayed row is already a guess, and a cloud
    /// run is not ours to time.
    public static int? QuietMinutes(Session s, double? now = null, int? threshold = null)
    {
        var minutes = threshold ?? Minutes;
        if (minutes <= 0 || !s.State.IsWorking() || s.Decayed || s.Entrypoint == "cloud" || s.Ts <= 0) return null;
        var quiet = (now ?? Session.UnixNow()) - s.Ts;
        if (quiet < minutes * 60.0) return null;
        return (int)(quiet / 60);
    }

    public static string Label(int minutes) =>
        minutes < 60 ? $"quiet {minutes}m?" : $"quiet {minutes / 60}h {minutes % 60}m?";
}

/// What a session has cost, as the island and the menu say it. Claude Code prices
/// every turn, on a subscription too, so the figure is "what this would cost at API
/// prices", and the tooltip says so rather than the chip.
public static class CostText
{
    /// "$0.42", "$12", "<$0.01" — null when unknown or nothing yet.
    public static string? Short(double? usd)
    {
        if (usd is not { } v || !(v > 0)) return null;
        if (v < 0.01) return "<$0.01";
        if (v < 10) return "$" + v.ToString("0.00", CultureInfo.InvariantCulture);
        return "$" + Math.Round(v, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);
    }

    public const string Note = "What this session has cost so far at API prices, as Claude Code counts it. "
                               + "On a subscription it is not what you are billed.";
}

/// One subagent at work, in a line: "Explore · list files · haiku · 2m".
public static class SubagentLine
{
    public static string Text(ModReport.Subagent a, double now)
    {
        var parts = new List<string> { a.Type };
        if (a.What.Length > 0) parts.Add(a.What);
        if (ShortModel(a.Model) is { } m) parts.Add(m);
        if (a.Since > 0)
        {
            var mins = (int)(Math.Max(0, now - a.Since) / 60);
            parts.Add(mins < 1 ? "<1m" : $"{mins}m");
        }
        if (a.Background) parts.Add("background");
        return string.Join(" · ", parts);
    }

    /// All of them on one line: the newest one's task in its own words (its kind when
    /// it gave none), the others as a count — "find the merge +2". null when none.
    public static string? Summary(IReadOnlyList<ModReport.Subagent> agents, double now)
    {
        if (agents.Count == 0) return null;
        var newest = agents[^1];
        var line = newest.What.Length == 0 ? newest.Type : newest.What;
        return agents.Count > 1 ? $"{line}  +{agents.Count - 1}" : line;
    }

    /// "claude-haiku-5-5" → "haiku"; anything else as it came.
    public static string? ShortModel(string id)
    {
        if (id.Length == 0) return null;
        foreach (var family in new[] { "fable", "opus", "sonnet", "haiku" })
            if (id.ToLowerInvariant().Contains(family)) return family;
        return id;
    }
}

/// A per-session budget the person set in Settings ▸ Usage: a session whose cost (at
/// API prices) has reached it gets an amber cost chip and a line in its tooltip. That is
/// all it does — it never stops, interrupts or answers a session (rule 3) and never puts
/// anything on the screen by itself (rule 2). Off until a positive amount is typed in.
public static class CostBudget
{
    public const string Key = "sessionCostBudget";
    /// Anything at or above this is not a budget anybody meant; read as off.
    public const double Ceiling = 1_000_000.0;

    /// The budget in dollars, null when off. The host sets it from its preferences.
    public static double? Limit { get; set; }

    /// A stored or typed value as a budget: a positive, finite amount under the
    /// ceiling ("5", "$5", "2.50", "2,50"). Everything else is off.
    public static double? Parse(string? raw)
    {
        if (raw is null) return null;
        var t = raw.Trim().Replace("$", "").Replace(",", ".").Trim();
        if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return null;
        return double.IsFinite(v) && v > 0 && v < Ceiling ? v : null;
    }

    public static double? Parse(double value) =>
        double.IsFinite(value) && value > 0 && value < Ceiling ? value : null;

    public static bool IsOver(double? cost, double? limit)
        => limit is { } l && cost is { } c && double.IsFinite(c) && c >= l;

    public static bool IsOver(double? cost) => IsOver(cost, Limit);

    /// "$5", "$2.50" — whole dollars without cents.
    public static string Amount(double limit) =>
        limit == Math.Round(limit)
            ? "$" + limit.ToString("0", CultureInfo.InvariantCulture)
            : "$" + limit.ToString("0.00", CultureInfo.InvariantCulture);

    /// "over your $5 budget" when `cost` has reached it, null otherwise.
    public static string? Note(double? cost, double? limit)
        => IsOver(cost, limit) && limit is { } l ? $"over your {Amount(l)} budget" : null;

    public static string? Note(double? cost) => Note(cost, Limit);
}

/// What an empty session list says. Text only: the menu and the island each draw it
/// their own way (CLAUDE.md rule 2), and this is the one place the words live.
///
/// Two different empties. Nothing running after a day of work is ordinary and needs
/// one line. Nothing running on a fresh install is the moment a new user decides
/// whether AgentBar works at all — and the usual reason for it is that every session
/// they have open started before the hooks existed, which nothing on screen would
/// otherwise tell them.
public static class EmptyState
{
    public static string Title(bool firstRun) => firstRun ? "Waiting for your first session" : "No active sessions";

    public static string? Hint(bool firstRun) => firstRun
        ? "Start a new one in any agent you have — sessions already open began before AgentBar was watching."
        : null;

    /// No session has ever ended on this PC: `history.jsonl` is written as sessions
    /// finish, so an absent or empty file means none has.
    public static bool FirstRun(string? historyFile = null)
    {
        var path = historyFile ?? Home.AgentBarHome.PathOf("history.jsonl");
        try { return !File.Exists(path) || new FileInfo(path).Length == 0; }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }
}
