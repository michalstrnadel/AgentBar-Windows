using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentBar.Core.Home;
using AgentBar.Core.Journal;
using AgentBar.Core.Json;
using AgentBar.Core.Requests;
using AgentBar.Core.Rules;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Ledger;

/// What you decided about permission prompts, kept so the next prompt can say what you
/// did last time.
///
/// AgentBar sits in the permission path — the blocking hook is its own — which means it
/// is the only thing on the machine that can know this. Two things become possible once
/// the decisions are kept:
///
/// - the card can say **"allowed 23× here"** at the moment you are deciding again,
///   which is the only place that fact is worth anything;
/// - the day can say how long agents spent **blocked on you**, which nothing else
///   measures because nothing else is standing at that door.
///
/// **It never decides anything itself.** A repeat count is offered next to the *Always*
/// button that was already there; the click stays yours. One thing does answer without
/// a click — a rule the person wrote in Settings ▸ Rules — and the way that stays honest
/// is this file: every firing writes a row naming the rule, and `Firings(rule:in:)` is
/// what the rules list reads back. A rule is the person deciding in advance; this is
/// where it is shown that they did, and what came of it. See `RuleEngine`.
///
/// **What is not written here matters as much as what is.** A keystroke sent to a
/// terminal for agents with no request file never learns what the terminal did with it
/// — recording that as "you allowed" would be a claim this project does not get to make.
/// So the ledger covers the agents that speak `requests.d`. A plan approval is likewise
/// a keystroke, and likewise absent.
public sealed class DecisionLedger
{
    public static DecisionLedger Shared { get; } = new();

    public static string FileUrl => AgentBarHome.PathOf("decisions.jsonl");

    /// The same span and ceiling `history.jsonl` keeps, for the same reasons.
    public const double MaxAge = 30 * 86_400;
    public const int MaxRecords = 5_000;

    /// On by default — unlike sounds and notifications, nothing here appears on screen
    /// unprompted. It is a switch because `display` is a line of a command somebody may
    /// have typed a secret into, and anyone who would rather not keep that deserves a
    /// first-class way not to (`agentbar forget` empties it).
    public static bool Enabled
    {
        get => DecisionPrefs.Store.GetBool("rememberDecisions") ?? true;
        set => DecisionPrefs.Store.SetBool("rememberDecisions", value);
    }

    private readonly string _path;
    private readonly Func<bool> _enabled;
    private readonly LedgerSeal? _seal;
    /// Appends off the caller's thread, in order: a decision is written while the user
    /// is watching the card disappear.
    private readonly object _queue = new();
    private Task _tail = Task.CompletedTask;

    public DecisionLedger(string? path = null, Func<bool>? enabled = null, LedgerSeal? seal = null)
    {
        _path = path ?? FileUrl;
        _enabled = enabled ?? (() => Enabled);
        _seal = seal;
    }

    public string Path => _path;

    // MARK: - One decision

    public sealed record Record
    {
        public double Ts { get; set; }
        public string Agent { get; set; } = "";
        public string SessionId { get; set; } = "";
        public string Project { get; set; } = "";
        public string Cwd { get; set; } = "";
        public string Tool { get; set; } = "";
        /// The normalised key repeats are counted by — see `Shape(of:)`.
        public string Shape { get; set; } = "";
        /// The request's own one-line summary, for showing a person what a count refers
        /// to. Capped by the hook at ~60 characters before it ever gets here.
        public string Display { get; set; } = "";
        /// allow | always | deny | defer | answer | **watch**
        ///
        /// `watch` is not a verdict and nothing happened: a rule in its watching mode saw
        /// a request it matched and deliberately did not answer it. It is spelled as its
        /// own decision rather than as `allow` with a flag beside it, so that every
        /// counter that switches on the verdicts already skips it. A row that says
        /// `allow` when nothing was allowed is the kind of record this project does not
        /// write.
        public string Decision { get; set; } = "";
        /// For a `watch` row: what the rule would have answered. Empty otherwise.
        public string Would { get; set; } = "";
        /// How long the agent sat blocked before this landed.
        public double Waited { get; set; }
        /// app | cli | rule | claude | phone — which frontend answered, or that nobody
        /// did: a rule the human wrote answered for them (`rule`), or Claude Code decided
        /// the call itself before any prompt existed and the AgentBar mod saw it
        /// (`claude`, see `ClaudeDecisionIngest`).
        public string Via { get; set; } = "";
        /// The id of the rule that answered, when `Via` is "rule". This is what makes a
        /// rule auditable: the row names the decision it came from.
        public string Rule { get; set; } = "";
        /// For a `claude` row: who in Claude Code decided — `rule`, `mode`, `hook` or
        /// `auto`. Empty for every other `Via`.
        public string By { get; set; } = "";
        public string ClaudeRule { get; set; } = "";
        /// Claude Code's own sentence about it, capped at 300 characters.
        public string Reason { get; set; } = "";
        /// The tool call's id. Unique: one row per id, ever.
        public string ToolUseId { get; set; } = "";
        /// The subagent that asked, when one did.
        public string AgentType { get; set; } = "";

        /// Whether a person made this decision. `rule` and `claude` rows are the two
        /// kinds nobody was asked about, and every count that is a claim about the person
        /// leaves them out. Spelled as what it excludes, so a row written before `via`
        /// meant anything still counts as the person's, as it always did.
        public bool IsPersonal => Via != "rule" && Via != "claude";

        /// A call Claude Code's auto mode refused. Never the person's.
        public bool IsAutoRefusal => Via == "claude" && By == "auto" && Decision == "deny";

        public JsonObject Json()
        {
            var o = new JsonObject
            {
                ["v"] = 1, ["ts"] = (long)Ts, ["agent"] = Agent, ["sessionId"] = SessionId,
                ["project"] = Project, ["cwd"] = Cwd, ["tool"] = Tool, ["shape"] = Shape,
                ["display"] = Display, ["decision"] = Decision,
                ["waited"] = (long)Math.Round(Waited, MidpointRounding.AwayFromZero), ["via"] = Via,
                ["rule"] = Rule, ["would"] = Would,
            };
            // Only when there is something to say, so a row of any other kind is byte
            // for byte what it was before Claude Code's own decisions arrived.
            if (By.Length != 0) o["by"] = By;
            if (ClaudeRule.Length != 0) o["claudeRule"] = ClaudeRule;
            if (Reason.Length != 0) o["reason"] = Reason;
            if (ToolUseId.Length != 0) o["toolUseId"] = ToolUseId;
            if (AgentType.Length != 0) o["agentType"] = AgentType;
            return o;
        }

        public static Record? FromJsonLine(string line) =>
            FromJsonLine(Encoding.UTF8.GetBytes(line));

        /// Null for a line that is not a row. A string the reader cannot turn into text
        /// (half a surrogate pair) throws from inside the reader; another tool or a person
        /// can write one into this file, and one bad line must not take the rest with it.
        public static Record? FromJsonLine(byte[] line)
        {
            try { return Decode(line); }
            catch (InvalidOperationException) { return null; }
        }

        private static Record? Decode(byte[] line)
        {
            using var doc = JsonRead.Parse(line);
            if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            var o = doc.RootElement;
            if (JsonRead.AsString(JsonRead.Get(o, "shape")) is not { Length: > 0 } shape
                || JsonRead.AsString(JsonRead.Get(o, "decision")) is not { } decision)
                return null;
            // Clamped, not taken: this file is on somebody's disk, another tool can
            // append to it and a person can edit it. A wait longer than a year is not a
            // wait, and a time that is not a time reads as none (prune then drops it).
            var claimed = JsonRead.AsNSNumber(JsonRead.Get(o, "waited")) ?? 0;
            return new Record
            {
                Shape = shape,
                Decision = decision,
                Ts = Session.PlausibleTime(JsonRead.Get(o, "ts")),
                Agent = JsonRead.Str(o, "agent"),
                SessionId = JsonRead.Str(o, "sessionId"),
                Project = JsonRead.Str(o, "project"),
                Cwd = JsonRead.Str(o, "cwd"),
                Tool = JsonRead.Str(o, "tool"),
                Display = JsonRead.Str(o, "display"),
                Waited = double.IsFinite(claimed) && claimed > 0 && claimed <= 31_536_000 ? claimed : 0,
                Via = JsonRead.Str(o, "via"),
                Rule = JsonRead.Str(o, "rule"),
                Would = JsonRead.Str(o, "would"),
                By = JsonRead.Str(o, "by"),
                ClaudeRule = JsonRead.Str(o, "claudeRule"),
                Reason = JsonRead.Str(o, "reason"),
                ToolUseId = JsonRead.Str(o, "toolUseId"),
                AgentType = JsonRead.Str(o, "agentType"),
            };
        }
    }

    /// Records a decision that actually reached `answers.d`. Callers pass only what they
    /// already hold at the click; nothing here goes looking for more.
    public void RecordDecision(string decision, ApprovalRequest request, Session? session,
                       string via = "app", string rule = "", string would = "", double? now = null)
    {
        if (Row(decision, request, session, via, rule, would, now ?? Session.UnixNow()) is not { } r) return;
        var path = _path;
        var seal = _seal;
        lock (_queue) _tail = _tail.ContinueWith(_ => Append(new[] { r }, path, seal), TaskScheduler.Default);
    }

    /// A rule's answer, written down before it is given and on this thread. An answer
    /// nobody clicked may only exist with the row that names its rule (rule 3), so when
    /// the row cannot be written — a full disk, a read-only `.agentbar` — the caller
    /// gives no answer and the human decides.
    public bool RecordNow(string decision, ApprovalRequest request, Session? session,
                          string via, string rule, double? now = null)
    {
        if (Row(decision, request, session, via, rule, "", now ?? Session.UnixNow()) is not { } r) return false;
        var ok = false;
        Task t;
        var path = _path;
        var seal = _seal;
        lock (_queue) t = _tail = _tail.ContinueWith(_ => { ok = Append(new[] { r }, path, seal); }, TaskScheduler.Default);
        t.Wait();
        return ok;
    }

    public Record? Row(string decision, ApprovalRequest request, Session? session,
                       string via, string rule, string would, double now)
    {
        // The switch is about the human's own clicks. A rule's firing is written
        // whatever it says: an answer nobody clicked is only allowed to exist because it
        // leaves a row naming the rule, and a watching rule with no rows can never be
        // judged.
        if (!_enabled() && via != "rule") return null;
        return new Record
        {
            Ts = now,
            Agent = request.AgentId,
            SessionId = request.SessionId,
            Project = session?.Project ?? "",
            // The hook carries the directory; the session join is the fallback for a
            // request written by an older one.
            Cwd = request.Cwd.Length == 0 ? session?.Cwd ?? "" : request.Cwd,
            Tool = request.ToolName,
            Shape = Shape(request),
            Display = request.Display,
            Decision = decision,
            // A request whose `ts` is missing or in the future contributes no wait rather
            // than a negative one that would quietly shrink the day's total.
            Waited = request.Ts > 0 ? Math.Max(0, now - request.Ts) : 0,
            Via = via,
            Rule = rule,
            Would = would,
            AgentType = request.Subagent ?? "",
        };
    }

    public void Flush()
    {
        Task t;
        lock (_queue) t = _tail;
        t.Wait();
    }

    // MARK: - Handing the record to somebody else

    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    internal static string Iso(double ts) =>
        DateTimeOffset.FromUnixTimeSeconds((long)ts).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// The ledger whole, for an auditor's tools rather than a spreadsheet: one JSON
    /// object per line, every field the row has, oldest first, after one header line
    /// that says what this is, who wrote it and what span it covers. With `chain`, the
    /// header also names the ledger's chain head at the moment of export and how it
    /// verified, and says how to check it: the rows below are a copy, and the file they
    /// were copied from is what the seal is on.
    public static string Jsonl(IReadOnlyList<Record> rows, string generator, double? since,
                               LedgerVerify.Report? chain = null, double? now = null)
    {
        var sorted = rows.OrderBy(r => r.Ts).ToList();
        var header = new JsonObject
        {
            ["agentbarExport"] = 1, ["generator"] = generator,
            ["generated"] = Iso(now ?? Session.UnixNow()), ["rows"] = sorted.Count,
            ["since"] = since is { } s ? Iso(s) : null,
        };
        if (chain is { } c && c.Status != LedgerVerify.Status.Empty)
        {
            header["chain"] = new JsonObject
            {
                ["head"] = c.Head, ["line"] = c.HeadLine, ["state"] = c.Status.Raw(), ["summary"] = c.Summary,
                ["verify"] = "agentbar ledger verify ~/.agentbar/decisions.jsonl (exit 0 intact, "
                             + "1 broken, 2 partly unproven); its head must match this one",
            };
        }
        static string Line(JsonObject o) => RulesStore.Sorted(o)!.ToJsonString(Compact);
        return string.Join("\n", new[] { Line(header) }.Concat(sorted.Select(r => Line(r.Json())))) + "\n";
    }

    /// The rows of the last `days` days, or every row for null.
    public static double? Since(int? days, double? now = null) =>
        days is { } d ? (now ?? Session.UnixNow()) - d * 86_400.0 : null;

    public static string Csv(IReadOnlyList<Record> rows)
    {
        // `by` and `claude rule` sit before the wait, which stays last: they say who
        // inside Claude Code made one of its own decisions, and are empty on every other
        // row.
        var header = new[] { "when", "agent", "directory", "tool", "shape", "what", "decision", "would have",
                             "answered by", "rule", "by", "claude rule", "waited (s)" };
        var output = new List<string> { string.Join(",", header) };
        foreach (var r in rows.OrderBy(r => r.Ts))
        {
            output.Add(string.Join(",", new[]
            {
                Iso(r.Ts), r.Agent, r.Cwd, r.Tool, r.Shape, r.Display, r.Decision, r.Would, r.Via, r.Rule,
                r.By, r.ClaudeRule, ((long)Math.Round(r.Waited, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture),
            }.Select(Quoted)));
        }
        return string.Join("\n", output) + "\n";
    }

    /// A CSV field that survives a comma, a quote, a newline — and a leading `=`, `+`,
    /// `-` or `@`, which a spreadsheet would otherwise read as a formula. The export
    /// carries commands somebody's agent wanted to run; handing that to Excel as
    /// something to evaluate is not a thing this file is going to do.
    public static string Quoted(string field)
    {
        var f = field;
        if (f.Length > 0 && "=+-@\t\r".Contains(f[0])) f = "'" + f;
        return "\"" + f.Replace("\"", "\"\"") + "\"";
    }

    // MARK: - The shape a repeat is counted by

    /// The key two prompts are "the same prompt" under.
    ///
    /// It has to be coarse enough to repeat and specific enough to mean something: `git
    /// push` repeats, `git push origin feature/PR-4113` never does. It also has to be
    /// **free of arguments** — paths, URLs and flags are where a one-off lives, and where
    /// a secret would live if one ever got typed into a command.
    public static string Shape(ApprovalRequest request)
    {
        var command = request.Context is ApprovalContext.Bash b ? b.Command : null;
        // The macOS reader drops a string's first U+FEFF while decoding the request; the
        // shape is the one both platforms agree on (rule-matching fixture). Only the
        // shape: the refusal still sees the request as carrying it (`DroppedInvisible`).
        if (command is { Length: > 0 } && command[0] == '﻿') command = command[1..];
        return Shape(request.ToolName, command, FilePath(request));
    }

    private static readonly string[] PathKeys = { "file_path", "notebook_path", "path", "filePath" };

    /// The same key for a call Claude Code decided itself, from what the mod keeps of its
    /// input (`mods.d`): `command` for Bash, `file_path` for the file tools. Through the
    /// same core as `Shape(request)`, so a rule's shape and a Claude Code decision's
    /// shape cannot drift apart.
    public static string Shape(string tool, IReadOnlyDictionary<string, string?> input)
    {
        var command = tool == "Bash" ? (input.TryGetValue("command", out var c) ? c ?? "" : "") : null;
        string? path = null;
        foreach (var k in PathKeys)
            if (input.TryGetValue(k, out var p) && !string.IsNullOrEmpty(p)) { path = p; break; }
        return Shape(tool, command, path);
    }

    /// `Shape(tool, input)` for a JSON object input (the tool-shape fixture's), where a
    /// value that is not text is as absent as a missing one.
    public static string Shape(string tool, JsonElement input)
    {
        var map = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (input.ValueKind == JsonValueKind.Object)
            foreach (var p in input.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.String) map[p.Name] = p.Value.GetString();
        return Shape(tool, map);
    }

    /// The one place a shape is made. `command` is non-null for a shell command — even
    /// an empty one, which is `bash:` and never a tool.
    private static string Shape(string tool, string? command, string? filePath)
    {
        if (command is not null) return "bash:" + Verb(command);
        if (filePath is not null) return $"{tool.ToLowerInvariant()}:{Folder(filePath)}";
        return "tool:" + tool;
    }

    /// The first two words that matter. `git`, `npm` and friends are multiplexers —
    /// their verb is the second word, and collapsing `git push` into `git` would count a
    /// commit and a force-push as the same decision.
    public static readonly IReadOnlySet<string> Multiplexers = new HashSet<string>(StringComparer.Ordinal)
    {
        "git", "gh", "npm", "pnpm", "yarn", "bun", "cargo", "go", "docker", "kubectl",
        "brew", "make", "swift", "dotnet", "pip", "pip3", "uv", "poetry", "rails",
        "terraform", "aws", "gcloud", "systemctl", "apt", "apt-get", "flutter",
    };

    private static readonly char[] Joiners = { '|', ';', '&', '\r', '\n' };
    private static readonly char[] Blanks = { ' ', '\t' };

    public static string Verb(string command)
    {
        // Only the first command of a pipeline or a chain: what follows is consequence,
        // and `cmd && rm -rf /` must never be counted as `cmd`. `\r` splits too, as it
        // does in the CLI's `decisionVerb` — the two must cut the same head.
        var pieces = command.Split(Joiners, StringSplitOptions.RemoveEmptyEntries);
        var head = pieces.Length > 0 ? pieces[0] : command;
        var words = head.Split(Blanks, StringSplitOptions.RemoveEmptyEntries).ToList();
        // Leading environment assignments and `sudo` are how the same command arrives
        // wearing a different hat.
        while (words.Count > 0 && (words[0] is "sudo" or "command" or "env"
                                   || (words[0].Contains('=') && !words[0].StartsWith('-'))))
            words.RemoveAt(0);
        if (words.Count == 0) return "";
        var name = LastPathComponent(words[0]);
        if (!Multiplexers.Contains(name)) return name;
        // The subcommand, if there is one that isn't a flag. `git -C <dir>` is the one
        // option whose value is a word of its own: it says where git runs, not what it
        // does, so `git -C sub status` is `git status` and never `git sub`.
        for (var i = 1; i < words.Count; i++)
        {
            var word = words[i];
            if (name == "git" && word == "-C") { i++; continue; }
            if (word.StartsWith('-')) continue;
            return $"{name} {word}";
        }
        return name;
    }

    /// NSString's `lastPathComponent` for `/`: trailing slashes off, the root stays `/`.
    public static string LastPathComponent(string path)
    {
        if (path.Length == 0) return "";
        var trimmed = path.TrimEnd('/');
        if (trimmed.Length == 0) return "/";
        var i = trimmed.LastIndexOf('/');
        return i < 0 ? trimmed : trimmed[(i + 1)..];
    }

    /// The file this request names: the hook's own field when it wrote one, else read
    /// out of the tool input. The field is what keeps a large edit's shape the same as a
    /// small one's — the input is cut at 4 KB, and a cut is not JSON.
    public static string? FilePath(ApprovalRequest request) =>
        request.FilePath.Length == 0 ? FilePath(request.ToolInputPretty) : request.FilePath;

    /// Tool inputs are JSON, capped at 4 KB by the hook. Edits and writes name a file in
    /// there; nothing else needs to be understood.
    public static string? FilePath(string toolInputPretty)
    {
        using var doc = JsonRead.Parse(Encoding.UTF8.GetBytes(toolInputPretty));
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object) return null;
        foreach (var key in PathKeys)
            if (JsonRead.AsString(JsonRead.Get(doc.RootElement, key)) is { Length: > 0 } p) return p;
        return null;
    }

    /// `Sources/AgentBar/Weight.swift` → `AgentBar/*.swift`. A directory and an
    /// extension repeat across a session's worth of edits; a file name does not, and a
    /// full path is both a one-off and somebody's home directory. Both separators count:
    /// `C:\work\src\a.cs` is `src/*.cs`, the same shape as `/work/src/a.cs`.
    public static string Folder(string path)
    {
        var parts = path.Split('/', '\\').Where(p => p.Length > 0).ToList();
        var file = parts.Count > 0 ? parts[^1] : "";
        var dot = file.LastIndexOf('.');
        var ext = dot > 0 && dot < file.Length - 1 ? file[(dot + 1)..] : "";
        // The last component is the file itself; the one before it is the local
        // neighbourhood, which is what repeats.
        var dir = parts.Count >= 2 ? parts[^2] : "";
        var suffix = ext.Length == 0 ? "*" : "*." + ext;
        return dir.Length == 0 ? suffix : $"{dir}/{suffix}";
    }

    // MARK: - What it adds up to

    public sealed record Summary
    {
        public int Allowed { get; set; }
        public int Denied { get; set; }
        public double LastAt { get; set; }
        public int Total => Allowed + Denied;
        public bool IsEmpty => Total == 0;
    }

    /// How this exact shape was decided before, **in this repo**. A command that is
    /// routine in one checkout can be the opposite in another, so the count is scoped by
    /// working directory and says "here" when it is shown. With no directory to scope by,
    /// everything counts. Rows a rule wrote are **not** counted here — "Allowed 23× here"
    /// is a claim about the person — and neither are Claude Code's own decisions.
    public static Summary SummaryOf(string shape, string cwd, IEnumerable<Record> records)
    {
        var output = new Summary();
        foreach (var r in records)
        {
            if (r.Shape != shape || !r.IsPersonal || (cwd.Length != 0 && r.Cwd != cwd)) continue;
            switch (r.Decision)
            {
                case "allow" or "always": output.Allowed++; break;
                case "deny": output.Denied++; break;
                default: continue;          // defer and answer are not verdicts
            }
            output.LastAt = Math.Max(output.LastAt, r.Ts);
        }
        return output;
    }

    /// "Allowed 23× here · last Tue". Null below two, because "allowed 1× here" is the
    /// thing you just did and tells you nothing.
    public static string? Hint(Summary s, double? now = null)
    {
        if (s.Total < 2) return null;
        var parts = new List<string>();
        if (s.Allowed > 0) parts.Add($"Allowed {s.Allowed}×");
        if (s.Denied > 0) parts.Add($"denied {s.Denied}×");
        var text = string.Join(", ", parts) + " here";
        if (s.LastAt > 0) text += " · last " + Ago(s.LastAt, now);
        return text;
    }

    private static readonly CultureInfo EnUs = CultureInfo.GetCultureInfo("en-US");

    /// A weekday inside the week, a date beyond it. "last Tue" is a memory; "last 14
    /// days ago" is arithmetic. In the local zone, unless one is given.
    public static string Ago(double ts, double? now = null, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var n = now ?? Session.UnixNow();
        var d = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds((long)(ts * 1000)), zone);
        var nd = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds((long)(n * 1000)), zone);
        var days = (n - ts) / 86_400;
        if (days < 1 && d.Date == nd.Date) return "today";
        return d.ToString(days < 6 ? "ddd" : "d MMM", EnUs);
    }

    /// Enough repeats, never refused, and a rule Claude Code itself suggested: the
    /// *Always* button is worth pointing at. It is still a button somebody has to press
    /// — a count is not consent.
    public const int PromoteAfter = 5;

    public static bool ShouldPromoteAlways(Summary s, bool hasRule) =>
        hasRule && s.Denied == 0 && s.Allowed >= PromoteAfter;

    /// Whether a rule is worth offering for this prompt, and which way it would go.
    ///
    /// Note what is NOT a condition: a `ruleSuggestion`. A rule of ours is written from
    /// what the person repeatedly did, and it must never originate in anything the agent
    /// produced — do not trust content made by the thing you are guarding.
    ///
    /// Only when the answer has been the same every single time. A prompt someone has
    /// allowed nine times and refused once is exactly the prompt that still deserves to
    /// be asked.
    public static string? ShouldOfferRule(Summary s)
    {
        if (s.Denied == 0 && s.Allowed >= PromoteAfter) return "allow";
        if (s.Allowed == 0 && s.Denied >= PromoteAfter) return "deny";
        return null;
    }

    /// `ShouldOfferRule`, minus the approvals that could never answer: one with no
    /// directory to name, or one for a tool that names nothing `RuleEngine.Refusal` can
    /// check (an MCP call, a fetch).
    public static string? RuleOffer(Summary s, string shape, string cwd)
    {
        if (ShouldOfferRule(s) is not { } way) return null;
        if (way == "allow" && (cwd.Length == 0 || shape.StartsWith("tool:", StringComparison.Ordinal))) return null;
        return way;
    }

    /// What one rule has actually done. The rules file holds the intent and never a
    /// counter; this is where "fired 12× · last today" comes from.
    public static Summary Firings(string ruleId, IEnumerable<Record> records)
    {
        var output = new Summary();
        foreach (var r in records)
        {
            if (r.Rule != ruleId || r.Via != "rule") continue;
            switch (r.Decision)
            {
                case "allow": output.Allowed++; break;
                case "deny": output.Denied++; break;
                default: continue;          // `watch` is not something it did
            }
            output.LastAt = Math.Max(output.LastAt, r.Ts);
        }
        return output;
    }

    /// What a watching rule **would** have done. The whole point of the mode.
    public static Summary WouldHave(string ruleId, IEnumerable<Record> records)
    {
        var output = new Summary();
        foreach (var r in records)
        {
            if (r.Rule != ruleId || r.Decision != "watch") continue;
            switch (r.Would)
            {
                case "allow": output.Allowed++; break;
                case "deny": output.Denied++; break;
                default: continue;
            }
            output.LastAt = Math.Max(output.LastAt, r.Ts);
        }
        return output;
    }

    // MARK: - Whether you agreed with it

    /// What a watching rule's evidence actually says: not how often it matched, but
    /// whether **you**, answering the same prompt, did what it would have done.
    public sealed record Agreement
    {
        /// You answered the prompt the way the rule would have.
        public int Agreed { get; set; }
        /// You answered it the other way.
        public int Disagreed { get; set; }
        /// Nothing in the ledger says what you did: answered at the terminal, by a
        /// keystroke, or left to time out. Counted apart and never as agreement — an
        /// absence is not a yes.
        public int Unwitnessed { get; set; }
        /// Distinct local calendar days the agreements fall on.
        public int Days { get; set; }
        public double FirstAt { get; set; }
        public double LastAt { get; set; }
        /// How long agents waited on the answers you gave that the rule would have given
        /// too — the time it would have saved. Only agreements.
        public double AgreedWaited { get; set; }
        /// Your row, the most recent time you went the other way.
        public Record? LastDisagreement { get; set; }

        public int Witnessed => Agreed + Disagreed;
        public int Total => Witnessed + Unwitnessed;
    }

    /// How long after a watch row the human's answer to the same prompt may land. The
    /// hook waits 600 s by default and then hands the prompt back to the terminal, after
    /// which there is no card left to answer in AgentBar.
    public const double AgreementWindow = 15 * 60;

    /// Pairs each `watch` row of one rule with the human's answer to the same prompt:
    /// the first unclaimed row a person wrote with a verdict (`allow`, `always`, `deny`),
    /// in the same session, for the same tool and shape, no earlier than the watch row
    /// and within `AgreementWindow` of it. `always` is an allow. A session id that is
    /// empty proves nothing and is never matched. Each human row witnesses at most one
    /// watch row, taken in time order. `since` drops watch rows older than it — the
    /// rule's last save.
    public static Agreement AgreementOf(string ruleId, IReadOnlyList<Record> records, double since = 0,
                                       TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var output = new Agreement();
        var watches = records.Select((r, i) => (r, i))
            .Where(x => x.r.Rule == ruleId && x.r.Decision == "watch" && x.r.Ts >= since)
            .OrderBy(x => x.r.Ts).ThenBy(x => x.i).ToList();
        var answers = records.Select((r, i) => (r, i))
            .Where(x => x.r.IsPersonal && x.r.SessionId.Length != 0 && x.r.Decision is "allow" or "always" or "deny")
            .OrderBy(x => x.r.Ts).ThenBy(x => x.i).ToList();
        var claimed = new HashSet<int>();
        var days = new HashSet<DateTime>();
        foreach (var (w, _) in watches)
        {
            output.FirstAt = output.FirstAt == 0 ? w.Ts : Math.Min(output.FirstAt, w.Ts);
            output.LastAt = Math.Max(output.LastAt, w.Ts);
            (Record r, int i)? match = null;
            if (w.SessionId.Length != 0)
            {
                foreach (var c in answers)
                {
                    var a = c.r;
                    if (!claimed.Contains(c.i) && a.SessionId == w.SessionId && a.Shape == w.Shape && a.Tool == w.Tool
                        && a.Ts >= w.Ts && a.Ts - w.Ts <= AgreementWindow)
                    {
                        match = c;
                        break;
                    }
                }
            }
            if (match is not { } found)
            {
                output.Unwitnessed++;
                continue;
            }
            claimed.Add(found.i);
            var did = found.r.Decision == "deny" ? "deny" : "allow";
            if (did == w.Would)
            {
                output.Agreed++;
                output.AgreedWaited += found.r.Waited;
                days.Add(TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds((long)(w.Ts * 1000)), zone).Date);
            }
            else
            {
                output.Disagreed++;
                if (found.r.Ts >= (output.LastDisagreement?.Ts ?? 0)) output.LastDisagreement = found.r;
            }
        }
        output.Days = days.Count;
        return output;
    }

    /// Enough agreement to offer the "Let it answer" button. Ten, because a rule that
    /// has matched a handful of times has not yet met the prompt it gets wrong; three
    /// days, because one long afternoon in one task is one context. A single
    /// disagreement blocks it outright. The button is an offer — switching is still a
    /// click, and nothing here switches anything.
    public const int LetItAnswerAfterAgreements = 10;
    public const int LetItAnswerAcrossDays = 3;

    public static bool CanLetItAnswer(Agreement a) =>
        a.Disagreed == 0 && a.Agreed >= LetItAnswerAfterAgreements && a.Days >= LetItAnswerAcrossDays;

    /// "you did the same 13×, the other way 1×". Null when you have answered none of its
    /// prompts here and they are too few to say so.
    public static string? AgreementClause(Agreement a)
    {
        var parts = new List<string>();
        if (a.Agreed > 0) parts.Add($"you did the same {a.Agreed}×");
        if (a.Disagreed > 0) parts.Add(a.Agreed > 0 ? $"the other way {a.Disagreed}×" : $"you went the other way {a.Disagreed}×");
        // Mentioned only when it is most of the story.
        if (a.Unwitnessed > a.Witnessed)
            parts.Add(a.Witnessed == 0 ? "none answered here yet" : $"{a.Unwitnessed}× not answered here");
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    /// "Allowed 12× · last today" for a rule's row. Unlike `Hint`, one firing is worth
    /// saying: it is the first proof the rule does what it says.
    public static string FiringLine(Summary s, bool wouldHave = false, double? now = null)
    {
        if (s.IsEmpty) return wouldHave ? "Nothing has matched it yet" : "Never fired yet";
        var parts = new List<string>();
        if (s.Allowed > 0) parts.Add($"{(wouldHave ? "Would have allowed" : "Allowed")} {s.Allowed}×");
        if (s.Denied > 0) parts.Add($"{(wouldHave ? "would have denied" : "Denied")} {s.Denied}×");
        var text = string.Join(", ", parts);
        if (s.LastAt > 0) text += " · last " + Ago(s.LastAt, now);
        return text;
    }

    /// How many decisions in a span were made by a rule rather than by a person.
    public static int ByRules(IEnumerable<Record> records, double since, double until) =>
        records.Count(r => r.Ts >= since && r.Ts <= until && r.Via == "rule" && r.Decision != "watch");

    /// What auto mode refused over a span: how many, and the shape it refused most with
    /// its count. Counted beside your answers and your rules' and never inside either.
    public sealed record AutoRefusals
    {
        public int Count { get; set; }
        public string Top { get; set; } = "";
        public int TopCount { get; set; }

        /// "auto mode refused 14 (curl 12×)", or "" when it refused nothing.
        public string Phrase
        {
            get
            {
                if (Count <= 0) return "";
                var most = TopCount > 1 && Top.Length != 0 ? $" ({RuleText.Readable(Top)} {TopCount}×)" : "";
                return $"auto mode refused {Count}" + most;
            }
        }
    }

    public static AutoRefusals AutoRefusalsIn(IEnumerable<Record> records, double since, double until)
    {
        var output = new AutoRefusals();
        var shapes = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var r in records)
        {
            if (r.Ts < since || r.Ts > until || !r.IsAutoRefusal) continue;
            output.Count++;
            if (r.Shape.Length != 0) shapes[r.Shape] = shapes.GetValueOrDefault(r.Shape) + 1;
        }
        // Most first; between equals, the alphabetically first shape.
        if (shapes.Count > 0)
        {
            var best = shapes.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).First();
            output.Top = best.Key;
            output.TopCount = best.Value;
        }
        return output;
    }

    /// How long agents sat blocked on the human over a span. A rule answers in
    /// milliseconds and nobody was asked, and Claude Code's own decisions likewise: only
    /// the person's rows count.
    public static (int Answered, double Waited) Waiting(IEnumerable<Record> records, double since, double until)
    {
        var answered = 0;
        var waited = 0.0;
        foreach (var r in records)
        {
            if (r.Ts < since || r.Ts > until || !r.IsPersonal) continue;
            answered++;
            waited += r.Waited;
        }
        return (answered, waited);
    }

    // MARK: - Reading and writing the file

    /// Every line that still parses, oldest first. Nothing collapses here: two decisions
    /// about the same command are two decisions, and counting them is the entire point.
    public static List<Record> Read(string? path = null)
    {
        byte[] data;
        try { data = File.ReadAllBytes(path ?? FileUrl); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new List<Record>(); }
        return LedgerSeal.Lines(data).Select(l => Record.FromJsonLine(l.Bytes)).OfType<Record>().ToList();
    }

    /// `Read()` memoised on `(mtime, size)`: an approval card is rebuilt about once a
    /// second while a request is open.
    public static IReadOnlyList<Record> Cached(string? path = null)
    {
        path ??= FileUrl;
        var stamp = RulesStore.Stamp(path);
        lock (CacheLock)
            if (_cache is { } c && c.Path == path && c.Stamp == stamp) return c.Records;
        // Parsed outside the lock: a card on the UI thread must not wait behind the
        // ingest reading the same month of rows.
        var records = Read(path);
        lock (CacheLock) _cache = (path, stamp, records);
        return records;
    }

    private static readonly object CacheLock = new();
    private static (string Path, (long, long) Stamp, List<Record> Records)? _cache;

    /// Held by every append and by prune. Prune reads the file and replaces it; an
    /// append that landed between the two went to the file being replaced and was gone —
    /// a rule's row included, which is the row rule 3 promises always exists. The
    /// in-process half of `JournalLock`, which adds the CLI's half.
    public static readonly object FileLock = new();

    /// Raised (on a background thread) after rows were appended, by anyone — a click, a
    /// rule, or Claude Code's own decisions arriving from `mods.d`. A view showing counts
    /// from the ledger listens here instead of waiting to be shown again.
    public static event Action? DidAppend;

    /// True only when every byte reached the file.
    ///
    /// Each row goes in linked to the one before it and, when the key is at hand, sealed
    /// (`LedgerSeal`). The seal is made from what is already in memory and never waits on
    /// the key store: whether a row is written, and what it says, is decided before the
    /// chain is ever consulted.
    public static bool Append(IReadOnlyList<Record> records, string? path = null, LedgerSeal? seal = null,
                              double? now = null)
    {
        path ??= FileUrl;
        seal ??= LedgerSeal.Shared;
        var t = now ?? Session.UnixNow();
        var rows = records.Select(r => r.Json()).ToList();
        if (rows.Count == 0) return false;
        try { System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        // Append-only, like the history: the app and a CLI on a shared home must not be
        // able to truncate each other. Under the journal lock, so no prune sits between
        // its read and its rename. A lock still busy past its wait does not stop the
        // row; the row goes in unguarded, as it used to.
        var ok = JournalLock.Around(path, FileLock, _ =>
        {
            var prepared = seal.Chain(rows, path, t);
            var data = prepared.Data.ToArray();
            if (data.Length == 0) return false;
            try
            {
                using var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                fs.Write(data, 0, data.Length);
                fs.Flush(true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException
                                          or ArgumentException)
            {
                Trace.WriteLine($"AgentBar: decisions.jsonl could not be written: {e.Message}");
                seal.ForgetTail(path);
                return false;
            }
            seal.DidWrite(prepared, path, t);
            return true;
        });
        if (!ok) return false;
        DidAppend?.Invoke();
        return true;
    }

    /// Claude Code's own decisions have a ceiling of their own. A busy day can write
    /// hundreds of them, and under one shared ceiling they would push the person's own
    /// record out — the half this file exists for.
    public const int MaxClaudeRecords = 5_000;

    public static void Prune(string? path = null, double? now = null, LedgerSeal? seal = null)
    {
        path ??= FileUrl;
        seal ??= LedgerSeal.Shared;
        var t = now ?? Session.UnixNow();
        // Read from the key store before the lock, never under it: an append on the
        // approval path may be waiting for that lock.
        var head = seal.Head(path);
        JournalLock.Around(path, FileLock, outcome =>
        {
            // Busy past the wait: the CLI is pruning, or was stopped holding the lock.
            // Either way this pass is not ours; the next is six hours away.
            if (outcome == JournalLock.Outcome.Busy) return;
            PruneLocked(path, t, seal, head);
        });
    }

    private static void PruneLocked(string path, double now, LedgerSeal seal, LedgerSeal.HeadMark? head)
    {
        byte[] data;
        try { data = File.ReadAllBytes(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        var lines = LedgerSeal.Lines(data);
        // A line this version cannot read — a row from a newer AgentBar, a hand edit gone
        // wrong — is not this version's to delete. It stays, word for word, and only rows
        // that were understood are aged out. A checkpoint is the chain's own
        // bookkeeping: the one written below takes its place.
        var parsed = lines.Select(l => (Line: l, Record: Record.FromJsonLine(l.Bytes))).ToList();
        var unread = parsed.Where(p => p.Record is null && !LedgerSeal.IsCheckpoint(p.Line.Bytes)).Select(p => p.Line.Bytes).ToList();
        var all = parsed.Where(p => p.Record is not null).Select(p => (Line: p.Line.Number, Record: p.Record!)).ToList();
        var fresh = all.Select((e, i) => (e, i)).Where(x => now - x.e.Record.Ts <= MaxAge).ToList();
        var own = fresh.Where(x => x.e.Record.Via != "claude").ToList();
        var claude = fresh.Where(x => x.e.Record.Via == "claude").ToList();
        if (own.Count > MaxRecords) own = own.Skip(own.Count - MaxRecords).ToList();
        if (claude.Count > MaxClaudeRecords) claude = claude.Skip(claude.Count - MaxClaudeRecords).ToList();
        // Back in file order: the two ceilings choose what stays, not where it sits.
        var kept = own.Concat(claude).OrderBy(x => x.i).Select(x => x.e).ToList();
        if (kept.Count == all.Count) return;
        // Linked again from a checkpoint that names what went and how the record stood
        // before it did (`LedgerSeal.Pruned`), so a pruned file still verifies.
        var output = seal.Pruned(data, unread, kept.Select(k => (k.Record.Json(), k.Line)).ToList(),
                                 all.Count - kept.Count, head, path, now);
        try
        {
            var tmp = path + $".{Environment.ProcessId}.prune.tmp";
            File.WriteAllBytes(tmp, output.Data.ToArray());
            File.Move(tmp, path, overwrite: true);
            seal.DidWrite(output, path, now);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            seal.ForgetTail(path);
            Trace.WriteLine($"AgentBar: decisions.jsonl was not pruned: {e.Message}");
        }
    }
}
