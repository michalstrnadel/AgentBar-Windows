using System.Globalization;
using AgentBar.Core.Ledger;
using AgentBar.Core.Requests;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Rules;

/// The words and the pure decisions of the rules page and the rule sheet — what macOS
/// kept as statics on `RulesView` and `RuleSheet` — so the WPF views only draw them and
/// every sentence is testable here.
public static class RuleText
{
    /// `bash:git push` reads as `git push`; `edit:src/*.cs` keeps its prefix because
    /// "edit" is the half that says what happens.
    public static string Readable(string shape)
    {
        var colon = shape.IndexOf(':');
        if (colon < 0) return shape;
        var kind = shape[..colon];
        var rest = shape[(colon + 1)..];
        return kind == "bash" ? rest : $"{kind} {rest}";
    }

    /// A directory's own name, whichever separator wrote it.
    public static string Leaf(string path)
    {
        var t = path.Replace('\\', '/').TrimEnd('/');
        if (t.Length == 0) return path;
        var i = t.LastIndexOf('/');
        return i < 0 ? t : t[(i + 1)..];
    }

    /// "in AgentBar" / "everywhere".
    public static string Place(string cwd) => cwd.Length == 0 ? "everywhere" : "in " + Leaf(cwd);

    /// The page's header: "3 rules · 1 answering, 2 watching".
    public static string SummaryLine(IReadOnlyList<RulesStore.Rule> list)
    {
        if (list.Count == 0) return "No rules yet";
        var counts = RulesStore.AllModes.Select(m => (m, n: list.Count(r => r.Mode == m)))
            .Where(x => x.n > 0).Select(x => $"{x.n} {x.m.Title().ToLowerInvariant()}");
        return $"{list.Count} rule{(list.Count == 1 ? "" : "s")} · " + string.Join(", ", counts);
    }

    public const string NoRulesNote =
        "Until you write one, every prompt comes to you. That is the default and it stays the default.";

    public const string InvalidNote =
        "Nothing in the file is applied while any of it is wrong — a policy half in force is worse than none. "
        + "Fix the file, or move it aside.";

    /// The rule's second line, and what hovering it says.
    ///
    /// For a watching rule both counts start at the rule's last save (`Created`): rows
    /// from before an edit were about a rule with another shape, place or answer, and
    /// "would have allowed 14×" of a rule that no longer exists is not evidence about
    /// this one.
    public static (string Text, string? Tooltip, bool Empty) Trail(RulesStore.Rule rule,
        IReadOnlyList<DecisionLedger.Record> ledger, double? now = null)
    {
        var watching = rule.Mode == RulesStore.Mode.Watch;
        var rows = watching ? ledger.Where(r => r.Ts >= rule.Created).ToList() : ledger.ToList();
        var counts = watching ? DecisionLedger.WouldHave(rule.Id, rows) : DecisionLedger.Firings(rule.Id, rows);
        var text = DecisionLedger.FiringLine(counts, watching, now);
        string? tooltip = null;
        if (watching && !counts.IsEmpty)
        {
            var a = DecisionLedger.AgreementOf(rule.Id, rows, rule.Created);
            if (DecisionLedger.AgreementClause(a) is { } clause)
            {
                // Inside the "last …" that ends the would-have half, so the line still
                // reads as one sentence about one rule.
                var at = text.LastIndexOf(" · last ", StringComparison.Ordinal);
                text = at < 0 ? text + " · " + clause : text[..at] + " · " + clause + text[at..];
            }
            if (a.LastDisagreement is { } d)
            {
                var did = d.Decision == "deny" ? "denied" : "allowed";
                var what = d.Display.Length == 0 ? Readable(d.Shape) : d.Display;
                tooltip = $"Last time you went the other way: you {did} “{what}” "
                          + DecisionLedger.Ago(d.Ts, now) + " at " + Clock(d.Ts);
            }
        }
        if (rule.Tell.Length != 0) text += $" · tells it “{rule.Tell}”";
        if (rule.Note.Length != 0) text += " · " + rule.Note;
        // An approving rule whose prompts Claude Code mostly never shows you: worth one
        // clause, and the whole sentence when hovered.
        if (AnsweredWithoutYou.ClaudeAlreadyAllows(rule, ledger, now) is { } claude)
        {
            var note = AnsweredWithoutYou.AlreadyAllowsNote(claude);
            text += " · " + note;
            tooltip = tooltip is null ? note : tooltip + "\n" + note;
        }
        return (text, tooltip, counts.IsEmpty);
    }

    private static string Clock(double ts) =>
        DateTimeOffset.FromUnixTimeMilliseconds((long)(ts * 1000)).ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

    /// Whether the row offers "Let it answer": a watching rule whose evidence since its
    /// last save clears `DecisionLedger.CanLetItAnswer`. Offered, never pressed for you.
    public static bool MayLetItAnswer(RulesStore.Rule rule, IReadOnlyList<DecisionLedger.Record> ledger) =>
        rule.Mode == RulesStore.Mode.Watch
        && DecisionLedger.CanLetItAnswer(DecisionLedger.AgreementOf(rule.Id, ledger, rule.Created));

    /// What the confirmation says before a watching rule starts answering: the evidence,
    /// restated, and what changes.
    public static string LetItAnswerText(RulesStore.Rule rule, DecisionLedger.Agreement a)
    {
        var verb = rule.IsAllow ? "allowed" : "refused";
        var place = rule.Cwd.Length == 0 ? "" : " in " + Leaf(rule.Cwd);
        return $"{(rule.IsAllow ? "Allow" : "Deny")} {Readable(rule.Shape)}{place}.\n\n"
               + $"While it watched, you answered {a.Agreed} of its prompts here and {verb} "
               + $"every one, across {a.Days} days. It never disagreed with you."
               + (a.Unwitnessed > 0
                   ? $" {a.Unwitnessed} more were answered somewhere AgentBar cannot see, and are not counted either way."
                   : "")
               + "\n\nFrom now on it answers these itself, and every answer it gives is written down naming it. "
               + (rule.IsAllow ? "The live command is still checked first, exactly as before. " : "")
               + "You can set it back to Watching at any time.";
    }

    /// What the Remove confirmation says. Switching off is the other way out, and it
    /// says so.
    public static string RemoveText(RulesStore.Rule rule) =>
        $"{(rule.IsAllow ? "Allow" : "Deny")} {Readable(rule.Shape)}"
        + (rule.Cwd.Length == 0 ? "" : " in " + Leaf(rule.Cwd))
        + ".\n\nThe prompts it was answering will come back to you. What it already did stays in the "
        + "approval history. If you only want it to stop for now, set it to Off instead.";

    /// What a refused write says. Off and Remove are the safety exits, so a write that
    /// did not land is said out loud.
    public static string NotSavedText(RulesStore.Load current) => current is RulesStore.Load.Invalid inv
        ? "~/.agentbar/rules.json has a mistake in it, so AgentBar left the file exactly as it is: "
          + inv.Why + " Fix it there and try again."
        : "~/.agentbar/rules.json could not be written. Check that the folder is writable and that the rule "
          + "is still in the file, then try again.";

    // MARK: - The sheet

    /// What the rule sheet opens with. Mode starts at Watching — every new rule does.
    public sealed record Prefill
    {
        /// Empty for a new rule. Set means the sheet is editing that rule, and the id
        /// travels back out unchanged so the caller replaces rather than appends.
        public string Id { get; init; } = "";
        public string Decision { get; init; } = "allow";
        public string Shape { get; init; } = "";
        public string Cwd { get; init; } = "";
        public string Note { get; init; } = "";
        public string Tell { get; init; } = "";
        public RulesStore.Mode Mode { get; init; } = RulesStore.Mode.Watch;
        /// What the request said, so the sheet can show the exact line the person was
        /// looking at rather than only its shape.
        public string Display { get; init; } = "";

        public Prefill() { }

        public Prefill(RulesStore.Rule rule)
        {
            Id = rule.Id; Decision = rule.Decision; Shape = rule.Shape; Cwd = rule.Cwd;
            Note = rule.Note; Tell = rule.Tell; Mode = rule.Mode;
        }

        public Prefill(string decision, string shape, string cwd, string display)
        {
            Decision = decision; Shape = shape; Cwd = cwd; Display = display;
        }
    }

    /// Common enough to be worth offering on a machine whose approval history is empty —
    /// which is every machine on the day AgentBar is installed. Examples, not a
    /// recommendation: each one still has to be chosen, given a directory, and checked.
    public static readonly IReadOnlyList<string> CommonShapes = new[]
    {
        "bash:git status", "bash:git diff", "bash:git log", "bash:ls", "bash:cat",
        "bash:grep", "bash:rg", "bash:npm test", "bash:dotnet build", "bash:dotnet test", "bash:make",
        "bash:curl", "bash:rm",
    };

    /// Shapes this person has actually decided about, then the common ones. Not Claude
    /// Code's own decisions: a rule is written from what the person decided, and never
    /// from anything the agent produced. Nor a question's: no rule speaks for one.
    public static List<string> OfferedShapes(IReadOnlyList<DecisionLedger.Record> records, IReadOnlyList<string>? common = null)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var output = new List<string>();
        for (var i = records.Count - 1; i >= 0; i--)
        {
            var r = records[i];
            if (r.Via != "claude" && r.Shape.Length != 0 && r.Shape != "tool:AskUserQuestion" && seen.Add(r.Shape))
                output.Add(r.Shape);
        }
        foreach (var c in common ?? CommonShapes)
            if (seen.Add(c)) output.Add(c);
        return output;
    }

    /// Directories AgentBar has seen work happen in. The ledger first, then the session
    /// history (newest last in both lists), because a directory you decided something in
    /// is a better guess than one you merely worked in.
    public static List<string> KnownDirectories(string first, IReadOnlyList<DecisionLedger.Record> decisions,
                                                IReadOnlyList<string> historyCwds)
    {
        var cmp = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var seen = new HashSet<string>(cmp);
        var output = new List<string>();
        var decided = decisions.Reverse().Where(r => r.Via != "claude").Select(r => r.Cwd);
        foreach (var cwd in new[] { first }.Concat(decided).Concat(historyCwds.Reverse()))
            if (cwd.Length != 0 && seen.Add(cwd)) output.Add(cwd);
        return output;
    }

    /// The paragraph under the sheet's fields: what this rule will do, and — for an
    /// approval — everything it will never do.
    public static string Consequence(string shape, string cwd, RulesStore.Mode mode, bool deny, string tell)
    {
        var what = Readable(shape);
        var subject = what.Length == 0 ? "this" : $"`{what}`";
        var here = cwd.Length == 0 ? "anywhere" : "in " + Leaf(cwd);
        var prefix = mode switch
        {
            RulesStore.Mode.On => "",
            RulesStore.Mode.Watch => "Watching, so it answers nothing yet. Once you turn it on: ",
            _ => "Off, so it does nothing. Turned on, it would: ",
        };
        if (deny)
        {
            var said = DenyNote.Clean(tell) is { } t ? $" It tells the agent “{t}”." : "";
            return prefix + $"Refuses {subject} {here}, every time, without asking.{said} A refusal is never "
                   + "narrowed and never needs to be — the worst it can cost you is a prompt you have to answer "
                   + "somewhere else.";
        }
        return prefix + $"Answers {subject} {here} the moment it is asked.\n\n"
               + "It will never answer more than one command on a line, anything piped, redirected or "
               + "substituted, anything run through sudo, a shell or an interpreter handed a snippet, a "
               + "destructive git or rm, anything that reaches off this PC, anything run from outside "
               + (cwd.Length == 0 ? "that directory" : Leaf(cwd))
               + " or naming a path outside it, or anything that configures permission itself. Those always "
               + "come back to you, and no setting turns that off.";
    }

    /// How a try-out answer should be coloured.
    public enum Tone { Quiet, Refused, Caution, Yes }

    /// What this rule would do with that command — the field that answers "would this
    /// rule have taken *that*?", the one thing a paragraph cannot do. A path is judged as
    /// a path and anything else as a command, the split `DecisionLedger.Shape` makes.
    public static (string Text, Tone Tone) TryOut(string text, string shape, string cwd, bool deny)
    {
        if (shape.Length == 0) return ("Fill in what the rule matches first.", Tone.Quiet);
        var isPath = !text.Contains(' ') && (text.Contains('/') || text.Contains('\\'));
        var itsShape = isPath ? "edit:" + DecisionLedger.Folder(text) : "bash:" + DecisionLedger.Verb(text);
        // A rule keyed on an edit and a typed command are simply about different things;
        // say that rather than pretending to judge it.
        if (!(itsShape == shape || (isPath && shape.EndsWith(DecisionLedger.Folder(text), StringComparison.Ordinal))))
            return ($"This rule does not cover that — it is {Readable(itsShape)}, and the rule is {Readable(shape)}.",
                    Tone.Quiet);
        if (deny) return ("Refused, without asking.", Tone.Refused);
        if (cwd.Length == 0) return ("Comes back to you: the rule has no directory yet.", Tone.Caution);
        var reason = isPath ? RuleEngine.RefusalInPath(text, cwd) : RuleEngine.RefusalInCommand(text, cwd);
        if (reason is not null) return ($"Comes back to you — {reason}.", Tone.Caution);
        return ("Answered yes, without asking.", Tone.Yes);
    }

    /// What every save of a rule goes through, whether it came from the sheet or from the
    /// rules list's "Let it answer": the same validation the file gets, before the file
    /// gets it — a rule that would refuse the whole file on the next launch must not be
    /// written now — and the save time stamped as `Created`, which is what a watching
    /// rule's evidence is counted from. Returns the rule, or why not.
    public static (RulesStore.Rule? Rule, string? Refused) Finalised(RulesStore.Rule rule, double? now = null)
    {
        if (RulesStore.Validate(rule, 0, new HashSet<string>()) is { } why)
            return (null, why.Replace($"Rule 1 ({(rule.Id.Length == 0 ? "no id" : rule.Id)}) in ~/.agentbar/rules.json", "This rule"));
        // The file may hold one (it never answers: `RuleEngine.Refusal`), but the sheet
        // does not write a rule that would sit there never firing.
        if (rule.IsAllow && rule.Shape.StartsWith("tool:", StringComparison.Ordinal))
            return (null, "An approving rule can't answer a tool that names no file — an MCP call, a fetch: AgentBar "
                          + "can't check what it would be told. A denial can, and so can one that only watches.");
        return (rule with { Created = now ?? Session.UnixNow() }, null);
    }

    /// The rule a sheet's fields make. Written plainly, so a directory a session reported
    /// as `C:\x\repo\` saves as the rule the file check accepts instead of being refused.
    public static RulesStore.Rule FromSheet(string editingId, bool deny, string shape, string cwd, string note,
                                            string tell, RulesStore.Mode mode) =>
        new(editingId.Length == 0 ? RulesStore.NewId() : editingId, deny ? "deny" : "allow", shape.Trim(),
            cwd.Length == 0 ? "" : RulesStore.NormalisedCwd(cwd), note: note.Trim(),
            tell: deny ? DenyNote.Clean(tell) ?? "" : "", mode: mode);
}
