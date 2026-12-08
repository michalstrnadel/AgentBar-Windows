using System.Text;
using System.Text.Json;
using AgentBar.Core.Json;
using AgentBar.Core.Text;

namespace AgentBar.Core.Sessions;

/// When an agent was actually working — not how long its session was open.
///
/// A session's own span is the wrong number for "agent time": a Claude Code window left
/// open from morning to night is one session of fourteen hours, nearly all of it waiting
/// at the prompt. Summed over three such windows that is a 52-hour day. What counts is
/// the stretches in which the agent was doing something.
///
/// Two sources, in order of trust:
/// - **Claude Code's transcript**, which stamps every prompt, every assistant step and
///   every tool result. A turn runs from a prompt to the last step before the next
///   prompt, and a silence longer than `MaxGap` inside it ends the stretch — an agent
///   waiting twenty minutes on a permission is not working for them. It also says when
///   *you* were active: every prompt you typed has its time.
/// - **What AgentBar saw**: the stretches a row spent in thinking or tool, recorded by
///   `HistoryStore` as they happen. For every agent, but only from the moment AgentBar
///   started watching that session.
///
/// A session with neither has no time at all, and the recap says so rather than
/// borrowing the session's span.
public static class WorkSpans
{
    public readonly record struct Span(double Start, double End)
    {
        public double Seconds => Math.Max(0, End - Start);
    }

    public sealed class Read
    {
        public List<Span> Spans { get; set; } = new();
        /// When the person typed a prompt.
        public List<double> Prompts { get; set; } = new();
        /// How many times the session called each tool (`Bash`, `Edit`, …) — the
        /// receipt's "214 tool calls: 88 Bash, 61 Edit". The session's own thread only.
        public Dictionary<string, int> Tools { get; set; } = new(StringComparer.Ordinal);
        /// Every file it edited, and when: the absolute path an Edit, Write, MultiEdit
        /// or NotebookEdit call named. What `Flyby` crosses.
        public List<Edit> Edits { get; set; } = new();

        public Read Copy() => new()
        {
            Spans = new(Spans), Prompts = new(Prompts),
            Tools = new(Tools, StringComparer.Ordinal), Edits = new(Edits),
        };
    }

    /// One file edit: when, and the absolute path as the tool call spelled it.
    public readonly record struct Edit(double Ts, string Path);

    /// The tools whose input names a file they change.
    public static readonly IReadOnlySet<string> EditTools =
        new HashSet<string>(StringComparer.Ordinal) { "Edit", "Write", "MultiEdit", "NotebookEdit" };
    /// A session keeps at most this many edits for the recap: enough for a day of
    /// crossings, and a bounded cost for a transcript that rewrote one file all day.
    public const int MaxEdits = 2_000;

    /// Inside a turn, a silence longer than this is waiting, not work.
    public const double MaxGap = 5 * 60;
    /// Two stretches closer than this are one.
    public const double JoinGap = 20;

    // MARK: - Claude Code's transcript

    /// The stretches and prompts in a transcript's lines. Pure.
    public static Read Claude(IEnumerable<string> lines)
    {
        var scan = new ClaudeScan();
        foreach (var line in lines) scan.Feed(Encoding.UTF8.GetBytes(line));
        return scan.Result;
    }

    /// Reads a transcript one line at a time, in bytes.
    ///
    /// A long Claude Code session leaves a transcript of a hundred megabytes and more,
    /// nearly all of it tool output inside assistant lines. Decoding all of that as one
    /// string and then every line as JSON made opening Your Day take eighteen seconds on
    /// a working machine, with a blank card for all of them. So a line is first looked at
    /// as bytes: only the top-level keys matter — `type`, `timestamp`, `isSidechain` — and
    /// those are found by searching for their exact, unescaped spelling, which text inside
    /// a JSON string can never have (its quotes are escaped). Only a user line that is not
    /// a tool result — a prompt, which is small — is parsed whole, because whether it
    /// counts as typed depends on its content.
    ///
    /// The state survives between calls, so a transcript that grew since the last read
    /// is read from where it stopped (`Claude(sessionId, cwd)`).
    public sealed class ClaudeScan
    {
        private readonly Read _out = new();
        private Span? _open;

        public Read Result
        {
            get
            {
                var r = _out.Copy();
                if (_open is { } s && s.End > s.Start) r.Spans.Add(s);
                r.Spans = Joined(r.Spans);
                return r;
            }
        }

        private void Close()
        {
            if (_open is { } s && s.End > s.Start) _out.Spans.Add(s);
            _open = null;
        }

        public void Feed(ReadOnlySpan<byte> line)
        {
            if (Timestamp(line) is not { } at) return;
            var isUser = line.IndexOf(TypeUser) >= 0;
            if (!isUser && line.IndexOf(TypeAssistant) < 0) return;
            if (line.IndexOf(Sidechain) >= 0) return;
            if (!isUser) Tally(line, at);
            if (isUser && line.IndexOf(ToolResult) < 0 && IsTypedPrompt(line))
            {
                Close();
                _out.Prompts.Add(at);
                _open = new Span(at, at);
                return;
            }
            // A step of the turn: an assistant line or a tool result.
            if (_open is not { } s) return;
            if (at - s.End > MaxGap)
            {
                Close();
                s = new Span(at, at);
            }
            _open = s with { End = Math.Max(s.End, at) };
        }

        /// The tool calls in an assistant line, counted by name, and the files the
        /// editing ones name. Bytes only, like the rest of the scan: the keys are found
        /// by their unescaped spelling, which no JSON string value can contain, and only
        /// a path is decoded — as the small JSON string it is.
        private void Tally(ReadOnlySpan<byte> line, double at)
        {
            var from = 0;
            while (from < line.Length)
            {
                var hit = line[from..].IndexOf(ToolUse);
                if (hit < 0) break;
                var after = from + hit + ToolUse.Length;
                from = after;
                // `name` follows `type` and `id` in the same object: a short way on.
                var window = line[after..Math.Min(line.Length, after + 160)];
                var name = StringValue(window, NameKey);
                if (string.IsNullOrEmpty(name) || Chars.Count(name) > 64) continue;
                _out.Tools[name] = _out.Tools.GetValueOrDefault(name) + 1;
                if (!EditTools.Contains(name) || _out.Edits.Count >= MaxEdits) continue;
                // The input's own keys, up to the next tool call in the line.
                var nextRel = line[after..].IndexOf(ToolUse);
                var next = nextRel < 0 ? line.Length : after + nextRel;
                var input = line[after..next];
                var path = StringValue(input, FilePathKey) ?? StringValue(input, NotebookPathKey);
                if (path is not null && PathText.IsAbsolute(path) && Chars.Count(path) <= 1_024)
                    _out.Edits.Add(new Edit(at, path));
            }
        }

        /// The string after `key` (which ends in its opening quote), decoded; null when
        /// the key is not there or its value does not close.
        public static string? StringValue(ReadOnlySpan<byte> hay, ReadOnlySpan<byte> key)
        {
            var hit = hay.IndexOf(key);
            if (hit < 0) return null;
            var start = hit + key.Length;
            var end = start;
            var escaped = false;
            while (end < hay.Length)
            {
                var c = hay[end];
                if (escaped) escaped = false;
                else if (c == (byte)'\\') escaped = true;
                else if (c == (byte)'"') break;
                end++;
            }
            if (end >= hay.Length) return null;
            var raw = new byte[end - start + 2];
            raw[0] = (byte)'"';
            hay[start..end].CopyTo(raw.AsSpan(1));
            raw[^1] = (byte)'"';
            try { return JsonSerializer.Deserialize<string>(raw); }
            catch (JsonException) { return null; }
        }

        private static ReadOnlySpan<byte> ToolUse => "\"type\":\"tool_use\""u8;
        private static ReadOnlySpan<byte> NameKey => "\"name\":\""u8;
        private static ReadOnlySpan<byte> FilePathKey => "\"file_path\":\""u8;
        private static ReadOnlySpan<byte> NotebookPathKey => "\"notebook_path\":\""u8;
        private static ReadOnlySpan<byte> TypeUser => "\"type\":\"user\""u8;
        private static ReadOnlySpan<byte> TypeAssistant => "\"type\":\"assistant\""u8;
        private static ReadOnlySpan<byte> Sidechain => "\"isSidechain\":true"u8;
        private static ReadOnlySpan<byte> ToolResult => "\"type\":\"tool_result\""u8;
        private static ReadOnlySpan<byte> StampKey => "\"timestamp\":\""u8;

        /// The line's own timestamp: the last one in it, because the top-level key comes
        /// after `message`, where a tool's input could carry a key of the same name.
        public static double? Timestamp(ReadOnlySpan<byte> line)
        {
            var hit = line.LastIndexOf(StampKey);
            if (hit < 0) return null;
            var valueStart = hit + StampKey.Length;
            var end = valueStart;
            while (end < line.Length && line[end] != (byte)'"' && end - valueStart < 40) end++;
            if (end >= line.Length || end <= valueStart) return null;
            return Iso(line[valueStart..end]);
        }

        /// `2026-10-07T10:00:20.123Z`, the shape Claude Code writes, without a formatter;
        /// anything else goes to the formatter.
        public static double? Iso(ReadOnlySpan<byte> b)
        {
            if (b.Length >= 20 && b[4] == 45 && b[7] == 45 && b[10] == 84 && b[13] == 58 && b[16] == 58
                && b[^1] == 90
                && Num(b, 0, 4) is { } y && Num(b, 5, 7) is { } mo && Num(b, 8, 10) is { } d
                && Num(b, 11, 13) is { } h && Num(b, 14, 16) is { } mi && Num(b, 17, 19) is { } sec
                && mo is >= 1 and <= 12 && d is >= 1 and <= 31)
            {
                var frac = 0.0;
                if (b.Length > 21 && b[19] == 46 && Num(b, 20, b.Length - 1) is { } f)
                    frac = f / Math.Pow(10, b.Length - 21);
                // Days from the civil date (Howard Hinnant's algorithm), in UTC.
                var yy = mo <= 2 ? y - 1 : y;
                var era = (yy >= 0 ? yy : yy - 399) / 400;
                var yoe = yy - era * 400;
                var mp = (mo + 9) % 12;
                var doy = (153 * mp + 2) / 5 + d - 1;
                var doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
                var days = era * 146_097 + doe - 719_468;
                return days * 86_400 + h * 3_600 + mi * 60 + sec + frac;
            }
            string s;
            try { s = new UTF8Encoding(false, true).GetString(b); }
            catch (DecoderFallbackException) { return null; }
            return WeightReader.ParseISOSeconds(s);
        }

        private static long? Num(ReadOnlySpan<byte> b, int from, int to)
        {
            long v = 0;
            for (var i = from; i < to; i++)
            {
                var c = b[i];
                if (c < 48 || c > 57) return null;
                v = v * 10 + (c - 48);
                if (v > 1_000_000_000_000_000L) return null;
            }
            return v;
        }

        /// A user line that is not a tool result: typed, unless it is meta or has no
        /// text or image in it.
        public static bool IsTypedPrompt(ReadOnlySpan<byte> line)
        {
            using var doc = JsonRead.Parse(line.ToArray());
            if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            var o = doc.RootElement;
            if (JsonRead.AsBool(JsonRead.Get(o, "isMeta")) == true) return false;
            return IsPrompt(JsonRead.Get(o, "message"));
        }
    }

    /// A prompt the person typed, as opposed to a tool result fed back in.
    private static bool IsPrompt(JsonElement? message)
    {
        if (message is not { ValueKind: JsonValueKind.Object } m) return false;
        var content = JsonRead.Get(m, "content");
        if (JsonRead.AsString(content) is { } s) return s.Length > 0;
        if (JsonRead.ObjectArray(content) is not { } parts) return false;
        return !parts.Any(p => JsonRead.Str(p, "type") == "tool_result")
            && parts.Any(p => JsonRead.Str(p, "type") is "text" or "image");
    }

    private sealed class CacheEntry
    {
        public long Size;
        public DateTime Mtime;
        /// Bytes consumed: the end of the last complete line.
        public long Offset;
        public ClaudeScan Scan = new();
    }

    private static readonly object CacheLock = new();
    private static readonly Dictionary<string, CacheEntry> Cache = new();

    /// A Claude session's stretches, from its transcript. Memoised on the file's size
    /// and time, and a transcript that only grew — they are append-only — is read from
    /// where the last read stopped, so reopening Your Day while a long session runs costs
    /// the new lines, not the whole file. Blocking file I/O: off the UI thread.
    public static Read? Claude(string sessionId, string cwd, string? home = null)
    {
        if (WeightReader.Transcript(sessionId, cwd, home) is not { } path) return null;
        FileInfo info;
        try { info = new FileInfo(path); if (!info.Exists) return null; }
        catch (IOException) { return null; }
        var size = info.Length;
        var mtime = info.LastWriteTimeUtc;
        lock (CacheLock)
        {
            Cache.TryGetValue(path, out var cached);
            if (cached is not null && cached.Size == size && cached.Mtime == mtime) return cached.Scan.Result;
            var entry = cached is not null && size >= cached.Offset ? cached : new CacheEntry();   // grew: resume
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                fs.Seek(entry.Offset, SeekOrigin.Begin);
                // In chunks, so a hundred-megabyte file is never one allocation.
                var carry = new List<byte>();
                var chunk = new byte[4 << 20];
                int n;
                while ((n = fs.Read(chunk, 0, chunk.Length)) > 0)
                {
                    carry.AddRange(new ArraySegment<byte>(chunk, 0, n));
                    var buf = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(carry);
                    var lineStart = 0;
                    while (lineStart < buf.Length)
                    {
                        var nl = buf[lineStart..].IndexOf((byte)'\n');
                        if (nl < 0) break;
                        if (nl > 0) entry.Scan.Feed(buf.Slice(lineStart, nl));
                        lineStart += nl + 1;
                    }
                    entry.Offset += lineStart;
                    if (lineStart > 0) carry.RemoveRange(0, lineStart);
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            // A last line without its newline yet is read next time, once it is whole.
            entry.Size = size;
            entry.Mtime = mtime;
            Cache[path] = entry;
            return entry.Scan.Result;
        }
    }

    // MARK: - Shared

    /// Sorted, with overlapping or nearly touching stretches made one.
    public static List<Span> Joined(IEnumerable<Span> spans, double gap = JoinGap)
    {
        var outp = new List<Span>();
        foreach (var s in spans.OrderBy(s => s.Start))
        {
            if (s.End <= s.Start) continue;
            if (outp.Count > 0 && s.Start - outp[^1].End <= gap)
                outp[^1] = outp[^1] with { End = Math.Max(outp[^1].End, s.End) };
            else
                outp.Add(s);
        }
        return outp;
    }

    /// The part of each stretch inside `[from, to]`.
    public static List<Span> Clipped(IEnumerable<Span> spans, double from, double to) =>
        spans.Select(s => new Span(Math.Max(s.Start, from), Math.Min(s.End, to)))
             .Where(s => s.End > s.Start).ToList();

    /// For the history line: `[[start, end], …]` in whole seconds.
    public static List<long[]> Json(IEnumerable<Span> spans) =>
        spans.Select(s => new[] { (long)s.Start, (long)s.End }).ToList();

    /// The spans in a history line's `spans`, or null when it is not a list.
    public static List<Span>? SpansFromJson(JsonElement? any)
    {
        if (!JsonRead.IsArray(any)) return null;
        var outp = new List<Span>();
        foreach (var r in JsonRead.Array(any))
        {
            if (r.ValueKind != JsonValueKind.Array) return null;   // `as? [[Any]]` fails whole
            var pair = JsonRead.Array(r);
            if (pair.Count != 2 || JsonRead.AsNSNumber(pair[0]) is not { } a
                || JsonRead.AsNSNumber(pair[1]) is not { } b || b < a) continue;
            outp.Add(new Span(a, b));
        }
        return outp;
    }
}
