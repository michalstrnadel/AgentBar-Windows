using AgentBar.Core.Ledger;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Rules;

/// Rules worth writing, read out of what you already decided: a prompt you have
/// answered the same way every time, often enough to be a habit (`RuleOffer`, the
/// card's own test), in the directory you answered it in, that no rule of yours covers
/// yet. Shown on Settings ▸ Rules as an offer; "Write it…" opens the sheet in Watching,
/// and nothing exists until the person presses Add.
///
/// Only the person's own rows count. A rule's answers, Claude Code's own decisions and
/// anything the agent suggested (`ruleSuggestion`) never do: a rule must never
/// originate in what the thing it guards produced. **Nothing here writes a rule.**
public static class RuleSuggestions
{
    public sealed record Suggestion(string Shape, string Cwd, string Decision, int Count, double LastAt, string Display)
    {
        public string Key => $"{Shape}|{Cwd}";
    }

    /// How far back the habit is read.
    public const double Window = 30 * 86_400;
    public const string DismissedKey = "dismissedRuleSuggestions";

    public static List<Suggestion> Make(IReadOnlyList<DecisionLedger.Record> ledger, IReadOnlyList<RulesStore.Rule> rules,
                                        IReadOnlySet<string> dismissed, double? now = null)
    {
        var start = (now ?? Session.UnixNow()) - Window;
        var rows = ledger.Where(r => r.Ts >= start && r.IsPersonal && r.Cwd.Length != 0
                                     && r.Shape != "tool:AskUserQuestion"
                                     && r.Decision is "allow" or "always" or "deny");
        var groups = new Dictionary<string, List<DecisionLedger.Record>>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var r in rows)
        {
            var key = $"{r.Shape}|{r.Cwd}";
            if (!groups.TryGetValue(key, out var g)) { groups[key] = g = new List<DecisionLedger.Record>(); order.Add(key); }
            g.Add(r);
        }

        var output = new List<Suggestion>();
        foreach (var key in order)
        {
            if (dismissed.Contains(key)) continue;
            var group = groups[key];
            var first = group[0];
            var summary = DecisionLedger.SummaryOf(first.Shape, first.Cwd, group);
            if (DecisionLedger.RuleOffer(summary, first.Shape, first.Cwd) is not { } way
                || Covered(first.Shape, first.Cwd, rules))
                continue;
            var newest = group.OrderBy(r => r.Ts).Last();
            output.Add(new Suggestion(first.Shape, first.Cwd, way, summary.Total, summary.LastAt,
                                      newest.Display.Length == 0 ? first.Shape : newest.Display));
        }
        return output.OrderByDescending(s => s.Count).ThenByDescending(s => s.LastAt).ToList();
    }

    /// Whether a rule already speaks for this shape here — on, watching or off: an off
    /// rule is a decision about this prompt too, and offering a second one beside it
    /// would be nagging.
    public static bool Covered(string shape, string cwd, IReadOnlyList<RulesStore.Rule> rules) =>
        rules.Any(rule => (rule.Shape == shape || RuleEngine.ServerWide(rule.Shape, shape))
                          && (rule.Cwd.Length == 0 || RulePath.DirectoryIsWithin(cwd, rule.Cwd)));

    /// What "Write it…" opens the sheet with. The sheet starts in Watching.
    public static RuleText.Prefill Prefill(Suggestion s) => new(s.Decision, s.Shape, s.Cwd, s.Display);

    public static IReadOnlySet<string> Dismissed =>
        (DecisionPrefs.Store.GetString(DismissedKey) ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.Ordinal);

    public static void Dismiss(Suggestion s) =>
        DecisionPrefs.Store.SetString(DismissedKey,
            string.Join("\n", Dismissed.Append(s.Key).Distinct().OrderBy(k => k, StringComparer.Ordinal)));
}
