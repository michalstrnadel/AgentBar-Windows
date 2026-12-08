using System.Text.RegularExpressions;

namespace AgentBar.Core.Wiring;

public static partial class HookInstaller
{
    /// The events Codex fires, and which shared script answers each — `HookWiring.Codex`.
    public static IReadOnlyList<HookWiring.Event> CodexEvents => HookWiring.Codex;

    public const string CodexBegin = "# >>> agentbar >>> written by AgentBar; edit outside these two lines";
    public const string CodexEnd = "# <<< agentbar <<<";

    public enum CodexPlanKind
    {
        /// Wired and working, or wired in a shape we deliberately won't touch.
        Unchanged,
        /// Someone else's `notify` key — Codex allows exactly one, so we stay out.
        ForeignNotify,
        /// The full text to write; `Repaired` distinguishes a fix from a first install.
        Write,
    }

    /// What `InstallCodex` should do with the TOML it found.
    public readonly record struct CodexPlan(CodexPlanKind Kind, string? Text = null, bool Repaired = false)
    {
        public static readonly CodexPlan Unchanged = new(CodexPlanKind.Unchanged);
        public static readonly CodexPlan ForeignNotify = new(CodexPlanKind.ForeignNotify);
        public static CodexPlan Write(string text, bool repaired) => new(CodexPlanKind.Write, text, repaired);
    }

    /// The block AgentBar owns inside `~\.codex\config.toml`.
    ///
    /// Array-of-tables rather than dotted keys, because Codex writes its own
    /// `[hooks.state]` section when a human trusts a hook, and a `hooks.X = […]`
    /// dotted key would make that a redefinition TOML refuses. Appended at the end of
    /// the file for the same family of reason: a bare `key = value` written after a
    /// `[[table]]` header belongs to that table, so a block in the middle would
    /// silently capture whatever the user adds next.
    public static string CodexHooksBlock(string node, string dir)
    {
        var out_ = new List<string> { CodexBegin };
        foreach (var e in CodexEvents)
        {
            var command = HookWiring.Command(e, dir, node).Replace("\\", "\\\\").Replace("\"", "\\\"");
            out_.Add($"[[hooks.{e.EventName}]]");
            out_.Add($"[[hooks.{e.EventName}.hooks]]");
            out_.Add("type = \"command\"");
            out_.Add($"command = \"{command}\"");
            out_.Add($"timeout = {e.Timeout ?? 5}");
            if (e.EventName == "PermissionRequest") out_.Add("statusMessage = \"Waiting for you in AgentBar\"");
            out_.Add("");
        }
        out_.Add(CodexEnd);
        return string.Join("\n", out_);
    }

    /// Our block's span, begin through end marker, or null without both.
    private static (int Start, int End)? CodexBlockSpan(string config)
    {
        var begin = config.IndexOf(CodexBegin, StringComparison.Ordinal);
        if (begin < 0) return null;
        var end = config.IndexOf(CodexEnd, begin + CodexBegin.Length, StringComparison.Ordinal);
        if (end < 0) return null;
        return (begin, end + CodexEnd.Length);
    }

    /// Replace our block where it already is, or append it at the end. Pure, so the
    /// "unknown keys survive byte for byte" promise is a test rather than a hope.
    public static CodexPlan CodexHooksPlan(string config, string node, string dir)
    {
        var block = CodexHooksBlock(node, dir);
        if (CodexBlockSpan(config) is (int start, int end))
        {
            if (config[start..end] == block) return CodexPlan.Unchanged;
            return CodexPlan.Write(config[..start] + block + config[end..], repaired: true);
        }
        var next = config;
        if (next.Length > 0 && !next.EndsWith('\n')) next += "\n";
        if (next.Length > 0) next += "\n";
        return CodexPlan.Write(next + block + "\n", repaired: false);
    }

    /// Our `notify` line. Matched with either slash: the first Windows build wrote
    /// `notify = ['C:\…\node.exe', 'C:\Users\x\.agentbar\hooks\codex\notify.js']`.
    private static readonly Regex OurNotifyLine = new(
        @"(?m)^[ \t]*notify[ \t]*=[ \t]*\[[^\]]*[\\/]\.agentbar[\\/]hooks[\\/]codex[\\/][^\]]*\]",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex AnyNotifyLine = new(@"(?m)^[ \t]*notify[ \t]*=", RegexOptions.CultureInvariant);
    /// A `[table]` or `[[table]]` header on a line of its own (CR tolerated).
    private static readonly Regex TableHeader = new(
        @"(?m)^[ \t]*\[{1,2}[^\[\],=\n]*\]{1,2}[ \t]*(#[^\n]*)?\r?$", RegexOptions.CultureInvariant);

    /// Pure so the repair has a test that doesn't need a `.codex` on the machine.
    ///
    /// The interesting case is the second one. Every other agent's config is rewritten
    /// whenever its content differs, so an interpreter that moved heals on the next
    /// launch; Codex used to stop at the marker, which made it the one integration
    /// where a stale node path was permanent.
    public static CodexPlan CodexPlanFor(string config, string node, string script, Func<string, bool>? isExecutable = null)
    {
        isExecutable ??= PathText.IsExecutableFile;
        var ours = $"notify = [\"{PathText.Forward(node)}\", \"{PathText.Forward(script)}\"]";

        var line = OurNotifyLine.Match(config);
        if (line.Success)
        {
            var dead = FirstQuoted(line.Value) is { } interpreter && !isExecutable(interpreter);
            // Written below a table header by an older AgentBar, the key belongs to
            // that table and Codex never sees a top-level notify — and nothing would
            // ever have noticed, because the line still reads as ours. It moves.
            var misplaced = RootTableEnd(config) is int rootEnd && line.Index > rootEnd;
            if (!dead && !misplaced) return CodexPlan.Unchanged;
            if (!misplaced)
                return CodexPlan.Write(config[..line.Index] + ours + config[(line.Index + line.Length)..], repaired: true);
            var cutEnd = line.Index + line.Length;
            if (cutEnd < config.Length && config[cutEnd] == '\n') cutEnd++;
            var without = config[..line.Index] + config[cutEnd..];
            return CodexPlan.Write(InsertingAtRoot(ours, without), repaired: true);
        }
        // Our marker somewhere the line pattern could not read — a comment, hand-edited
        // formatting, a `notify` spread over several lines: leave it alone rather than
        // appending a second notify key.
        //
        // Our own hooks block is cut out first, and that is not a detail. It carries the
        // same path on every line, so without the cut a config holding the block and no
        // `notify` at all would read as "notify is already wired" and notify would never
        // be installed again.
        if (PathText.Mentions(WithoutCodexBlock(config), HookWiring.HooksPathMarker + "codex/")) return CodexPlan.Unchanged;
        // Multiline: a user's own notify on any later line is still theirs. AgentBar
        // once appended a second key below one, and TOML refuses a duplicate key.
        if (AnyNotifyLine.IsMatch(config)) return CodexPlan.ForeignNotify;
        return CodexPlan.Write(InsertingAtRoot(ours, config), repaired: false);
    }

    /// Where the root table ends: the first table header, or the start of our own
    /// hooks block, whichever comes first; null when the file has neither. A bare key
    /// written after a `[table]` header belongs to that table, so `notify` appended to
    /// a file with an `[mcp_servers.x]` section was `mcp_servers.x.notify`.
    public static int? RootTableEnd(string config)
    {
        var header = TableHeader.Match(config);
        var block = config.IndexOf(CodexBegin, StringComparison.Ordinal);
        int? h = header.Success ? header.Index : null;
        int? b = block >= 0 ? block : null;
        return h is null ? b : b is null ? h : Math.Min(h.Value, b.Value);
    }

    /// `line` as a top-level key: before the first table, or at the end of a file
    /// that has none.
    public static string InsertingAtRoot(string line, string config)
    {
        if (RootTableEnd(config) is int end) return config[..end] + line + "\n" + config[end..];
        var next = config;
        if (next.Length > 0 && !next.EndsWith('\n')) next += "\n";
        return next + line + "\n";
    }

    /// The config with AgentBar's own hooks block removed, for the questions that are
    /// about what the *user* put in the file.
    public static string WithoutCodexBlock(string config) =>
        CodexBlockSpan(config) is (int start, int end) ? config[..start] + config[end..] : config;

    /// The first quoted string in a TOML line — the interpreter in
    /// `notify = ["node", "script"]`. A literal `'…'` string counts too.
    public static string? FirstQuoted(string s)
    {
        var open = s.IndexOfAny(new[] { '"', '\'' });
        if (open < 0) return null;
        var close = s.IndexOf(s[open], open + 1);
        return close < 0 ? null : s[(open + 1)..close];
    }

    /// The config without AgentBar's hooks block and without AgentBar's own `notify`
    /// line — the inverse of the two plans, so wiring and then unwiring a file gives
    /// back the file (bar a final newline the install had to add). Someone else's
    /// notify is never touched, and neither is our marker in a shape the line pattern
    /// cannot read: the same line `CodexPlanFor` draws. Pure, so it is a test.
    public static string CodexUnwired(string config)
    {
        var text = config;
        if (CodexBlockSpan(text) is (int lower, int upper))
        {
            if (upper < text.Length && text[upper] == '\n') upper++;
            // The blank line `CodexHooksPlan` put above the block.
            if (text[..lower].EndsWith("\n\n", StringComparison.Ordinal)) lower--;
            text = text[..lower] + text[upper..];
        }
        var line = OurNotifyLine.Match(text);
        if (line.Success)
        {
            var end = line.Index + line.Length;
            if (end < text.Length && text[end] == '\n') end++;
            text = text[..line.Index] + text[end..];
        }
        return text;
    }
}
