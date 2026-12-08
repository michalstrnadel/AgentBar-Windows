using AgentBar.Core.Home;
using AgentBar.Core.Rules;
using AgentBar.Core.Sessions;
using AgentBar.Core.Wiring;

namespace AgentBar.Core.Ledger;

/// **Settings ▸ Claude Code ▸ Answered without you**: what Claude Code ran or refused on
/// its own, before any prompt existed, as the AgentBar mod saw it — and on whose
/// say-so: one of your Claude Code rules, its permission mode, or a hook.
///
/// The other half of the record this page keeps. Every count elsewhere on the page is
/// about you; this one is the part of the day nobody asked you about, and it is kept
/// apart for the same reason rule rows are (`Record.IsPersonal`). Read from
/// `decisions.jsonl` (`via: "claude"`, written by `ClaudeDecisionIngest`), never from
/// the sidecars, so it says what was kept and nothing more.
public static class AnsweredWithoutYou
{
    public sealed record Tally
    {
        public int Allowed { get; set; }
        public int Denied { get; set; }
        public int Total => Allowed + Denied;

        internal void Add(bool allow)
        {
            if (allow) Allowed++; else Denied++;
        }
    }

    public sealed record Source(string Title, Tally Tally);

    public sealed record ShapeCount(string Shape, int Count);

    public sealed record Model
    {
        public Tally Today { get; init; } = new();
        public Tally Week { get; init; } = new();
        /// Rules first (most used, at most `MaxRules`), then auto mode, the mode, hooks.
        public List<Source> Sources { get; init; } = new();
        public List<ShapeCount> Shapes { get; init; } = new();
        /// The whole card when there is nothing to count, and why.
        public string? Empty { get; set; }
    }

    public const int MaxRules = 5;
    public const int MaxShapes = 3;
    public const double Span = 7 * 86_400;

    public const string ModOffText = "Turn on the Claude Code mod in Settings ▸ Agents to see what "
                                     + "Claude Code runs without asking you.";
    public const string LedgerOffText = "Remember what I decided is off, so what Claude Code decides "
                                        + "on its own is not kept either.";
    public const string NothingText = "Nothing in the last 7 days that Claude Code settled before "
                                      + "a prompt was due.";
    /// Said under every non-empty card. A card that read as "everything that ran unasked"
    /// would be the confident wrong number this page exists to replace.
    public const string BlindSpotText = "Not counted: what don't-ask mode refuses, "
                                        + "or anything in a session without AgentBar's hooks.";

    /// The card's contents. `modInstalled` and `ledgerOn` only choose between the empty
    /// states: rows in the ledger are counted whatever they say now.
    public static Model ModelOf(IEnumerable<DecisionLedger.Record> records, bool modInstalled, bool ledgerOn,
                                double? now = null, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var t = now ?? Session.UnixNow();
        var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds((long)(t * 1000)), zone);
        var dayStart = new DateTimeOffset(local.Date, local.Offset).ToUnixTimeSeconds();
        var weekStart = t - Span;
        var m = new Model();
        var rules = new Dictionary<string, Tally>(StringComparer.Ordinal);
        Tally mode = new(), hook = new(), auto = new();
        var shapes = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var r in records)
        {
            if (r.Via != "claude" || r.Ts < weekStart || r.Ts > t) continue;
            var allow = r.Decision == "allow";
            if (!allow && r.Decision != "deny") continue;
            m.Week.Add(allow);
            if (r.Ts >= dayStart) m.Today.Add(allow);
            switch (r.By)
            {
                case "rule":
                    var key = r.ClaudeRule.Length == 0 ? "?" : r.ClaudeRule;
                    if (!rules.TryGetValue(key, out var tally)) rules[key] = tally = new Tally();
                    tally.Add(allow);
                    break;
                case "hook": hook.Add(allow); break;
                case "auto": auto.Add(allow); break;
                default: mode.Add(allow); break;
            }
            if (allow && r.Shape.Length != 0) shapes[r.Shape] = shapes.GetValueOrDefault(r.Shape) + 1;
        }
        if (m.Week.Total <= 0)
        {
            m.Empty = !ledgerOn ? LedgerOffText : modInstalled ? NothingText : ModOffText;
            return m;
        }
        var ranked = rules.OrderByDescending(kv => kv.Value.Total).ThenBy(kv => kv.Key, StringComparer.Ordinal).ToList();
        foreach (var (rule, tally) in ranked.Take(MaxRules))
            m.Sources.Add(new Source(rule == "?" ? "A Claude Code rule" : $"Your Claude Code rule `{rule}`", tally));
        if (ranked.Count > MaxRules)
        {
            var rest = new Tally();
            foreach (var (_, tally) in ranked.Skip(MaxRules))
            {
                rest.Allowed += tally.Allowed;
                rest.Denied += tally.Denied;
            }
            m.Sources.Add(new Source($"{ranked.Count - MaxRules} more of your rules", rest));
        }
        // Before the mode: it is the one source that ran what Claude Code itself thought
        // worth asking about.
        if (auto.Total > 0) m.Sources.Add(new Source("Auto mode, instead of asking you", auto));
        if (mode.Total > 0) m.Sources.Add(new Source("Claude Code's permission mode", mode));
        if (hook.Total > 0) m.Sources.Add(new Source("A hook or another mod", hook));
        m.Shapes.AddRange(shapes.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .Take(MaxShapes).Select(kv => new ShapeCount(kv.Key, kv.Value)));
        return m;
    }

    /// "38 ran, 2 refused" — the verbs a person would use about commands.
    public static string Phrase(Tally t)
    {
        var parts = new List<string>();
        if (t.Allowed > 0) parts.Add($"{t.Allowed} ran");
        if (t.Denied > 0) parts.Add($"{t.Denied} refused");
        return parts.Count == 0 ? "none" : string.Join(", ", parts);
    }

    /// The card as lines of text, top to bottom.
    public static List<string> Lines(Model m)
    {
        if (m.Empty is { } empty) return new List<string> { empty };
        var output = new List<string> { $"Today {Phrase(m.Today)} · last 7 days {Phrase(m.Week)}" };
        foreach (var s in m.Sources) output.Add($"{s.Title} — {Phrase(s.Tally)}");
        if (m.Shapes.Count > 0)
            output.Add("Most often: " + string.Join(", ", m.Shapes.Select(s => $"{RuleText.Readable(s.Shape)} {s.Count}×")));
        output.Add(BlindSpotText);
        return output;
    }

    /// Whether the mod is in play here: switched on (`wire-enabled`, and not turned off by
    /// hand in `wire-disabled`), or something it wrote — a session started with
    /// `--plugin-dir` reports without any switch. Not its folder: every launch copies the
    /// bundled mod into `mods/`, switched on or not.
    public static bool ModInstalled(string? home = null)
    {
        if (!WiringPrefs.EffectiveDisabled(home).Contains(ClaudeModWiring.Id)) return true;
        var dir = AgentBarHome.PathOf("mods.d", home);
        try
        {
            return System.IO.Directory.Exists(dir)
                && System.IO.Directory.EnumerateFileSystemEntries(dir).Any(p => !System.IO.Path.GetFileName(p).StartsWith('.'));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    // MARK: - What Claude Code already allows

    /// For a rule of yours that approves a shape: the Claude Code settings rule that
    /// already allowed the same shape here in the last 7 days, most used first — so the
    /// rules list can say your rule is answering prompts Claude Code would not even show
    /// you. Null when there is none, or the rule refuses.
    public static string? ClaudeAlreadyAllows(RulesStore.Rule rule, IEnumerable<DecisionLedger.Record> records, double? now = null)
    {
        if (!rule.IsAllow) return null;
        var since = (now ?? Session.UnixNow()) - Span;
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var r in records)
        {
            if (r.Via == "claude" && r.Decision == "allow" && r.By == "rule" && r.ClaudeRule.Length != 0
                && r.Ts >= since && r.Shape == rule.Shape
                && (rule.Cwd.Length == 0 || RulePath.DirectoryIsWithin(r.Cwd, rule.Cwd)))
                counts[r.ClaudeRule] = counts.GetValueOrDefault(r.ClaudeRule) + 1;
        }
        return counts.Count == 0
            ? null
            : counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).First().Key;
    }

    public static string AlreadyAllowsNote(string claudeRule) => $"Claude Code already allows this itself (`{claudeRule}`)";
}
