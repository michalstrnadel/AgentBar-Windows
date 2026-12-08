using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentBar.Core.Agents;
using AgentBar.Core.Json;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Requests;

/// What's being approved, in enough detail to render inline without the terminal.
public abstract record ApprovalContext
{
    /// The full command.
    public sealed record Bash(string Command) : ApprovalContext;

    /// Edit/MultiEdit: the first edit, how many more, the next few of them, and whether
    /// any replaces every occurrence rather than one.
    public sealed record Diff(string Old, string New, int More, IReadOnlyList<Edit> Rest, bool All) : ApprovalContext
    {
        public Diff(string old, string @new, int more) : this(old, @new, more, Array.Empty<Edit>(), false) { }
    }

    /// Write: a preview of the content, and what it does to the file it names.
    public sealed record Write(string Preview, WriteTarget? Target = null) : ApprovalContext;

    /// AskUserQuestion — answerable in place.
    public sealed record Question(IReadOnlyList<QuestionItem> Questions) : ApprovalContext;

    /// ExitPlanMode — the plan markdown.
    public sealed record Plan(string Text) : ApprovalContext;

    public sealed record Edit(string Old, string New);

    /// What a Write does to the file it names: makes it, or replaces how much.
    public sealed record WriteTarget(bool? Exists, int? OldLines, int Lines)
    {
        /// "new file · 42 lines", "replaces 120 lines with 42".
        public string Text
        {
            get
            {
                var n = $"{Lines} line{(Lines == 1 ? "" : "s")}";
                return Exists switch
                {
                    false => $"new file · {n}",
                    true when OldLines is { } old => $"replaces {old} line{(old == 1 ? "" : "s")} with {Lines}",
                    true => $"overwrites the file · {n}",
                    null => n,
                };
            }
        }
    }

    /// One AskUserQuestion entry, options included, so a frontend can offer the same
    /// choices the terminal wizard does.
    public sealed record QuestionItem(string Question, string Header, IReadOnlyList<Option> Options, bool MultiSelect);

    public sealed record Option(string Label, string Description);
}

/// One pending permission request, decoded from `.agentbar/requests.d/*.json` (written
/// by the blocking permission hook while it waits for the user's answer).
public sealed record ApprovalRequest
{
    /// Shared key: the answer file must use the same name.
    public required string FileName { get; init; }
    public string SessionId { get; init; } = "";
    public string AgentId { get; init; } = "claude";
    /// `agent_name`, cleaned as `Session.DisplayName` cleans it; "" when absent.
    public string AgentName { get; init; } = "";
    public string ToolName { get; init; } = "";
    /// One line, e.g. "Bash: git push origin main".
    public string Display { get; init; } = "";
    /// Full tool input for the tooltip.
    public string ToolInputPretty { get; init; } = "";
    /// The directory the session is working in, straight from the hook. Empty for a
    /// request written before 1.28.0 (or by a host that sends none) — readers fall back
    /// to joining through `state.d` on `SessionId`, which is what every reader had to do
    /// before this field existed.
    public string Cwd { get; init; } = "";
    /// The file an edit or write names, straight from the hook. Empty for anything that
    /// names none and for an older hook; readers then parse it out of
    /// `ToolInputPretty`, which only works while that is under its 4 KB cap.
    public string FilePath { get; init; } = "";
    /// Claude-supplied; passed back verbatim on Always allow. Null when Claude offered
    /// no rule — and then no *Always* may be offered (docs/protocol.md).
    public JsonObject? RuleSuggestion { get; init; }
    /// Structured detail for the inline mini-diff / command.
    public ApprovalContext? Context { get; init; }
    /// What the agent says it is doing and why, in its own words — Claude Code's Bash
    /// `description` ("Run the test suite"). Empty when the agent sent none; never made
    /// up here, because a sentence AgentBar wrote would read as the agent's and could be
    /// wrong about the command under it.
    public string Intent { get; init; } = "";
    /// Which subagent asked, when one did (`agent_type`, e.g. "code-reviewer", and its
    /// id). Empty for the session's own thread.
    public string AgentType { get; init; } = "";
    public string SubagentId { get; init; } = "";
    /// The waiting hook's parent (the agent process).
    public int Pid { get; init; }
    /// The waiting hook itself; primary liveness handle.
    public int HookPid { get; init; }
    public double Ts { get; init; }
    /// A string in the file began with U+FEFF, which macOS's JSONSerialization silently
    /// drops from the front of every string it decodes — so the command a reader holds
    /// may not be, byte for byte, the one that will run: `﻿git status` reads as
    /// `git status` there and runs a program called `﻿git`. A rule may not approve
    /// anything from such a file (`RuleEngine.refusal`). (System.Text.Json keeps the
    /// character, but the flag is kept so both frontends refuse the same files.)
    public bool DroppedInvisible { get; init; }

    /// "code-reviewer" when a subagent asked; null for the session's own thread. A
    /// session started with `--agent` sends a type with no id, and that is the session
    /// itself, not a subagent of it.
    public string? Subagent => SubagentId.Length == 0 ? null : AgentType.Length == 0 ? "subagent" : AgentType;

    /// Whose request this is, for card titles and banners.
    public Agent Agent => Agent.ById(AgentId, AgentName);

    /// The decoded questions when this request is an answerable AskUserQuestion.
    public IReadOnlyList<ApprovalContext.QuestionItem>? Questions => (Context as ApprovalContext.Question)?.Questions;

    /// A plan review has its own answer semantics (a hook allow can't approve it), so
    /// the check keys on the tool — a plan whose text failed to decode must not degrade
    /// into a generic Allow/Deny card that lies about Allow.
    public bool IsPlanRequest => ToolName == "ExitPlanMode";

    /// The plan markdown when this request is an ExitPlanMode review.
    public string? PlanText => (Context as ApprovalContext.Plan)?.Text;

    /// Which request this file currently holds. File names repeat across the tools of
    /// one turn, and `Ts` has one-second resolution, so the waiting hook's pid is what
    /// actually separates two of them.
    public string Identity => $"{Ts.ToString("R", CultureInfo.InvariantCulture)}:{HookPid}";

    /// The request in `path`, or null when it cannot be read or is not a JSON object.
    public static ApprovalRequest? FromFile(string path)
    {
        byte[] data;
        try { data = JsonRead.ReadShared(path); }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        return FromBytes(Path.GetFileName(path), data);
    }

    /// Null for a file that is not a request. A string the reader cannot turn into text
    /// (half a surrogate pair, `"\ud800"`) throws from deep inside the reader; any hook,
    /// tool or person can write one into this folder, and one bad file must not take the
    /// whole poll — and every other waiting request — down with it.
    public static ApprovalRequest? FromBytes(string fileName, byte[] data)
    {
        try { return Decode(fileName, data); }
        catch (InvalidOperationException) { return null; }
        catch (FormatException) { return null; }
        catch (ArgumentException) { return null; }
    }

    private static ApprovalRequest? Decode(string fileName, byte[] data)
    {
        using var doc = JsonRead.Parse(data);
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object) return null;
        var o = doc.RootElement;
        var context = JsonRead.Get(o, "context") is { ValueKind: JsonValueKind.Object } c ? c : (JsonElement?)null;
        JsonObject? rule = null;
        if (JsonRead.Get(o, "ruleSuggestion") is { ValueKind: JsonValueKind.Object } r)
            rule = JsonNode.Parse(r.GetRawText()) as JsonObject;
        return new ApprovalRequest
        {
            FileName = fileName,
            SessionId = JsonRead.Str(o, "sessionId"),
            AgentId = JsonRead.Str(o, "agent", "claude"),
            AgentName = Session.DisplayName(JsonRead.Get(o, "agent_name")),
            ToolName = JsonRead.Str(o, "toolName"),
            Display = JsonRead.AsString(JsonRead.Get(o, "display")) ?? JsonRead.Str(o, "toolName", "request"),
            ToolInputPretty = JsonRead.Str(o, "toolInputPretty"),
            Cwd = JsonRead.Str(o, "cwd"),
            FilePath = JsonRead.Str(o, "filePath"),
            RuleSuggestion = rule,
            Context = DecodeContext(context),
            Intent = OneLine(context is { } ci ? JsonRead.Str(ci, "description") : ""),
            AgentType = OneLine(JsonRead.Str(o, "agentType")),
            SubagentId = JsonRead.Str(o, "agentId"),
            // Same guard as Session.Pid: a malformed pid degrades to 0 (no liveness
            // handle, expiry prune applies), never throws on an overflow.
            Pid = Pid32(JsonRead.Get(o, "pid")),
            HookPid = Pid32(JsonRead.Get(o, "hookPid")),
            Ts = JsonRead.AsNSNumber(JsonRead.Get(o, "ts")) ?? 0,
            // Only a string's FIRST character is dropped (it is read as a byte-order
            // mark); one anywhere else is kept and seen. Raw, or as an escape in any
            // case; an escaped quote followed by one reads as one too, which costs a
            // prompt.
            DroppedInvisible = data.AsSpan().IndexOf(new byte[] { 0x22, 0xEF, 0xBB, 0xBF }) >= 0
                || Encoding.UTF8.GetString(data).Contains("\"\\ufeff", StringComparison.OrdinalIgnoreCase),
        };
    }

    private static int Pid32(JsonElement? e) =>
        JsonRead.AsInt(e) is { } p && p is >= 0 and <= int.MaxValue ? (int)p : 0;

    /// Line breaks and runs of blanks folded to single spaces, ends trimmed: the intent
    /// is drawn on one line, and a line break inside it would push the command it
    /// describes off the card.
    public static string OneLine(string s) =>
        string.Join(" ", s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static ApprovalContext? DecodeContext(JsonElement? any)
    {
        if (any is not { } c || JsonRead.AsString(JsonRead.Get(c, "kind")) is not { } kind) return null;
        switch (kind)
        {
            case "bash":
                return new ApprovalContext.Bash(JsonRead.Str(c, "command"));
            case "diff":
                var rest = (JsonRead.ObjectArray(JsonRead.Get(c, "rest")) ?? new List<JsonElement>()).Take(4)
                    .Select(e => new ApprovalContext.Edit(JsonRead.Str(e, "old"), JsonRead.Str(e, "new"))).ToList();
                return new ApprovalContext.Diff(JsonRead.Str(c, "old"), JsonRead.Str(c, "new"),
                    (int)Math.Clamp(JsonRead.AsInt(JsonRead.Get(c, "more")) ?? 0, int.MinValue, int.MaxValue),
                    rest, JsonRead.AsBool(JsonRead.Get(c, "all")) ?? false);
            case "write":
                ApprovalContext.WriteTarget? target = null;
                if (JsonRead.NSNumberIntValue(JsonRead.Get(c, "lines")) is { } lines)
                {
                    int? oldLines = JsonRead.NSNumberIntValue(JsonRead.Get(c, "oldLines")) is { } ol
                        ? (int)Math.Clamp(ol, 0, int.MaxValue) : null;
                    target = new ApprovalContext.WriteTarget(JsonRead.AsBool(JsonRead.Get(c, "exists")), oldLines,
                        (int)Math.Clamp(lines, 0, int.MaxValue));
                }
                return new ApprovalContext.Write(JsonRead.Str(c, "preview"), target);
            case "question":
                var qs = (JsonRead.ObjectArray(JsonRead.Get(c, "questions")) ?? new List<JsonElement>())
                    .Select(q => new ApprovalContext.QuestionItem(
                        JsonRead.Str(q, "question"),
                        JsonRead.Str(q, "header"),
                        (JsonRead.ObjectArray(JsonRead.Get(q, "options")) ?? new List<JsonElement>())
                            .Select(op => new ApprovalContext.Option(JsonRead.Str(op, "label"), JsonRead.Str(op, "description")))
                            .Where(op => op.Label.Length > 0).ToList(),
                        JsonRead.AsBool(JsonRead.Get(q, "multiSelect")) ?? false))
                    .Where(q => q.Question.Length > 0 && q.Options.Count > 0).ToList();
                return qs.Count == 0 ? null : new ApprovalContext.Question(qs);
            case "plan":
                var text = JsonRead.Str(c, "plan");
                return text.Length == 0 ? null : new ApprovalContext.Plan(text);
            default:
                return null;
        }
    }

    /// Text of the rule "Always allow" would persist — shown in the menu item. Claude
    /// Code suggestions come as {type:"addRules", rules:[{toolName, ruleContent}]};
    /// render those as "Bash(git push:*)" instead of raw JSON.
    public string? RuleDescription
    {
        get
        {
            if (RuleSuggestion is not { } r) return null;
            if (r["rule"] is JsonValue rv && rv.TryGetValue(out string? s)) return s;
            if (r["rules"] is JsonArray rules)
            {
                var parts = new List<string>();
                var allObjects = true;
                foreach (var item in rules)
                {
                    if (item is not JsonObject rule) { allObjects = false; break; }
                    if (rule["ruleContent"] is not JsonValue cv || !cv.TryGetValue(out string? content)) continue;
                    var tool = rule["toolName"] is JsonValue tv && tv.TryGetValue(out string? t) ? t : "";
                    parts.Add(tool.Length == 0 ? content : $"{tool}({content})");
                }
                if (allObjects && parts.Count > 0) return string.Join(", ", parts);
            }
            return r.ToJsonString();
        }
    }

    /// `RuleDescription` cut to menu-title length; the full text belongs in a tooltip.
    public string? RuleMenuTitle =>
        RuleDescription is { } d ? (Text.Chars.Count(d) > 48 ? Text.Chars.Prefix(d, 47) + "…" : d) : null;
}
