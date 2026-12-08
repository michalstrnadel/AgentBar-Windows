using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentBar.Core.Wiring;

/// Which events AgentBar wires into each agent's config, and which of its scripts
/// answers each one.
///
/// One table with two readers: `HookInstaller` writes from it and `Diagnostics`
/// checks a config against it, so "wired" means the same thing to both. Before it,
/// Diagnostics called an agent wired when AgentBar's path appeared *anywhere* in the
/// file — in a comment, in a disabled block, under the wrong event — and the
/// installer and the doctor could disagree without either noticing.
///
/// The macOS app (`HookWiring.swift`) and the Linux CLI (`HOOK_WIRING` in
/// `scripts/cli/agentbar`) keep the same table, and
/// `tests/AgentBar.Core.Tests/Fixtures/hook-wiring/cases.json` — a copy of the macOS
/// repo's shared fixture — holds this half to it: the table itself and the verdict on
/// every config shape in it.
public static class HookWiring
{
    public sealed record Event(string EventName, string Script, string? Arg,
                               bool Matcher = false, int? Timeout = null, string? Since = null)
    {
        // EventName: the name the agent fires, spelled as its config spells it.
        // Script: under `~/.agentbar/hooks/`, e.g. `claude/update.js`.
        // Arg: what follows the script on the command line, space-separated.
        // Matcher: installer detail, a `"matcher": "*"` on the rule.
        // Timeout: installer detail, in the agent's own unit (Claude and Codex:
        //   seconds; Qwen and Gemini: milliseconds; Copilot: `timeoutSec`).
        // Since: wired only for a Claude Code known to be at least this version, and
        //   never called missing: an event an older build does not know is a settings
        //   file it may refuse, so an unknown version gets the table without it.
    }

    /// Where every script lives; what says a command is AgentBar's.
    public const string HooksPathMarker = "/.agentbar/hooks/";

    // MARK: - The table

    public static readonly IReadOnlyList<Event> Claude = new Event[]
    {
        new("SessionStart", "claude/lifecycle.js", "start"),
        new("SessionEnd", "claude/lifecycle.js", "end"),
        new("UserPromptSubmit", "claude/update.js", "prompt"),
        new("PreToolUse", "claude/update.js", "pre", Matcher: true),
        new("PostToolUse", "claude/update.js", "post", Matcher: true),
        // Blocking approval hook: its own wait is 600s, so give Claude Code slack.
        // (No Notification hook: late permission notifications used to overwrite
        // newer state and strand sessions on "needs approval".)
        new("PermissionRequest", "claude/permission.js", null, Matcher: true, Timeout: 630),
        new("Stop", "claude/update.js", "stop"),
        // "Compacting…" while the session summarises its context. There is no
        // PostCompact here on purpose: the SessionStart (source "compact") that
        // follows every compaction already ends it, and an event name an older
        // Claude Code does not know is a settings file it may refuse.
        new("PreCompact", "claude/update.js", "compact"),
        // Auto mode's classifier refused a call (Claude Code 2.1.89). Observed only:
        // update.js prints nothing, and `{retry: true}` would be an answer.
        new("PermissionDenied", "claude/update.js", "denied", Matcher: true, Since: "2.1.89"),
        // A tool call that failed — the same "post" verb Qwen and Copilot use, told
        // apart by its event name: a failure streak, a red test run (`fails`, `tests`).
        // 2.1.119 is the oldest changelog entry that names it.
        new("PostToolUseFailure", "claude/update.js", "post", Matcher: true, Since: "2.1.119"),
        // An MCP server asks the person for input (a form, a sign-in URL): the row
        // turns into a question until ElicitationResult. Observed only — update.js
        // prints nothing, so the elicitation is still answered in the terminal.
        new("Elicitation", "claude/update.js", "elicit", Since: "2.1.76"),
        new("ElicitationResult", "claude/update.js", "elicited", Since: "2.1.76"),
        // The turn ended on an API error (rate limit, sign-in, billing): `error`,
        // with the reason as its label, never a green tick.
        new("StopFailure", "claude/update.js", "fail", Since: "2.1.78"),
        // Who works for the session, announced rather than inferred from tool events.
        new("SubagentStart", "claude/update.js", "substart", Since: "2.0.43"),
        new("SubagentStop", "claude/update.js", "substop", Since: "2.0.43"),
    };

    /// Codex speaks Claude's hook dialect, so these are the `claude/` scripts, reached
    /// through `codex/hook.js` — Codex's handler has no `env` field and runs the
    /// command without a shell, so the shim is where `AGENTBAR_AGENT` and the row
    /// prefix get set.
    ///
    /// Timeouts are per event and Codex clamps them: `SessionEnd`'s ceiling is 3s, so
    /// asking for 5 there would earn a warning on every session. `PermissionRequest`
    /// keeps its 630 — above `permission.js`'s own 600s wait, so the hook is the thing
    /// that gives up first and exits silently into Codex's own prompt, rather than
    /// being killed mid-wait. See scripts/hooks/codex/README.md.
    public static readonly IReadOnlyList<Event> Codex = new Event[]
    {
        new("SessionStart", "codex/hook.js", "lifecycle.js start", Timeout: 5),
        new("SessionEnd", "codex/hook.js", "lifecycle.js end", Timeout: 3),
        new("UserPromptSubmit", "codex/hook.js", "update.js prompt", Timeout: 5),
        new("PreToolUse", "codex/hook.js", "update.js pre", Timeout: 5),
        new("PostToolUse", "codex/hook.js", "update.js post", Timeout: 5),
        new("Stop", "codex/hook.js", "update.js stop", Timeout: 5),
        new("PermissionRequest", "codex/hook.js", "permission.js", Timeout: 630),
    };

    /// Observational events only: its PermissionRequest decision contract is
    /// unverified against permission.js, and a blocking hook must never be wired on
    /// faith. Timeouts here are milliseconds.
    public static readonly IReadOnlyList<Event> Qwen = new Event[]
    {
        new("SessionStart", "claude/lifecycle.js", "start", Timeout: 5000),
        new("SessionEnd", "claude/lifecycle.js", "end", Timeout: 5000),
        new("UserPromptSubmit", "claude/update.js", "prompt", Timeout: 5000),
        new("PreToolUse", "claude/update.js", "pre", Matcher: true, Timeout: 5000),
        new("PostToolUse", "claude/update.js", "post", Matcher: true, Timeout: 5000),
        // Qwen splits the failure paths into their own events; without them a turn
        // that errors out keeps animating as if it were still working.
        new("PostToolUseFailure", "claude/update.js", "post", Matcher: true, Timeout: 5000),
        new("Stop", "claude/update.js", "stop", Timeout: 5000),
        new("StopFailure", "claude/update.js", "fail", Timeout: 5000),
    };

    /// `Timeout` is `timeoutSec`. `permissionRequest` sits above permission.js's own
    /// 600s wait for the same reason Claude's does.
    public static readonly IReadOnlyList<Event> Copilot = new Event[]
    {
        new("SessionStart", "claude/lifecycle.js", "start", Timeout: 5),
        new("SessionEnd", "claude/lifecycle.js", "end", Timeout: 5),
        new("UserPromptSubmit", "claude/update.js", "prompt", Timeout: 5),
        new("PreToolUse", "claude/update.js", "pre", Timeout: 5),
        new("PostToolUse", "claude/update.js", "post", Timeout: 5),
        // A failed tool call is still mid-turn: keep the session working.
        new("PostToolUseFailure", "claude/update.js", "post", Timeout: 5),
        new("Stop", "claude/update.js", "stop", Timeout: 5),
        // Only Copilot reports errors as their own event; update.js reads the
        // payload's `recoverable` so a retry doesn't end the turn early.
        new("ErrorOccurred", "claude/update.js", "fail", Timeout: 5),
        new("permissionRequest", "claude/permission.js", null, Timeout: 630),
    };

    /// Only observational events: the before* hooks gate permissions and belong to
    /// the user, not to a status bridge.
    public static readonly IReadOnlyList<Event> Cursor =
        new[] { "sessionStart", "sessionEnd", "preToolUse", "postToolUse", "afterAgentResponse", "stop" }
            .Select(e => new Event(e, "cursor/cursor.js", null)).ToArray();

    /// Timeouts in milliseconds. BeforeAgent gives "thinking" at turn start, so a
    /// no-tool turn still shows life.
    public static readonly IReadOnlyList<Event> Gemini =
        new[] { "SessionStart", "SessionEnd", "BeforeAgent", "BeforeTool", "AfterTool", "AfterAgent" }
            .Select(e => new Event(e, "gemini/gemini.js", null, Timeout: 5000)).ToArray();

    /// The stdin payload carries no event name, so it rides along as the argument.
    /// PreToolUse is not decision-free — agy is fail-closed on it, so antigravity.js
    /// prints `{"decision":"allow"}` first.
    public static readonly IReadOnlyList<Event> Antigravity =
        new[] { "PreInvocation", "PreToolUse", "PostToolUse", "PostInvocation", "Stop" }
            .Select(e => new Event(e, "antigravity/antigravity.js", e,
                                   Matcher: e.EndsWith("ToolUse", StringComparison.Ordinal), Timeout: 5)).ToArray();

    /// Every agent wired through hook events. OpenCode is a plugin file, not events,
    /// and has no entry.
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<Event>> Agents =
        new Dictionary<string, IReadOnlyList<Event>>
        {
            ["claude"] = Claude, ["codex"] = Codex, ["qwen"] = Qwen, ["copilot"] = Copilot,
            ["cursor"] = Cursor, ["gemini"] = Gemini, ["antigravity"] = Antigravity,
        };

    public static IReadOnlyList<Event> Events(string agent) =>
        Agents.TryGetValue(agent, out var e) ? e : Array.Empty<Event>();

    /// Whether the installer writes this event for an agent at `version`.
    public static bool Wires(Event e, string? version)
    {
        if (e.Since is null) return true;
        if (string.IsNullOrEmpty(version)) return false;
        return ClaudeModWiring.Compare(version, e.Since) >= 0;
    }

    /// The command line for one event: `"<node>" "<hooks>/<script>" <arg>`, or the
    /// script alone when `node` is null. Both paths are written with forward slashes
    /// (see `PathText`), and both are quoted, so a profile path with a space in it
    /// (`C:/Users/Jane Doe/…`, `C:/Program Files/nodejs/node.exe`) stays one word.
    public static string Command(Event e, string hooksDir, string? node)
    {
        var script = $"\"{PathText.Forward(hooksDir).TrimEnd('/')}/{e.Script}\"";
        var head = node is null ? script : $"\"{PathText.Forward(node)}\" {script}";
        return e.Arg is null ? head : $"{head} {e.Arg}";
    }

    // MARK: - Reading a config back

    /// One command found in a config, under the event it is filed under.
    public sealed record Entry(string EventName, IReadOnlyList<string> Words);

    public enum VerdictStatus { Ok, Warn, Fail }

    public sealed class Verdict
    {
        /// Something in the config runs one of AgentBar's scripts at all.
        public bool Ours { get; init; }
        /// Events AgentBar needs that no entry answers with the right script.
        public IReadOnlyList<string> Missing { get; init; } = Array.Empty<string>();
        /// Events where AgentBar's script sits but is not what belongs there.
        public IReadOnlyList<string> Misplaced { get; init; } = Array.Empty<string>();

        public VerdictStatus Status =>
            !Ours ? VerdictStatus.Fail
            : Missing.Count == 0 && Misplaced.Count == 0 ? VerdictStatus.Ok : VerdictStatus.Warn;
    }

    /// The verdict on a config's text, or null when it does not parse — the caller
    /// reports that on its own row. Comments, other keys and other tables are never
    /// read: only what the agent itself would run.
    public static Verdict? VerdictFor(string agent, string text)
    {
        var needed = Events(agent);
        List<Entry> entries;
        var ours = false;
        if (agent == "codex")
        {
            entries = CodexEntries(text);
            // The notify bridge is AgentBar's too: Codex still reports through it.
            ours = CodexNotifyIsOurs(text);
        }
        else
        {
            var root = JsonText.ParseObject(text);
            if (root is null) return null;
            entries = JsonEntries(root, agent);
        }
        var dirs = needed.Select(e => HooksPathMarker + e.Script.Split('/')[0] + "/").Distinct().ToArray();
        var mine = entries.Where(e => e.Words.Any(w => dirs.Any(d => PathText.Mentions(w, d)))).ToList();
        ours = ours || mine.Count > 0;

        var satisfied = new HashSet<string>();
        var misplaced = new HashSet<string>();
        foreach (var entry in mine)
        {
            if (needed.Any(n => n.EventName == entry.EventName && Matches(entry.Words, n)))
                satisfied.Add(entry.EventName);
            else
                misplaced.Add(entry.EventName);
        }
        return new Verdict
        {
            Ours = ours,
            Missing = needed.Where(e => e.Since is null).Select(e => e.EventName)
                .Where(e => !satisfied.Contains(e)).ToList(),
            Misplaced = misplaced.Except(satisfied).OrderBy(s => s, StringComparer.Ordinal).ToList(),
        };
    }

    /// The script, then its arguments, word for word.
    public static bool Matches(IReadOnlyList<string> words, Event e)
    {
        var suffix = HooksPathMarker + e.Script;
        var i = -1;
        for (var k = 0; k < words.Count; k++)
            if (PathText.Flatten(words[k]).EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) { i = k; break; }
        if (i < 0) return false;
        var expected = e.Arg?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? Array.Empty<string>();
        var actual = words.Skip(i + 1).Take(expected.Length).ToArray();
        return actual.SequenceEqual(expected);
    }

    /// Every command under an event: `hooks.<Event>` for everyone, except Antigravity,
    /// whose top level is named rule groups. A rule carries its command itself
    /// (Cursor), in `hooks[]` (Claude, Qwen, Gemini, Antigravity), or as
    /// `exec` + `args` (Copilot).
    public static List<Entry> JsonEntries(JsonObject root, string agent)
    {
        var tables = agent == "antigravity"
            ? root.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Value as JsonObject)
                .Where(o => o is not null).Select(o => o!).ToList()
            : new List<JsonObject> { root["hooks"] as JsonObject ?? new JsonObject() };
        var out_ = new List<Entry>();
        foreach (var table in tables)
        {
            foreach (var (eventName, value) in table)
            {
                if (JsonText.Objects(value) is not { } rules) continue;
                foreach (var rule in rules)
                {
                    var hooks = new List<JsonObject> { rule };
                    hooks.AddRange(JsonText.Objects(rule["hooks"]) ?? new List<JsonObject>());
                    foreach (var hook in hooks)
                        if (WordsOf(hook) is { } words) out_.Add(new Entry(eventName, words));
                }
            }
        }
        return out_;
    }

    private static List<string>? WordsOf(JsonObject hook)
    {
        if (JsonText.Str(hook["command"]) is { } command) return ShellWords(command);
        if (JsonText.Str(hook["exec"]) is { } exec)
        {
            var words = new List<string> { exec };
            if (hook["args"] is JsonArray args)
                words.AddRange(args.Select(JsonText.Str).Where(s => s is not null).Select(s => s!));
            return words;
        }
        if (JsonText.Str(hook["bash"]) is { } bash) return ShellWords(bash);
        return null;
    }

    /// Split the way a shell would for the commands the installers write: on
    /// whitespace, with single or double quotes holding a word together.
    ///
    /// One difference from the macOS reader, for Windows paths: a backslash escapes
    /// only what it has to — a quote, another backslash, or (outside quotes)
    /// whitespace — and is otherwise kept, so `"C:\Users\x\.agentbar\…"` (what the
    /// first Windows build wrote) reads as the path it is, not `C:Usersx.agentbar`.
    /// Every command the installers write today reads the same either way.
    public static List<string> ShellWords(string s)
    {
        var out_ = new List<string>();
        var word = new StringBuilder();
        char? quote = null;
        var inWord = false;
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            var next = i + 1 < s.Length ? s[i + 1] : (char?)null;
            if (quote is char q)
            {
                if (c == q) quote = null;
                else if (c == '\\' && q == '"' && next is '"' or '\\') { word.Append(next!.Value); i++; }
                else word.Append(c);
            }
            else if (c == '"' || c == '\'')
            {
                quote = c; inWord = true;
            }
            else if (c == '\\' && next is char n && (n == '"' || n == '\'' || n == '\\' || char.IsWhiteSpace(n)))
            {
                word.Append(n); i++; inWord = true;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (inWord) { out_.Add(word.ToString()); word.Clear(); inWord = false; }
            }
            else
            {
                word.Append(c); inWord = true;
            }
        }
        if (inWord) out_.Add(word.ToString());
        return out_;
    }

    private static readonly Regex CodexHeader = new(@"^\[\[\s*hooks\.([A-Za-z]+)\.hooks\s*\]\]", RegexOptions.CultureInvariant);
    private static readonly Regex CodexCommand = new(@"^command\s*=\s*""((?:[^""\\]|\\.)*)""", RegexOptions.CultureInvariant);
    private static readonly Regex CodexNotify = new(@"^[ \t]*notify[ \t]*=", RegexOptions.CultureInvariant);

    /// `command = "…"` lines under a `[[hooks.<Event>.hooks]]` header. A line-level
    /// reader rather than TOML: it only has to find what AgentBar's block (or a
    /// person copying its shape) writes, and a commented-out line starts with `#`
    /// and is never read.
    public static List<Entry> CodexEntries(string text)
    {
        string? current = null;
        var out_ = new List<Entry>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim(' ', '\t');
            if (line.StartsWith('['))
            {
                var m = CodexHeader.Match(line);
                current = m.Success ? m.Groups[1].Value : null;
                continue;
            }
            if (current is null) continue;
            var c = CodexCommand.Match(line);
            if (!c.Success) continue;
            out_.Add(new Entry(current, ShellWords(TomlUnescaped(c.Groups[1].Value))));
        }
        return out_;
    }

    /// A top-level `notify = [...]` naming AgentBar's Codex bridge.
    public static bool CodexNotifyIsOurs(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Any(line => CodexNotify.IsMatch(line) && PathText.Mentions(line, HooksPathMarker + "codex/"));

    private static string TomlUnescaped(string s)
    {
        var out_ = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '\\' && i + 1 < s.Length)
            {
                var n = s[++i];
                out_.Append(n switch { 'n' => '\n', 't' => '\t', _ => n });
            }
            else out_.Append(c);
        }
        return out_.ToString();
    }
}
