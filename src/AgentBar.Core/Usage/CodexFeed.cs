using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentBar.Core.Json;
using AgentBar.Core.Recap;
using AgentBar.Core.Requests;
using AgentBar.Core.Sessions;
using AgentBar.Core.Text;

namespace AgentBar.Core.Usage;

/// Over the shoulder for Codex: the same feed `LiveFeed` reads out of a Claude Code
/// transcript, read out of the rollout file Codex writes per thread
/// (`%USERPROFILE%\.codex\sessions\YYYY\MM\DD\rollout-…-<thread-id>.jsonl`).
///
/// Measured on rollouts from Codex CLI 0.92 to 0.157, which spell a call three ways:
/// - `response_item` / `function_call` with JSON `arguments` — `shell_command`
///   (`command`), `exec_command` (`cmd`), `spawn_agent` (`task_name`), and the
///   bookkeeping `wait`, `write_stdin`, `sleep`, `list_agents`;
/// - `response_item` / `custom_tool_call` named `apply_patch`, its input the patch;
/// - since 0.153, `response_item` / `custom_tool_call` named `exec`: a JavaScript cell
///   that calls `tools.exec_command({cmd:"…"})`, `tools.apply_patch("…")` and others.
///   Every `cmd` measured was a double-quoted literal; anything else is left out.
///
/// Read at the moment the model asked, like Claude's `tool_use`, so a long command
/// shows while it runs. The `item_completed` events 0.153 adds describe the same
/// calls after they finish and are not read, so nothing appears twice.
/// The turn starts at `event_msg` / `task_started` (0.106 on) or `user_message`
/// (older); the words are the assistant's `message` items.
public static class CodexFeed
{
    /// Codex lines are long (world state, token reports, compaction), so more of the
    /// end is read than for Claude to reach the same few steps.
    public const int TailBytes = 256 * 1024;

    public static List<LiveFeed.Item> Items(IEnumerable<string> lines)
    {
        var outItems = new List<LiveFeed.Item>();
        foreach (var line in lines)
        {
            if (!(line.Contains("\"type\":\"response_item\"", StringComparison.Ordinal)
                  || line.Contains("\"type\":\"event_msg\"", StringComparison.Ordinal))) continue;
            using var doc = JsonRead.Parse(Encoding.UTF8.GetBytes(line));
            if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object) continue;
            var o = doc.RootElement;
            if (JsonRead.Get(o, "payload") is not { ValueKind: JsonValueKind.Object } p) continue;
            var kind = JsonRead.Str(p, "type");
            if (JsonRead.AsString(JsonRead.Get(o, "type")) == "event_msg")
            {
                if (kind is "task_started" or "user_message") outItems.Clear();
                continue;
            }
            switch (kind)
            {
                case "message":
                    if (JsonRead.AsString(JsonRead.Get(p, "role")) != "assistant") continue;
                    var text = string.Join(" ", (JsonRead.ObjectArray(JsonRead.Get(p, "content")) ?? new List<JsonElement>())
                        .Where(b => JsonRead.AsString(JsonRead.Get(b, "type")) == "output_text")
                        .Select(b => JsonRead.AsString(JsonRead.Get(b, "text")))
                        .OfType<string>());
                    var said = LiveFeed.LastWords(text);
                    if (said.Length > 0) outItems.Add(new LiveFeed.Item.Said(said));
                    break;
                case "function_call":
                    JsonDocument? argsDoc = JsonRead.AsString(JsonRead.Get(p, "arguments")) is { } a
                        ? JsonRead.Parse(Encoding.UTF8.GetBytes(a)) : null;
                    using (argsDoc)
                    {
                        JsonElement? args = argsDoc?.RootElement is { ValueKind: JsonValueKind.Object } r ? r : null;
                        if (Call(JsonRead.Str(p, "name"), args) is { } item) outItems.Add(item);
                    }
                    break;
                case "custom_tool_call":
                    var input = JsonRead.Str(p, "input");
                    switch (JsonRead.AsString(JsonRead.Get(p, "name")))
                    {
                        case "exec": outItems.AddRange(Cell(input)); break;
                        case "apply_patch": outItems.Add(Patch(input)); break;
                    }
                    break;
                case "web_search_call":
                    var action = JsonRead.Get(p, "action") is { ValueKind: JsonValueKind.Object } ac ? ac : default;
                    var url = JsonRead.AsString(JsonRead.Get(action, "url"));
                    var host = url is not null && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Host.Length > 0 ? u.Host : null;
                    var arg = host ?? JsonRead.AsString(JsonRead.Get(action, "query")) ?? "";
                    outItems.Add(new LiveFeed.Item.Tool("Web", Short(arg)));
                    break;
            }
        }
        return JsonRead.Suffix(outItems, LiveFeed.MaxItems);
    }

    /// A direct function call, as a word and its argument.
    public static LiveFeed.Item? Call(string name, JsonElement? args)
    {
        JsonElement? Arg(string k) => args is { } a ? JsonRead.Get(a, k) : null;
        switch (name)
        {
            case "shell_command" or "exec_command" or "shell":
                string cmd;
                if ((JsonRead.AsString(Arg("command")) ?? JsonRead.AsString(Arg("cmd"))) is { } s) cmd = s;
                else if (JsonRead.StringArray(Arg("command")) is { } argv) cmd = argv.LastOrDefault() ?? ""; // ["bash", "-lc", "…"]
                else cmd = "";
                return new LiveFeed.Item.Tool("Shell", FirstLine(cmd));
            case "spawn_agent":
                return new LiveFeed.Item.Tool("Agent", Short(JsonRead.AsString(Arg("task_name")) ?? ""));
            case "send_message" or "followup_task":
                return new LiveFeed.Item.Tool("Message", Short(JsonRead.AsString(Arg("target")) ?? ""));
            case "wait" or "write_stdin" or "sleep" or "list_agents" or "update_plan" or "":
                return null;
            default:
                return new LiveFeed.Item.Tool(name, "");
        }
    }

    private const string PatchFile = @"\*\*\* (?:Add|Update|Delete) File: ([^\n\\""]+)";

    /// An `apply_patch` call: the first file it touches, and how many more.
    public static LiveFeed.Item Patch(string text)
    {
        var files = Matches(PatchFile, text)
            .Select(f => f.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? f)
            .ToList();
        var first = files.FirstOrDefault() ?? "";
        return new LiveFeed.Item.Tool("Edit", files.Count > 1 ? $"{first} +{files.Count - 1}" : first);
    }

    private static readonly Regex CellCall = new(@"tools\.([A-Za-z_][A-Za-z0-9_]*)\(", RegexOptions.CultureInvariant);
    private static readonly Regex CmdLiteral = new(@"^\s*\{\s*cmd\s*:\s*""((?:[^""\\]|\\.)*)""", RegexOptions.CultureInvariant);

    /// The calls inside a JavaScript `exec` cell, in the order they are written.
    public static List<LiveFeed.Item> Cell(string js)
    {
        var found = CellCall.Matches(js);
        var outItems = new List<LiveFeed.Item>();
        for (var i = 0; i < found.Count; i++)
        {
            var m = found[i];
            var name = m.Groups[1].Value;
            var end = i + 1 < found.Count ? found[i + 1].Index : js.Length;
            var restStart = m.Index + m.Length;
            var rest = js[restStart..Math.Max(restStart, end)];
            switch (name)
            {
                case "exec_command":
                    var lit = CmdLiteral.Match(rest);
                    if (!lit.Success)
                    {
                        outItems.Add(new LiveFeed.Item.Tool("Shell", ""));
                        continue;
                    }
                    outItems.Add(new LiveFeed.Item.Tool("Shell", FirstLine(Unescape(lit.Groups[1].Value))));
                    break;
                case "apply_patch":
                    outItems.Add(Patch(rest));
                    break;
                case "web__run":
                    outItems.Add(new LiveFeed.Item.Tool("Web", ""));
                    break;
                case "view_image":
                    outItems.Add(new LiveFeed.Item.Tool("View", ""));
                    break;
                case "write_stdin" or "clock__curr_time":
                    continue;
                default:
                    outItems.Add(new LiveFeed.Item.Tool(name, ""));
                    break;
            }
        }
        return outItems;
    }

    // MARK: - Reading

    private static readonly object Gate = new();
    private static readonly Dictionary<string, (DateTime Mtime, List<LiveFeed.Item> Items)> Cache = new(StringComparer.Ordinal);
    /// Rollout path by (base, thread id). Finding it walks `.codex\sessions`, which is
    /// too much to do every 1.5 s; a miss is retried after half a minute.
    private static readonly Dictionary<string, (string? Path, DateTime At)> Located = new(StringComparer.Ordinal);

    /// The current turn's items for a Codex row. `codexBase` is for tests.
    public static List<LiveFeed.Item> Read(Session s, string? codexBase = null)
    {
        var id = RolloutThread(s.Id);
        if (id.Length == 0 || Rollout(id, codexBase) is not { } path || LiveFeed.Mtime(path) is not { } mtime)
            return new List<LiveFeed.Item>();
        lock (Gate)
            if (Cache.TryGetValue(path, out var hit) && hit.Mtime == mtime) return hit.Items;
        var items = Items(LiveFeed.Tail(path, TailBytes));
        lock (Gate) Cache[path] = (mtime, items);
        return items;
    }

    /// `codex-<thread>` → `<thread>`: the id AgentBar's Codex adapter writes.
    public static string RolloutThread(string id) => id.StartsWith("codex-", StringComparison.Ordinal) ? id[6..] : id;

    /// The rollout for this thread id, remembered between passes.
    public static string? Rollout(string id, string? codexBase = null)
    {
        var key = (codexBase ?? "") + "\n" + id;
        lock (Gate)
        {
            if (Located.TryGetValue(key, out var known))
            {
                if (known.Path is { } p && File.Exists(p)) return p;
                if (known.Path is null && (DateTime.UtcNow - known.At).TotalSeconds < 30) return null;
            }
        }
        var path = WeightReader.Rollout(id, codexBase);
        lock (Gate) Located[key] = (path, DateTime.UtcNow);
        return path;
    }

    // MARK: - Edits, for Flyby

    /// The files a rollout's `apply_patch` calls touched, and when: absolute, the
    /// patch's relative paths resolved against `cwd`. Direct calls and those inside
    /// an `exec` cell alike; a call whose line has no time is left out. Pure.
    public static List<WorkSpans.Edit> Edits(IEnumerable<string> lines, string cwd) =>
        lines.SelectMany(line => PatchTouches(line).Select(e => Resolve(e, cwd)).OfType<WorkSpans.Edit>()).ToList();

    /// One rollout line's `apply_patch` files as the patch spelled them (relative
    /// ones too), with the line's time; [] for any other line. `CodexRollout` keeps
    /// them raw: it folds lines before it knows the row's `cwd`.
    public static List<WorkSpans.Edit> PatchTouches(string line)
    {
        var none = new List<WorkSpans.Edit>();
        if (!line.Contains("apply_patch", StringComparison.Ordinal)) return none;
        using var doc = JsonRead.Parse(Encoding.UTF8.GetBytes(line));
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object) return none;
        var o = doc.RootElement;
        if (JsonRead.Get(o, "payload") is not { ValueKind: JsonValueKind.Object } p
            || JsonRead.AsString(JsonRead.Get(p, "type")) != "custom_tool_call"
            || JsonRead.AsString(JsonRead.Get(o, "timestamp")) is not { } stamp
            || WeightReader.ParseISOSeconds(stamp) is not { } ts) return none;
        var input = JsonRead.Str(p, "input");
        if (JsonRead.AsString(JsonRead.Get(p, "name")) != "apply_patch"
            && !input.Contains("tools.apply_patch(", StringComparison.Ordinal)) return none;
        return Matches(PatchFile, input).Select(f => new WorkSpans.Edit(ts, f)).ToList();
    }

    /// A patch's file made absolute against the session's directory; null for a
    /// relative one with no directory to read it against.
    public static WorkSpans.Edit? Resolve(WorkSpans.Edit e, string cwd)
    {
        var path = PathText.IsAbsolute(e.Path) ? e.Path
            : cwd.Length == 0 ? "" : Path.Join(cwd, e.Path);
        return path.Length == 0 ? null : new WorkSpans.Edit(e.Ts, PathText.Standardize(path));
    }

    private static readonly object EditsGate = new();
    private static readonly Dictionary<string, (DateTime Mtime, List<WorkSpans.Edit> Edits)> EditsCache = new(StringComparer.Ordinal);
    private static ReadOnlySpan<byte> ApplyPatchBytes => "apply_patch"u8;

    /// A Codex session's edits, from its whole rollout — for Your Day, off the UI
    /// thread. Only the lines that name `apply_patch` are decoded; memoised on mtime.
    /// `codexBase` is for tests.
    public static List<WorkSpans.Edit> Edits(string sessionId, string cwd, string? codexBase = null)
    {
        var id = RolloutThread(sessionId);
        if (id.Length == 0 || WeightReader.Rollout(id, codexBase) is not { } path || LiveFeed.Mtime(path) is not { } mtime)
            return new List<WorkSpans.Edit>();
        lock (EditsGate)
            if (EditsCache.TryGetValue(path, out var hit) && hit.Mtime == mtime) return hit.Edits;
        byte[] data;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var ms = new MemoryStream();
            fs.CopyTo(ms);
            data = ms.ToArray();
        }
        catch (IOException) { return new List<WorkSpans.Edit>(); }
        catch (UnauthorizedAccessException) { return new List<WorkSpans.Edit>(); }
        var lines = new List<string>();
        var strict = new UTF8Encoding(false, true);
        var start = 0;
        while (start < data.Length)
        {
            var rel = Array.IndexOf(data, (byte)'\n', start);
            var nl = rel < 0 ? data.Length : rel;
            var line = data.AsSpan(start, nl - start);
            if (line.IndexOf(ApplyPatchBytes) >= 0)
            {
                try { lines.Add(strict.GetString(line)); }
                catch (DecoderFallbackException) { }
            }
            start = nl + 1;
        }
        var found = Edits(lines, cwd);
        lock (EditsGate) EditsCache[path] = (mtime, found);
        return found;
    }

    // MARK: - Helpers

    private static string FirstLine(string s) =>
        Short(s.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "");

    private static string Short(string s)
    {
        var flat = ApprovalRequest.OneLine(s);
        return Chars.Count(flat) > 70 ? Chars.Prefix(flat, 69) + "…" : flat;
    }

    /// A double-quoted literal's body, read the way JSON reads it; as written if not.
    private static string Unescape(string body)
    {
        using var doc = JsonRead.Parse(Encoding.UTF8.GetBytes("\"" + body + "\""));
        if (doc?.RootElement is { ValueKind: JsonValueKind.String } e) return e.GetString() ?? "";
        return body.Replace("\\n", "\n");
    }

    private static List<string> Matches(string pattern, string text) =>
        Regex.Matches(text, pattern, RegexOptions.CultureInvariant)
            .Select(m => Chars.TrimSpaces(m.Groups[1].Value))
            .ToList();
}
