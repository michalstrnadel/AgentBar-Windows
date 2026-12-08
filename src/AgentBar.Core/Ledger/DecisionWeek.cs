using AgentBar.Core.Rules;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Ledger;

/// "Your week of decisions": which prompts held your agents up most over the last seven
/// days, and what the rules you already wrote did — or, while watching, would have done
/// — about them.
///
/// Pure: the ledger, the rules and the clock come in, a value comes out, and the wording
/// is made here too so it can be tested. `DecisionWeekView` only draws it.
///
/// It reads the ledger the way every other count that is a claim about the person does
/// (`Record.IsPersonal`). A question (`tool:AskUserQuestion`) is not a permission and no
/// rule speaks for one, so it is left out.
///
/// **It never writes a rule.** When one would fit, it offers the same sheet the
/// approval card offers — prefilled, starting in Watching, saved only by the person's
/// click. The offer uses the card's own test (`ShouldOfferRule`) so the two can never
/// disagree about what "answered the same way" means.
public static class DecisionWeek
{
    public const double Span = 7 * 86_400;
    /// How many shapes the list shows. The page is a window, not a report.
    public const int Shown = 5;
    /// Rows the shapes are made of: your verdicts and deferrals.
    public static readonly IReadOnlySet<string> Counted = new HashSet<string> { "allow", "always", "deny", "defer" };
    public const string Question = "tool:AskUserQuestion";

    public sealed record Item
    {
        public string Shape { get; set; } = "";
        /// Times you were asked and answered in AgentBar.
        public int Asked { get; set; }
        public double Waited { get; set; }
        /// Rows carrying no wait — written by a hook too old to stamp the request — which
        /// make `Waited` a floor rather than a total.
        public int Untimed { get; set; }
        public int Allowed { get; set; }
        public int Denied { get; set; }
        public int Deferred { get; set; }
        /// The newest request line, for the sheet's "From …".
        public string Display { get; set; } = "";
        /// The directory this was asked in most; what an offered rule is prefilled with.
        public string Cwd { get; set; } = "";
        public RuleNote? Rule { get; set; }
        /// "allow" | "deny" when no rule has this shape and you answered it the same way
        /// every time — the "Write a rule…" button. Null otherwise.
        public string? Offer { get; set; }
    }

    /// The rule that has this shape, and what it did with it this week.
    public sealed record RuleNote(RulesStore.Rule Rule)
    {
        /// Watching: your answers since it started watching that fall where it reaches.
        public int Reachable { get; set; }
        /// Watching: whether you did what it would have.
        public DecisionLedger.Agreement Agreement { get; set; } = new();
        /// Answering: what it answered itself this week.
        public DecisionLedger.Summary Fired { get; set; } = new();
    }

    public sealed record Week
    {
        /// Where counting starts: seven days ago, or later when the ledger itself starts
        /// later (`StartedLate`).
        public double Since { get; set; }
        public bool StartedLate { get; set; }
        public List<Item> Items { get; set; } = new();
        /// Shapes asked this week beyond the ones shown.
        public int More { get; set; }
        public int Asked { get; set; }
        public double Waited { get; set; }
        public int Untimed { get; set; }
        /// Answers your rules gave themselves this week.
        public int ByRules { get; set; }
        /// What Claude Code's auto mode refused this week. Never among `Asked`.
        public DecisionLedger.AutoRefusals AutoRefused { get; set; } = new();

        public bool IsEmpty => Asked == 0 && ByRules == 0 && AutoRefused.Count == 0;
    }

    public static Week Make(IReadOnlyList<DecisionLedger.Record> ledger, IReadOnlyList<RulesStore.Rule> rules, double? now = null)
    {
        var end = now ?? Session.UnixNow();
        var start = end - Span;
        var week = new Week { Since = start };
        var stamped = ledger.Select(r => r.Ts).Where(t => t > 0).ToList();
        if (stamped.Count > 0 && stamped.Min() > start)
        {
            week.Since = stamped.Min();
            week.StartedLate = true;
        }
        var inWeek = ledger.Where(r => r.Ts >= start && r.Ts <= end).ToList();
        week.ByRules = DecisionLedger.ByRules(inWeek, start, end);
        week.AutoRefused = DecisionLedger.AutoRefusalsIn(inWeek, start, end);
        var mine = inWeek.Where(r => r.IsPersonal && Counted.Contains(r.Decision) && r.Shape != Question);

        var groups = new Dictionary<string, List<DecisionLedger.Record>>(StringComparer.Ordinal);
        foreach (var r in mine)
        {
            if (!groups.TryGetValue(r.Shape, out var g)) groups[r.Shape] = g = new List<DecisionLedger.Record>();
            g.Add(r);
        }

        var items = groups.Select(kv =>
        {
            var item = new Item { Shape = kv.Key, Asked = kv.Value.Count };
            foreach (var r in kv.Value)
            {
                item.Waited += r.Waited;
                if (r.Waited < 0.5) item.Untimed++;
                switch (r.Decision)
                {
                    case "allow" or "always": item.Allowed++; break;
                    case "deny": item.Denied++; break;
                    default: item.Deferred++; break;
                }
            }
            item.Display = kv.Value.OrderBy(r => r.Ts).Last().Display;
            item.Cwd = MostAsked(kv.Value);
            return item;
        }).ToList();
        week.Asked = items.Sum(i => i.Asked);
        week.Waited = items.Sum(i => i.Waited);
        week.Untimed = items.Sum(i => i.Untimed);
        items = items.OrderByDescending(i => i.Waited).ThenByDescending(i => i.Asked)
            .ThenBy(i => i.Shape, StringComparer.Ordinal).ToList();
        week.More = Math.Max(0, items.Count - Shown);
        week.Items = items.Take(Shown).Select(item =>
        {
            var rows = groups.GetValueOrDefault(item.Shape) ?? new List<DecisionLedger.Record>();
            var candidates = rules.Where(r => r.Shape == item.Shape).ToList();
            if (Pick(candidates, rows) is { } rule) item.Rule = Note(rule, rows, inWeek, start);
            else item.Offer = OfferFor(item, rows);
            return item;
        }).ToList();
        return week;
    }

    /// The directory a shape was asked in most; the newest wins a tie.
    private static string MostAsked(IReadOnlyList<DecisionLedger.Record> rows)
    {
        var count = new Dictionary<string, (int N, double Last)>(StringComparer.Ordinal);
        foreach (var r in rows)
        {
            var c = count.GetValueOrDefault(r.Cwd);
            count[r.Cwd] = (c.N + 1, Math.Max(c.Last, r.Ts));
        }
        return count.Count == 0 ? "" : count.OrderByDescending(kv => kv.Value.N).ThenByDescending(kv => kv.Value.Last).First().Key;
    }

    /// Whether `rule` reaches a row — `RuleEngine.Matches`, with an Off rule asked as if
    /// it were on, because "where would it apply" is the question here.
    public static bool Reaches(RulesStore.Rule rule, DecisionLedger.Record r)
    {
        var live = rule.Mode == RulesStore.Mode.Off ? rule with { Mode = RulesStore.Mode.Watch } : rule;
        return RuleEngine.Matches(live, r.Shape, r.Agent, r.Cwd);
    }

    /// Of several rules with one shape, the one reaching most of this week's prompts;
    /// between equals, the one doing most (answering, watching, off).
    private static RulesStore.Rule? Pick(IReadOnlyList<RulesStore.Rule> rules, IReadOnlyList<DecisionLedger.Record> rows)
    {
        static int Rank(RulesStore.Mode m) => m == RulesStore.Mode.On ? 2 : m == RulesStore.Mode.Watch ? 1 : 0;
        RulesStore.Rule? best = null;
        (int, int) bestKey = (-1, -1);
        foreach (var r in rules)
        {
            var key = (rows.Count(x => Reaches(r, x)), Rank(r.Mode));
            // The first of equals stays, as Swift's `max(by:)` keeps it.
            if (best is null || key.CompareTo(bestKey) > 0) { best = r; bestKey = key; }
        }
        return best;
    }

    private static RuleNote Note(RulesStore.Rule rule, IReadOnlyList<DecisionLedger.Record> rows,
                                 IReadOnlyList<DecisionLedger.Record> inWeek, double start)
    {
        var n = new RuleNote(rule);
        switch (rule.Mode)
        {
            case RulesStore.Mode.Watch:
                // Counted from its last save, as the rules list counts it.
                var from = Math.Max(start, rule.Created);
                n.Reachable = rows.Count(r => r.Ts >= from && Reaches(rule, r));
                n.Agreement = DecisionLedger.AgreementOf(rule.Id, inWeek, rule.Created);
                break;
            case RulesStore.Mode.On:
                n.Fired = DecisionLedger.Firings(rule.Id, inWeek);
                break;
        }
        return n;
    }

    /// The card's own test, in the directory this was asked in most.
    private static string? OfferFor(Item item, IReadOnlyList<DecisionLedger.Record> rows) =>
        DecisionLedger.RuleOffer(DecisionLedger.SummaryOf(item.Shape, item.Cwd, rows), item.Shape, item.Cwd);

    /// What "Write a rule…" opens the sheet with. Mode stays the sheet's default,
    /// Watching — the same as every new rule.
    public static RuleText.Prefill? Prefill(Item item) =>
        item.Offer is { } way ? new RuleText.Prefill(way, item.Shape, item.Cwd, item.Display) : null;

    // MARK: - Wording

    /// "<1m", "34m", "2h", "2h 5m" — `HistoryDigest.duration`.
    public static string Duration(double seconds)
    {
        var s = (long)seconds;
        if (s < 60) return "<1m";
        if (s < 3600) return $"{s / 60}m";
        var h = s / 3600;
        var m = s % 3600 / 60;
        return m == 0 ? $"{h}h" : $"{h}h {m}m";
    }

    /// "Last 7 days" — or "Since Tue" when the record itself is younger than that.
    public static string SpanText(Week w, double? now = null) =>
        w.StartedLate ? "Since " + DecisionLedger.Ago(w.Since, now) : "Last 7 days";

    /// The card's second line: the totals, and what your rules did on their own.
    public static string Summary(Week w, double? now = null)
    {
        var parts = new List<string> { SpanText(w, now) };
        if (w.Asked > 0) parts.Add($"asked {w.Asked}×, " + WaitPhrase(w.Waited, w.Untimed, w.Asked));
        if (w.ByRules > 0) parts.Add($"your rules answered {w.ByRules} more");
        if (w.AutoRefused.Count > 0) parts.Add(w.AutoRefused.Phrase);
        return string.Join(" · ", parts);
    }

    /// "6m waited", "at least 6m waited" when some rows carry no time, and "wait not
    /// recorded" when none do. Never a number dressed up as more than it is.
    public static string WaitPhrase(double waited, int untimed, int asked)
    {
        if (untimed >= asked) return "wait not recorded";
        var d = Duration(waited);
        return untimed > 0 ? $"at least {d} waited" : $"{d} waited";
    }

    /// The right-hand side of a row: "14× · 6m waited".
    public static string Figure(Item item) => $"{item.Asked}× · " + WaitPhrase(item.Waited, item.Untimed, item.Asked);

    /// The row's second line: how you answered, then the rule.
    public static string Detail(Item item, double? now = null)
    {
        var how = new List<string>();
        if (item.Allowed > 0) how.Add($"allowed {item.Allowed}");
        if (item.Denied > 0) how.Add($"denied {item.Denied}");
        if (item.Deferred > 0) how.Add($"sent {item.Deferred} to the terminal");
        var joined = string.Join(", ", how);
        var you = joined.Length == 0 ? "" : char.ToUpperInvariant(joined[0]) + joined[1..];
        if (item.Rule is not { } n) return you + (item.Offer is null ? " · no rule" : " · no rule yet");
        return you + " · " + RuleClause(n, now);
    }

    /// "allow rule in AgentBar" / "deny rule everywhere".
    public static string RuleName(RulesStore.Rule r) =>
        $"{(r.IsAllow ? "allow" : "deny")} rule " + (r.Cwd.Length == 0 ? "everywhere" : "in " + RuleText.Leaf(r.Cwd));

    public static string RuleClause(RuleNote n, double? now = null)
    {
        // The mode in the words the rules list uses for it, so the two pages name one
        // state one way.
        var name = n.Rule.Mode.Title().ToLowerInvariant() + " " + RuleName(n.Rule);
        switch (n.Rule.Mode)
        {
            case RulesStore.Mode.Off:
                return RuleName(n.Rule) + " is off";
            case RulesStore.Mode.On:
                var did = n.Fired.Total;
                return did == 0 ? $"{name} took none this week" : $"{name} took {did} itself";
            default:
                var a = n.Agreement;
                if (n.Reachable <= 0) return $"{name} has met none of these yet";
                // Each of your answers pairs with at most one of its notes, so this cannot
                // exceed what you answered — clamped anyway.
                var would = Math.Min(a.Witnessed, n.Reachable);
                var text = $"{name} would have answered {would} of {n.Reachable}";
                if (a.Agreed > 0 && a.AgreedWaited >= 0.5)
                    text += a.AgreedWaited < 60 ? ", under a minute" : ", about " + Duration(a.AgreedWaited);
                if (a.Disagreed > 0) text += $" · you went the other way {a.Disagreed}×";
                return text;
        }
    }

    /// The empty card's sentence.
    public static string EmptyText(bool ledgerOn) => ledgerOn
        ? "Nothing asked you in the last 7 days. A prompt you answer in AgentBar is counted here."
        : "Remember what I decided is off, so no new answer is counted.";
}
