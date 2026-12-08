using System.Globalization;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Usage;

/// What a session has cost, as the island and the menu say it. Claude Code prices
/// every turn, on a subscription too, so the figure is "what this would cost at
/// API prices", and the tooltip says so rather than the chip.
public static class CostText
{
    /// "$0.42", "$12", "<$0.01" — null when unknown or nothing yet.
    public static string? Short(double? usd)
    {
        if (usd is not { } v || !(v > 0)) return null;
        if (v < 0.01) return "<$0.01";
        if (v < 10) return "$" + v.ToString("F2", CultureInfo.InvariantCulture);
        return "$" + Math.Round(v, MidpointRounding.AwayFromZero).ToString("F0", CultureInfo.InvariantCulture);
    }

    public const string Note = "What this session has cost so far at API prices, as Claude Code counts it. On a subscription it is not what you are billed.";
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
            var mins = (long)(Math.Max(0, now - a.Since) / 60);
            parts.Add(mins < 1 ? "<1m" : mins.ToString(CultureInfo.InvariantCulture) + "m");
        }
        if (a.Background) parts.Add("background");
        return string.Join(" · ", parts);
    }

    /// All of them on one line: the newest one's task in its own words (its kind
    /// when it gave none), the others as a count — "find the merge +2". Kind, model
    /// and time are in the tooltip. Null when there are none.
    public static string? Summary(IReadOnlyList<ModReport.Subagent> agents, double now)
    {
        if (agents.Count == 0) return null;
        var newest = agents[^1];
        var line = newest.What.Length == 0 ? newest.Type : newest.What;
        return agents.Count > 1 ? line + "  +" + (agents.Count - 1).ToString(CultureInfo.InvariantCulture) : line;
    }

    /// "claude-haiku-5-5" → "haiku"; anything else as it came.
    public static string? ShortModel(string id)
    {
        if (id.Length == 0) return null;
        var lower = id.ToLowerInvariant();
        foreach (var family in new[] { "fable", "opus", "sonnet", "haiku" })
            if (lower.Contains(family, StringComparison.Ordinal)) return family;
        return id;
    }
}
