using AgentBar.Core.Sessions;

namespace AgentBar.Core.Recap;

/// What each session has been doing lately — working, waiting on you, finished —
/// as AgentBar saw it, for the thin strip under the island's first row. Only what
/// was seen while the app ran: a session's first minutes before that are blank,
/// never guessed.
///
/// Pure bookkeeping, fed from the store's ticks: a new segment starts only when
/// the phase changes, so a session that works for an hour is one segment.
/// Thread-safe: the store's pass writes, the surfaces read.
public sealed class SessionTimeline
{
    public static SessionTimeline Shared { get; } = new();

    public enum Phase { Working, Waiting, Failed, Rest }

    public static Phase PhaseOf(SessionState s) => s switch
    {
        SessionState.Thinking or SessionState.Tool => Phase.Working,
        SessionState.Permission or SessionState.Question => Phase.Waiting,
        SessionState.Error => Phase.Failed,
        _ => Phase.Rest,
    };

    public readonly record struct Segment(Phase Phase, double Start, double End);

    /// How far back the strip reaches.
    public const double Window = 60 * 60;
    public const int MaxSegments = 200;

    private readonly object _gate = new();
    private readonly Dictionary<string, List<Segment>> _segments = new(StringComparer.Ordinal);

    /// A snapshot of every session's segments.
    public IReadOnlyDictionary<string, IReadOnlyList<Segment>> Segments
    {
        get
        {
            lock (_gate)
                return _segments.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<Segment>)kv.Value.ToList(), StringComparer.Ordinal);
        }
    }

    public void Observe(IEnumerable<Session> sessions, double? now = null)
    {
        var t = now ?? Session.UnixNow();
        lock (_gate)
        {
            var live = new HashSet<string>(StringComparer.Ordinal);
            foreach (var s in sessions)
            {
                live.Add(s.Id);
                var phase = s.HeldByMod ? Phase.Waiting : PhaseOf(s.State);
                var list = _segments.TryGetValue(s.Id, out var l) ? l : new List<Segment>();
                if (list.Count > 0 && list[^1].Phase == phase)
                {
                    list[^1] = list[^1] with { End = t };
                }
                else
                {
                    if (list.Count > 0) list[^1] = list[^1] with { End = t };
                    list.Add(new Segment(phase, t, t));
                }
                list.RemoveAll(x => x.End < t - Window);
                if (list.Count > MaxSegments) list.RemoveRange(0, list.Count - MaxSegments);
                _segments[s.Id] = list;
            }
            foreach (var id in _segments.Keys.Where(k => !live.Contains(k)).ToList()) _segments.Remove(id);
        }
    }

    /// The segments inside the window ending `now`, clipped to it.
    /// The last segment is still going: the store only calls `Observe` when a
    /// session changes, so a session that works steadily for an hour would
    /// otherwise end its strip at its last change.
    public IReadOnlyList<Segment> Strip(string session, double? now = null)
    {
        var t = now ?? Session.UnixNow();
        List<Segment> list;
        lock (_gate) list = _segments.TryGetValue(session, out var l) ? l.ToList() : new List<Segment>();
        if (list.Count > 0 && list[^1].End < t) list[^1] = list[^1] with { End = t };
        return Clip(list, t);
    }

    public static List<Segment> Clip(IEnumerable<Segment> list, double now)
    {
        var from = now - Window;
        return list.Where(s => s.End >= from)
            .Select(s => new Segment(s.Phase, Math.Max(s.Start, from), Math.Min(s.End, now)))
            .ToList();
    }

    /// Worth drawing: something other than one long rest, over at least a minute.
    public static bool WorthShowing(IReadOnlyList<Segment> list)
    {
        if (list.Count == 0 || list[^1].End - list[0].Start < 60) return false;
        return list.Any(s => s.Phase != Phase.Rest);
    }

    /// "worked 34m · waited on you 6m" over the window, for the strip's tooltip.
    public static string Summary(IReadOnlyList<Segment> list)
    {
        int Total(Phase p) => (int)(list.Where(s => s.Phase == p).Sum(s => s.End - s.Start) / 60);
        var parts = new List<string> { $"last hour: worked {Total(Phase.Working)}m" };
        var w = Total(Phase.Waiting);
        if (w > 0) parts.Add($"waited on you {w}m");
        if (list.Any(s => s.Phase == Phase.Failed)) parts.Add("failed once or more");
        return string.Join(" · ", parts);
    }

    // MARK: - Drawing numbers (TimelineStripView), for the island

    /// The strip view is this tall; the strip fills `StripRest` of it at the bottom and
    /// all of it under the pointer. The row lays it out with no spacing above, so the
    /// row is exactly as tall as with a 3-point strip and the usual gap.
    public const double StripHeight = 6;
    public const double StripRest = 3;
    /// The empty band behind the segments: white at 6%.
    public const uint TrackColor = 0x0FFFFFFF;
    /// The hover hairline.
    public const uint HairlineColor = 0xFFFFFFFF;

    /// A segment's fill (0xAARRGGBB): worked white 60%, waited the state dots' amber,
    /// failed red, rested white 14%.
    public static uint Color(Phase p) => p switch
    {
        Phase.Working => 0x99FFFFFF,
        Phase.Waiting => CollisionMarker.Amber,
        Phase.Failed => 0xFFFF453A, // macOS systemRed, dark appearance
        _ => 0x24FFFFFF,
    };

    /// One drawn bar: x and width across a strip `width` wide.
    public readonly record struct Bar(Phase Phase, double X, double Width);

    /// Where each segment lands on a strip `width` wide that ends at `now`: at least a
    /// pixel wide, so a short wait still shows.
    public static List<Bar> Bars(IReadOnlyList<Segment> segments, double now, double width)
    {
        var from = now - Window;
        return segments.Select(s =>
        {
            var x0 = (s.Start - from) / Window * width;
            var x1 = (s.End - from) / Window * width;
            return new Bar(s.Phase, x0, Math.Max(1, x1 - x0));
        }).ToList();
    }

    /// The hover hairline's x on a strip `width` wide, kept inside it.
    public static double HairlineX(double x, double width) =>
        Math.Min(Math.Max(0, Math.Round(x, MidpointRounding.AwayFromZero) - 0.5), width - 1);
}
