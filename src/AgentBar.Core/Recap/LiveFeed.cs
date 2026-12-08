using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentBar.Core.Json;
using AgentBar.Core.Requests;
using AgentBar.Core.Sessions;
using AgentBar.Core.Text;
using AgentBar.Core.Usage;

namespace AgentBar.Core.Recap;

/// Over the shoulder: what a working Claude Code session is doing right now, read
/// from the end of its own transcript — the tools it reached for, in a word and an
/// argument, and the last thing it said. For the island's first row, so a glance
/// answers "what is it up to" without going to the terminal.
///
/// Codex sessions get the same feed from their rollout file (`CodexFeed`).
///
/// Read-only and local: the transcript is the file Claude Code already writes, and
/// nothing here leaves the PC. Only what the transcript says; a session without
/// one shows nothing.
public static class LiveFeed
{
    public abstract record Item
    {
        private Item() { }

        /// A tool call: "Read", "Session.swift".
        public sealed record Tool(string Name, string Arg) : Item;

        /// The agent's own words, the last sentence or so.
        public sealed record Said(string Text) : Item;
    }

    /// The tail of a shell command's output, drawn under that command's line.
    /// `Lines`: the last few non-empty lines, escape codes stripped, oldest first.
    /// `IsError`: the command failed (its result says `is_error`).
    /// `After`: the item it belongs under, an index into `Feed.Items`.
    public sealed record Output(IReadOnlyList<string> Lines, bool IsError, int After)
    {
        public bool Equals(Output? other) =>
            other is not null && IsError == other.IsError && After == other.After && Lines.SequenceEqual(other.Lines);

        public override int GetHashCode() => HashCode.Combine(IsError, After, Lines.Count);
    }

    /// What the island draws: the items, and the newest finished command's output.
    public sealed record Feed(IReadOnlyList<Item> Items, Output? Output = null)
    {
        public bool IsEmpty => Items.Count == 0;

        public bool Equals(Feed? other) =>
            other is not null && Equals(Output, other.Output) && Items.SequenceEqual(other.Items);

        public override int GetHashCode() => HashCode.Combine(Items.Count, Output);
    }

    /// How much of the transcript's end is read — several turns' worth of steps.
    public const int TailBytes = 96 * 1024;
    public const int MaxItems = 4;
    /// Lines of a command's output shown under it.
    public const int MaxOutputLines = 3;
    /// Items and output lines together: the feed never grows the island past this.
    public const int MaxLines = 6;

    /// The newest items in these transcript lines (oldest first), newest last.
    /// Only the current turn: everything before the last prompt the person typed
    /// belongs to an earlier task.
    public static IReadOnlyList<Item> Items(IEnumerable<string> lines) => FeedOf(lines).Items;

    /// The items, plus the output of the newest Bash call in this turn whose result
    /// is already in the transcript — matched to its call by id, never by position.
    public static Feed FeedOf(IEnumerable<string> lines)
    {
        var outItems = new List<Item>();
        // This turn's Bash calls: tool_use id → index in `outItems`.
        var bash = new Dictionary<string, int>(StringComparer.Ordinal);
        Output? result = null;
        foreach (var line in lines)
        {
            if (!(line.Contains("\"type\":\"user\"", StringComparison.Ordinal)
                  || line.Contains("\"type\":\"assistant\"", StringComparison.Ordinal))) continue;
            using var doc = JsonRead.Parse(Encoding.UTF8.GetBytes(line));
            if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object) continue;
            var o = doc.RootElement;
            if (JsonRead.Get(o, "message") is not { ValueKind: JsonValueKind.Object } message) continue;
            var blocks = JsonRead.ObjectArray(JsonRead.Get(message, "content")) ?? new List<JsonElement>();
            if (JsonRead.AsString(JsonRead.Get(o, "type")) == "user")
            {
                // A prompt typed by the person starts a new turn. A tool result is
                // part of this one, and so is what the harness injects (meta lines,
                // task notifications — they start with "<").
                if (JsonRead.AsBool(JsonRead.Get(o, "isMeta")) != true && IsPrompt(JsonRead.Get(message, "content")))
                {
                    outItems.Clear();
                    bash.Clear();
                    result = null;
                    continue;
                }
                foreach (var block in blocks)
                {
                    if (JsonRead.AsString(JsonRead.Get(block, "type")) != "tool_result") continue;
                    if (JsonRead.AsString(JsonRead.Get(block, "tool_use_id")) is not { } id
                        || !bash.TryGetValue(id, out var at) || at < (result?.After ?? -1)) continue;
                    var tail = OutputTail(JsonRead.Get(block, "content"));
                    if (tail.Count == 0) continue;
                    result = new Output(tail, JsonRead.AsBool(JsonRead.Get(block, "is_error")) == true, at);
                }
                continue;
            }
            foreach (var block in blocks)
            {
                switch (JsonRead.AsString(JsonRead.Get(block, "type")))
                {
                    case "text":
                        var said = LastWords(JsonRead.AsString(JsonRead.Get(block, "text")) ?? "");
                        if (said.Length > 0) outItems.Add(new Item.Said(said));
                        break;
                    case "tool_use":
                        var name = JsonRead.AsString(JsonRead.Get(block, "name")) ?? "";
                        if (Tool(name, JsonRead.Get(block, "input")) is { } item)
                        {
                            if (name == "Bash" && JsonRead.AsString(JsonRead.Get(block, "id")) is { } bid) bash[bid] = outItems.Count;
                            outItems.Add(item);
                        }
                        break;
                }
            }
        }
        var items = JsonRead.Suffix(outItems, MaxItems);
        if (result is null) return new Feed(items);
        var after = result.After - (outItems.Count - items.Count);
        // Its command scrolled off the top: the output goes with it.
        if (after < 0) return new Feed(items);
        var outLines = result.Lines.ToList();
        // Keep the total bounded: older items go first, then older output lines.
        while (items.Count + outLines.Count > MaxLines)
        {
            if (after > 0)
            {
                items.RemoveAt(0);
                after -= 1;
            }
            else
            {
                outLines.RemoveAt(0);
            }
        }
        return new Feed(items, new Output(outLines, result.IsError, after));
    }

    /// The last non-empty lines of a tool result as plain text. The content is a
    /// string or an array of text blocks; escape codes and carriage-return
    /// redraws (a progress bar's earlier states) are dropped, tabs become spaces.
    public static List<string> OutputTail(JsonElement? content, int max = MaxOutputLines)
    {
        string text;
        if (JsonRead.AsString(content) is { } s)
        {
            text = s;
        }
        else if (JsonRead.ObjectArray(content) is { } blocks)
        {
            text = string.Join("\n", blocks
                .Where(b => JsonRead.AsString(JsonRead.Get(b, "type")) == "text")
                .Select(b => JsonRead.AsString(JsonRead.Get(b, "text")))
                .OfType<string>());
        }
        else
        {
            return new List<string>();
        }
        return OutputTail(text, max);
    }

    /// `OutputTail` over text already in hand.
    public static List<string> OutputTail(string text, int max = MaxOutputLines)
    {
        // Only the end matters; a huge result is not scanned whole. A Windows CRLF is a
        // line break, not a carriage-return redraw: Swift reads "\r\n" as one character
        // and never splits it; here it is folded first so the same lines come out.
        var clean = StripANSI(TextSuffix(text, 8 * 1024)).Replace("\r\n", "\n");
        var kept = new List<string>();
        var raws = clean.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        for (var i = raws.Length - 1; i >= 0; i--)
        {
            var parts = raws[i].Split('\r', StringSplitOptions.RemoveEmptyEntries);
            var last = parts.Length > 0 ? parts[^1] : "";
            var line = Chars.TrimSpaces(last.Replace("\t", "  "));
            if (line.Length == 0) continue;
            kept.Add(Prefixed(line, 200));
            if (kept.Count == max) break;
        }
        kept.Reverse();
        return kept;
    }

    private static readonly Regex Osc = new("\u001B\\][^\u0007\u001B]*(\u0007|\u001B\\\\)", RegexOptions.CultureInvariant);
    private static readonly Regex Csi = new("(\u001B\\[|\u009B)[0-?]*[ -/]*[@-~]", RegexOptions.CultureInvariant);
    private static readonly Regex Esc = new("\u001B[@-_]?", RegexOptions.CultureInvariant);

    /// Terminal escape sequences out: CSI (colours, cursor moves), OSC (titles,
    /// links), and any stray ESC left over.
    public static string StripANSI(string s)
    {
        if (!s.Contains('\u001B') && !s.Contains('\u009B')) return s;
        return Esc.Replace(Csi.Replace(Osc.Replace(s, ""), ""), "");
    }

    public static bool IsPrompt(JsonElement? content)
    {
        if (JsonRead.AsString(content) is { } text) return !text.StartsWith('<');
        if (JsonRead.ObjectArray(content) is not { } blocks) return false;
        return blocks.Any(b => JsonRead.AsString(JsonRead.Get(b, "type")) == "text"
                               && !(JsonRead.AsString(JsonRead.Get(b, "text")) ?? "").StartsWith('<'))
               && !blocks.Any(b => JsonRead.AsString(JsonRead.Get(b, "type")) == "tool_result");
    }

    /// The call as a word and its argument: a command's first line, a file's name,
    /// a pattern, a host, a subagent's task. Bookkeeping tools are left out.
    public static Item? Tool(string name, JsonElement? input)
    {
        string S(string k) => input is { } i ? JsonRead.AsString(JsonRead.Get(i, k)) ?? "" : "";
        string arg;
        switch (name)
        {
            case "Bash":
                arg = WithoutCd(S("command").Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "");
                break;
            case "Read" or "Edit" or "Write" or "MultiEdit" or "NotebookEdit":
                // Split on both separators: a Windows agent writes `C:\repo\a.cs`.
                arg = (S("file_path").Length == 0 ? S("notebook_path") : S("file_path"))
                    .Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
                break;
            case "Grep" or "Glob":
                arg = S("pattern");
                break;
            case "WebFetch":
                arg = Uri.TryCreate(S("url"), UriKind.Absolute, out var u) && u.Host.Length > 0 ? u.Host : S("url");
                break;
            case "WebSearch":
                arg = S("query");
                break;
            case "Agent" or "Task":
                arg = S("description");
                break;
            case "TodoWrite" or "TaskCreate" or "TaskUpdate" or "TaskList" or "TaskGet" or "ToolSearch":
                return null;
            default:
                // An MCP tool: its own name, without the server prefix.
                var shortName = name.StartsWith("mcp__", StringComparison.Ordinal)
                    ? name.Split("__")[^1] : name;
                return name.Length == 0 ? null : new Item.Tool(shortName, "");
        }
        return new Item.Tool(name, Prefixed(ApprovalRequest.OneLine(arg), 70));
    }

    private static readonly Regex CdPrefix = new("^cd\\s+(\"[^\"]*\"|'[^']*'|[^\\s;&|]+)\\s*(&&|;)\\s*", RegexOptions.CultureInvariant);

    /// The command without the `cd <dir> &&` agents put in front of it, so the part
    /// that does something is what fits: `cd "C:\…\AgentBar" && dotnet test` is
    /// `dotnet test`. A `cd` that is the whole command stays.
    public static string WithoutCd(string command)
    {
        var c = Chars.TrimSpaces(command);
        while (CdPrefix.Match(c) is { Success: true } m && m.Index + m.Length < c.Length)
            c = c[(m.Index + m.Length)..];
        return c;
    }

    /// What the island shows unless asked for more: the newest step and the newest
    /// thing it said, and a command's output only when it failed — two lines, three
    /// with a failure, instead of a log to read through.
    public static Feed Calm(Feed feed)
    {
        int? lastTool = null, lastSaid = null;
        for (var i = 0; i < feed.Items.Count; i++)
        {
            if (feed.Items[i] is Item.Tool) lastTool = i;
            else if (feed.Items[i] is Item.Said) lastSaid = i;
        }
        var keep = new[] { lastTool, lastSaid }.OfType<int>().OrderBy(x => x).ToList();
        var items = keep.Select(k => feed.Items[k]).ToList();
        if (feed.Output is not { IsError: true } o) return new Feed(items);
        var at = keep.IndexOf(o.After);
        if (at < 0) return new Feed(items);
        return new Feed(items, new Output(JsonRead.Suffix(o.Lines, 2), true, at));
    }

    /// The last sentence of what the agent said, one line, at most 140 characters.
    public static string LastWords(string text)
    {
        var flat = ApprovalRequest.OneLine(text);
        if (flat.Length == 0) return "";
        var cut = flat;
        if (Chars.Count(flat) > 140)
        {
            // Prefer a sentence boundary inside the last 140 characters.
            var tail = TextSuffix(flat, 140);
            var dot = tail.IndexOf(". ", StringComparison.Ordinal);
            cut = dot >= 0 ? tail[(dot + 2)..] : "…" + tail;
        }
        return cut;
    }

    // MARK: - Drawing (LiveFeedView), for the island

    /// The island setting that turns the feed on (Settings ▸ Island); on by default.
    public const string PrefKey = "islandLiveFeed";
    public const double Pad = 5;
    public const double LineHeight = 15;
    public const double OutputLineHeight = 13;

    /// One line of the feed as the island draws it.
    public abstract record Line
    {
        private Line() { }
        public abstract double Height { get; }

        /// An item; the newest is drawn brighter.
        public sealed record ItemLine(Item Item, bool Newest) : Line
        {
            public override double Height => LineHeight;
        }

        /// A line of a command's output, under that command, amber when it failed.
        public sealed record OutputLine(string Text, bool Error) : Line
        {
            public override double Height => OutputLineHeight;
        }
    }

    /// The feed in drawing order: each item, and the output under its command.
    public static List<Line> Lines(Feed feed)
    {
        var outLines = new List<Line>();
        for (var n = 0; n < feed.Items.Count; n++)
        {
            outLines.Add(new Line.ItemLine(feed.Items[n], n == feed.Items.Count - 1));
            if (feed.Output is { } o && o.After == n)
                outLines.AddRange(o.Lines.Select(l => new Line.OutputLine(l, o.IsError)));
        }
        return outLines;
    }

    /// The box's height, fixed when the row is built: its lines plus the padding.
    public static double Height(Feed feed) => Lines(feed).Sum(l => l.Height) + 2 * Pad;

    /// What fits a box `height` tall, newest at the bottom: the oldest lines go first.
    public static List<Line> Fitting(Feed feed, double height)
    {
        var room = height - 2 * Pad;
        var shown = new List<Line>();
        var all = Lines(feed);
        for (var i = all.Count - 1; i >= 0; i--)
        {
            if (all[i].Height > room + 0.5) break;
            room -= all[i].Height;
            shown.Insert(0, all[i]);
        }
        return shown;
    }

    /// An item in words for a screen reader.
    public static string Spoken(Item i) => i switch
    {
        Item.Tool t => t.Arg.Length == 0 ? t.Name : $"{t.Name} {t.Arg}",
        Item.Said s => $"said {s.Text}",
        _ => "",
    };

    /// The whole feed for a screen reader: "Right now: Bash make, printed: ok".
    public static string AccessibilityLabel(Feed feed)
    {
        var spoken = feed.Items.Select(Spoken).ToList();
        if (feed.Output is { } o && o.After < spoken.Count)
            spoken[o.After] += (o.IsError ? ", failed: " : ", printed: ") + string.Join(" / ", o.Lines);
        return "Right now: " + string.Join(", ", spoken);
    }

    // MARK: - Reading

    private static readonly object Gate = new();
    private static readonly Dictionary<string, (DateTime Mtime, Feed Feed)> Cache = new(StringComparer.Ordinal);

    /// Fixed feeds by session id, for previews. Guarded by its own lock.
    public static Dictionary<string, Feed> Preview { get; } = new(StringComparer.Ordinal);

    /// The feed for a Claude Code or Codex session, re-read only when its file moved.
    /// `home` and `codexBase` are for tests; the app passes neither.
    public static Feed Read(Session s, string? home = null, string? codexBase = null)
    {
        lock (Preview)
            if (Preview.TryGetValue(s.Id, out var fixedFeed)) return fixedFeed;
        if (s.AgentId == "codex") return new Feed(CodexFeed.Read(s, codexBase));
        if (s.AgentId != "claude" || WeightReader.Transcript(s.Id, s.Cwd, home) is not { } path
            || Mtime(path) is not { } mtime) return new Feed(Array.Empty<Item>());
        lock (Gate)
            if (Cache.TryGetValue(path, out var hit) && hit.Mtime == mtime) return hit.Feed;
        var feed = FeedOf(Tail(path));
        lock (Gate) Cache[path] = (mtime, feed);
        return feed;
    }

    internal static DateTime? Mtime(string path)
    {
        try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// The last `bytes` of the file as lines, empty ones dropped. Opened so the agent can
    /// keep appending (and even replace the file) while it is read.
    public static List<string> Tail(string path, int bytes = TailBytes)
    {
        byte[] data;
        long start;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var size = fs.Length;
            start = size > bytes ? size - bytes : 0;
            fs.Seek(start, SeekOrigin.Begin);
            using var ms = new MemoryStream();
            fs.CopyTo(ms);
            data = ms.ToArray();
        }
        catch (IOException) { return new List<string>(); }
        catch (UnauthorizedAccessException) { return new List<string>(); }
        var lines = Encoding.UTF8.GetString(data).Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
        // A read that began mid-line has a broken first line.
        if (start > 0 && lines.Count > 0) lines.RemoveAt(0);
        return lines;
    }

    // MARK: - Text helpers (Swift counts characters, not UTF-16 units)

    /// `count > n ? prefix(n - 1) + "…" : self`.
    internal static string Prefixed(string s, int n) => Chars.Count(s) > n ? Chars.Prefix(s, n - 1) + "…" : s;

    /// The last `n` characters: Swift's `suffix(n)`.
    internal static string TextSuffix(string s, int n)
    {
        if (n <= 0) return "";
        var count = Chars.Count(s);
        if (count <= n) return s;
        var skip = count - n;
        var e = StringInfo.GetTextElementEnumerator(s);
        var seen = 0;
        while (e.MoveNext())
        {
            if (seen == skip) return s[e.ElementIndex..];
            seen++;
        }
        return "";
    }
}
