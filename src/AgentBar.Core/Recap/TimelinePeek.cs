using System.Globalization;
using System.Text;
using System.Text.Json;
using AgentBar.Core.Json;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Recap;

/// "What was it doing then": a point on the hero row's hour strip, answered from
/// the session's own transcript — the time, what AgentBar saw it doing, and the
/// few tool calls and words logged around that moment.
///
/// Read-only and local, like `LiveFeed`: the transcript is the file Claude Code
/// already writes, only its end is read, off the UI thread, and nothing here
/// leaves the PC. A session without a transcript answers with the time and phase.
public static class TimelinePeek
{
    /// One step out of the transcript, with the moment it was logged.
    public readonly record struct Entry(double At, LiveFeed.Item Item);

    /// How far either side of the hovered moment counts as "then".
    public const double Window = 60;
    public const int MaxItems = 3;
    /// The strip covers an hour; this much of the transcript's end covers it for
    /// any session that is not writing megabytes of its own output an hour.
    public const int TailBytes = 2 * 1024 * 1024;

    // MARK: - Pure

    /// The moment under `x` on a strip `width` wide that ends at `now` and reaches
    /// `span` back. Outside the strip clamps to its edges.
    public static double Time(double x, double width, double now, double span = SessionTimeline.Window)
    {
        if (width <= 0 || !double.IsFinite(x)) return now;
        var f = Math.Min(Math.Max(x / width, 0), 1);
        return now - span + f * span;
    }

    /// The phase AgentBar saw at `t`, or null where it saw nothing.
    public static SessionTimeline.Phase? PhaseAt(double t, IReadOnlyList<SessionTimeline.Segment> segments)
    {
        // The later segment wins a shared edge: that is when the change happened.
        for (var i = segments.Count - 1; i >= 0; i--)
            if (segments[i].Start <= t && t <= segments[i].End) return segments[i].Phase;
        return null;
    }

    public static string Word(SessionTimeline.Phase? p) => p switch
    {
        SessionTimeline.Phase.Working => "worked",
        SessionTimeline.Phase.Waiting => "waited on you",
        SessionTimeline.Phase.Failed => "failed",
        SessionTimeline.Phase.Rest => "rested",
        _ => "not seen",
    };

    /// Every tool call and said line in these transcript lines, with its time.
    /// A line with no readable timestamp is skipped, never guessed; subagents'
    /// lines are their own story and are left out. `since` skips lines before it
    /// without parsing them.
    public static List<Entry> Entries(IEnumerable<string> lines, double since = double.NegativeInfinity)
    {
        var outList = new List<Entry>();
        foreach (var line in lines)
        {
            if (!line.Contains("\"type\":\"assistant\"", StringComparison.Ordinal)
                || line.Contains("\"isSidechain\":true", StringComparison.Ordinal)) continue;
            var bytes = Encoding.UTF8.GetBytes(line);
            if (WorkSpans.ClaudeScan.Timestamp(bytes) is not { } at || at < since) continue;
            using var doc = JsonRead.Parse(bytes);
            if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object
                || JsonRead.Get(doc.RootElement, "message") is not { ValueKind: JsonValueKind.Object } message) continue;
            foreach (var block in JsonRead.ObjectArray(JsonRead.Get(message, "content")) ?? new List<JsonElement>())
            {
                switch (JsonRead.AsString(JsonRead.Get(block, "type")))
                {
                    case "text":
                        var said = LiveFeed.LastWords(JsonRead.AsString(JsonRead.Get(block, "text")) ?? "");
                        if (said.Length > 0) outList.Add(new Entry(at, new LiveFeed.Item.Said(said)));
                        break;
                    case "tool_use":
                        var name = JsonRead.AsString(JsonRead.Get(block, "name")) ?? "";
                        if (LiveFeed.Tool(name, JsonRead.Get(block, "input")) is { } item)
                            outList.Add(new Entry(at, item));
                        break;
                }
            }
        }
        return outList;
    }

    /// The entries within `window` of `t`: the `max` closest to it, told in the order
    /// they happened.
    public static List<LiveFeed.Item> Items(IReadOnlyList<Entry> entries, double t, double window = Window, int max = MaxItems) =>
        entries.Select((e, i) => (e, i))
            .Where(x => Math.Abs(x.e.At - t) <= window)
            .OrderBy(x => Math.Abs(x.e.At - t)).ThenBy(x => x.i)
            .Take(max)
            .OrderBy(x => x.i)
            .Select(x => x.e.Item)
            .ToList();

    /// The transcript lines' steps within `window` of `at`, at most three.
    public static List<LiveFeed.Item> Items(IEnumerable<string> lines, DateTimeOffset at, double window = Window) =>
        Items(Entries(lines), at.ToUnixTimeMilliseconds() / 1000.0, window);

    /// "14:32 · worked", in the person's own short time format.
    public static string Heading(double t, SessionTimeline.Phase? phase, TimeZoneInfo? zone = null, CultureInfo? culture = null)
    {
        var c = culture ?? CultureInfo.CurrentCulture;
        var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(t * 1000)), zone ?? TimeZoneInfo.Local);
        return local.ToString(c.DateTimeFormat.ShortTimePattern, c) + " · " + Word(phase);
    }

    // MARK: - Drawing numbers (TimelinePeekView), for the island

    public const double CardLineHeight = 15;
    public const double CardPad = 5;

    /// The peek card's height for `n` steps under its heading.
    public static double CardHeight(int n) => CardPad * 2 + (1 + n) * CardLineHeight;

    // MARK: - Reading

    /// Fixed entries by session id, for previews. Guarded by its own lock.
    public static Dictionary<string, List<Entry>> Preview { get; } = new(StringComparer.Ordinal);

    private sealed record Cached(string Path, DateTime Mtime, List<Entry> Entries);
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Cached> Cache = new(StringComparer.Ordinal);
    private static readonly HashSet<string> Loading = new(StringComparer.Ordinal);

    /// What is known now for this session, without touching the disk.
    public static IReadOnlyList<Entry>? CachedFor(Session s)
    {
        lock (Preview)
            if (Preview.TryGetValue(s.Id, out var fixedEntries)) return fixedEntries;
        lock (Gate) return Cache.TryGetValue(s.Id, out var c) ? c.Entries : null;
    }

    /// Re-reads the transcript's end on the thread pool when it moved since the last
    /// read. Null when there is nothing to answer with: not a Claude Code session, a
    /// read for it already running, or no transcript found. The caller marshals the
    /// result back to its UI thread. `home` and `now` are for tests.
    public static Task<IReadOnlyList<Entry>?> LoadAsync(Session s, string? home = null, double? now = null)
    {
        lock (Preview)
            if (Preview.TryGetValue(s.Id, out var fixedEntries))
                return Task.FromResult<IReadOnlyList<Entry>?>(fixedEntries);
        Cached? known;
        lock (Gate)
        {
            if (s.AgentId != "claude" || !Loading.Add(s.Id)) return Task.FromResult<IReadOnlyList<Entry>?>(null);
            known = Cache.TryGetValue(s.Id, out var k) ? k : null;
        }
        var id = s.Id;
        var cwd = s.Cwd;
        return Task.Run<IReadOnlyList<Entry>?>(() =>
        {
            Cached? result = null;
            try
            {
                if (WeightReader.Transcript(id, cwd, home) is { } path && LiveFeed.Mtime(path) is { } mtime)
                {
                    if (known is not null && known.Path == path && known.Mtime == mtime)
                    {
                        result = known;
                    }
                    else
                    {
                        var since = (now ?? Session.UnixNow()) - SessionTimeline.Window - Window;
                        result = new Cached(path, mtime, Entries(LiveFeed.Tail(path, TailBytes), since));
                    }
                }
            }
            finally
            {
                lock (Gate)
                {
                    Loading.Remove(id);
                    if (result is not null) Cache[id] = result;
                }
            }
            return result?.Entries;
        });
    }
}
