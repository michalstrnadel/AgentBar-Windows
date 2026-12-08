using AgentBar.Core.Sessions;

namespace AgentBar.Core.Surfaces;

/// How full a session's context is, as a row says it: nothing at all until it is
/// worth knowing, then `ctx 82%`, amber when compaction is near and red when it is
/// imminent. Only Claude Code reports the figure, and only through the AgentBar mod
/// (`mods.d`), so a row without it says nothing rather than guessing.
///
/// Pure apart from the colours, so both surfaces — the island's chip and the menu
/// row's suffix — read the same thresholds and cannot disagree about them.
public static class ContextGauge
{
    public enum Level { Hidden, Notice, High, Critical }

    /// Below this the number is noise: every session has some context in use.
    public const int ShowFrom = 70;
    public const int HighFrom = 85;
    public const int CriticalFrom = 95;

    /// A forecast (`ContextTrend`) lifts a quiet figure to amber: a compaction a couple
    /// of turns out is worth a glance even at 76%. It never makes red.
    public static Level LevelOf(int? percent, ContextTrend.Forecast? forecast = null)
    {
        if (percent is not { } p || p < ShowFrom) return Level.Hidden;
        if (p >= CriticalFrom) return Level.Critical;
        if (p >= HighFrom || forecast is not null) return Level.High;
        return Level.Notice;
    }

    /// "ctx 82%", or null when the row should say nothing.
    public static string? Text(int? percent)
        => percent is { } p && LevelOf(p) != Level.Hidden ? $"ctx {p}%" : null;

    /// The figure with its forecast, for a tooltip: "ctx 84% · compacts in about 2
    /// turns". Just the figure when there is no forecast.
    public static string? Detail(int? percent, ContextTrend.Forecast? forecast)
        => Text(percent) is { } t ? (forecast is { } f ? $"{t} · {f.Text}" : t) : null;

    /// The words a screen reader gets for the same fact.
    public static string? Spoken(int? percent, ContextTrend.Forecast? forecast = null)
        => percent is { } p && LevelOf(p) != Level.Hidden
            ? $"context {p}% full" + (forecast is { } f ? $", {f.Text}" : "")
            : null;

    /// The island's dark surface, ARGB. `Notice` is the same quiet white the model chip
    /// uses; the other two borrow the state dots' amber and red, so "context is running
    /// out" reads in the same colours as "look at this".
    public static uint IslandTint(Level level) => level switch
    {
        Level.High => Palette.AmberDot,
        Level.Critical => Palette.SoftRed,
        _ => Palette.White(0.85),
    };

    /// The menu's system surface: null means "the caller's fallback colour".
    public static uint? MenuColor(Level level) => level switch
    {
        Level.High => Palette.SystemOrange,
        Level.Critical => Palette.SystemRed,
        _ => null,
    };
}

/// Whether a Claude Code session is about to auto-compact, from how its context grew
/// over the turns AgentBar watched.
///
/// **The measure is turns, not minutes.** Context grows when the agent reads, writes
/// and answers, and a turn is the unit in which that happens: a session that sits
/// waiting on you for an hour adds nothing, so a clock would forecast a compaction that
/// never comes. A turn is counted where Claude Code says one ends (the row going from
/// working to done/idle/failed); its figure is the last percent the mod reported before
/// the next turn began.
///
/// **The rule.** Growth per turn is the mean of the last `Window` turn-to-turn changes;
/// at least `MinIncreases` of them must be real increases, or there is no forecast. The
/// forecast speaks only at `ContextGauge.ShowFrom` and up, and only when that pace
/// reaches `CompactsAt` within `Horizon` turns.
///
/// **Any drop resets the history.** Context only shrinks when Claude Code compacted or
/// the person ran `/clear`.
///
/// **Where it compacts is an assumption.** `CompactsAt` is 90%: a margin under 100% on
/// the early side, so the warning comes a turn too soon rather than a turn too late.
///
/// Fed from the store's ticks, like `SessionTimeline`; only what was seen while the app
/// ran counts.
public sealed class ContextTrend
{
    public static ContextTrend Shared { get; } = new();

    public const int CompactsAt = 90;
    public const int Horizon = 3;
    public const int Window = 4;
    public const int MinIncreases = 2;
    public const int Keep = 8;

    public sealed record Forecast(int Turns)
    {
        /// "compacts in about 2 turns", or "compacts soon" once at the point.
        public string Text => Turns switch
        {
            <= 0 => "compacts soon",
            1 => "compacts in about 1 turn",
            _ => $"compacts in about {Turns} turns",
        };
    }

    public sealed record Track(IReadOnlyList<int> Ends, bool Resting, int Last);

    private readonly Dictionary<string, Track> _tracks = new();
    private readonly object _lock = new();
    public IReadOnlyDictionary<string, Track> Tracks { get { lock (_lock) return new Dictionary<string, Track>(_tracks); } }

    public void Observe(IReadOnlyList<Session> sessions)
    {
        lock (_lock)
        {
            var live = new HashSet<string>();
            foreach (var s in sessions)
            {
                live.Add(s.Id);
                if (s.ContextPercent is not { } p) continue;
                _tracks[s.Id] = Step(_tracks.GetValueOrDefault(s.Id), p, Resting(s));
            }
            foreach (var id in _tracks.Keys.Where(k => !live.Contains(k)).ToList()) _tracks.Remove(id);
        }
    }

    public Forecast? ForecastFor(Session s)
    {
        lock (_lock)
        {
            if (s.ContextPercent is not { } p || !_tracks.TryGetValue(s.Id, out var t)) return null;
            return ForecastOf(t.Ends, p);
        }
    }

    // MARK: - Pure

    public static bool Resting(Session s)
    {
        if (s.HeldByMod) return false;
        return s.State is SessionState.Idle or SessionState.Done or SessionState.Error;
    }

    /// One tick of one session.
    public static Track Step(Track? prior, int percent, bool resting)
    {
        // First sight, or the context shrank: a fresh baseline.
        if (prior is null || percent < prior.Last) return new Track(new[] { percent }, resting, percent);
        var ends = prior.Ends.ToList();
        if (resting)
        {
            // Entering rest closes a turn; while resting, a late measurement still
            // belongs to the turn that just ended.
            if (prior.Resting) ends[^1] = percent; else ends.Add(percent);
        }
        if (ends.Count > Keep) ends = ends.Skip(ends.Count - Keep).ToList();
        return new Track(ends, resting, percent);
    }

    public static Forecast? ForecastOf(IReadOnlyList<int> ends, int current)
    {
        if (current < ContextGauge.ShowFrom || ends.Count < 2) return null;
        var deltas = ends.Zip(ends.Skip(1), (a, b) => b - a).ToList();
        if (deltas.Count > Window) deltas = deltas.Skip(deltas.Count - Window).ToList();
        if (deltas.Count(d => d > 0) < MinIncreases) return null;
        var perTurn = (double)deltas.Sum() / deltas.Count;
        if (!(perTurn > 0)) return null;
        var left = CompactsAt - current;
        var turns = left <= 0 ? 0 : (int)Math.Ceiling(left / perTurn);
        return turns <= Horizon ? new Forecast(turns) : null;
    }
}

/// What each session has been doing lately — working, waiting on you, finished — as
/// AgentBar saw it, for the thin strip under the island's first row. Only what was seen
/// while the app ran: a session's first minutes before that are blank, never guessed.
///
/// Pure bookkeeping, fed from the store's ticks: a new segment starts only when the
/// phase changes, so a session that works for an hour is one segment.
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

    public sealed record Segment(Phase Phase, double Start, double End);

    /// How far back the strip reaches.
    public const double Window = 60 * 60;
    public const int MaxSegments = 200;

    private readonly Dictionary<string, List<Segment>> _segments = new();
    private readonly object _lock = new();

    public void Observe(IReadOnlyList<Session> sessions, double? now = null)
    {
        var t = now ?? Session.UnixNow();
        lock (_lock)
        {
            var live = new HashSet<string>();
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

    /// The segments inside the window ending `now`, clipped to it. The last segment is
    /// still going: the store only calls `Observe` when a session changes, so a session
    /// that works steadily for an hour would otherwise end its strip at its last change.
    public IReadOnlyList<Segment> Strip(string session, double? now = null)
    {
        var t = now ?? Session.UnixNow();
        List<Segment> list;
        lock (_lock) list = _segments.TryGetValue(session, out var l) ? l.ToList() : new List<Segment>();
        if (list.Count > 0 && list[^1].End < t) list[^1] = list[^1] with { End = t };
        return Clip(list, t);
    }

    public static IReadOnlyList<Segment> Clip(IReadOnlyList<Segment> list, double now)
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

    /// "last hour: worked 34m · waited on you 6m" over the window, for the strip's tooltip.
    public static string Summary(IReadOnlyList<Segment> list)
    {
        int Total(Phase p) => (int)(list.Where(s => s.Phase == p).Sum(s => s.End - s.Start) / 60);
        var parts = new List<string> { $"last hour: worked {Total(Phase.Working)}m" };
        var w = Total(Phase.Waiting);
        if (w > 0) parts.Add($"waited on you {w}m");
        if (list.Any(s => s.Phase == Phase.Failed)) parts.Add("failed once or more");
        return string.Join(" · ", parts);
    }
}

/// "What was it doing then": a point on the hero row's hour strip, answered with the
/// time and what AgentBar saw it doing. The pure half of macOS's `TimelinePeek`; the
/// transcript lines around that moment come from `LiveFeed`, which is not ported yet
/// (TODO: LiveFeed — read the session's transcript tail for the steps near `t`).
public static class TimelinePeek
{
    public const double Window = 60;
    public const int MaxItems = 3;

    /// The moment under `x` on a strip `width` wide that ends at `now` and reaches
    /// `span` back. Outside the strip clamps to its edges.
    public static double TimeAt(double x, double width, double now, double span = SessionTimeline.Window)
    {
        if (!(width > 0) || !double.IsFinite(x)) return now;
        var f = Math.Min(Math.Max(x / width, 0), 1);
        return now - span + f * span;
    }

    /// The phase AgentBar saw at `t`, or null where it saw nothing. The later segment
    /// wins a shared edge: that is when the change happened.
    public static SessionTimeline.Phase? PhaseAt(double t, IReadOnlyList<SessionTimeline.Segment> segments)
        => segments.LastOrDefault(s => s.Start <= t && t <= s.End)?.Phase;

    public static string Word(SessionTimeline.Phase? p) => p switch
    {
        SessionTimeline.Phase.Working => "worked",
        SessionTimeline.Phase.Waiting => "waited on you",
        SessionTimeline.Phase.Failed => "failed",
        SessionTimeline.Phase.Rest => "rested",
        _ => "not seen",
    };

    /// "14:32 · worked", in the local zone (or `zone`).
    public static string Heading(double t, SessionTimeline.Phase? phase, TimeZoneInfo? zone = null)
    {
        var at = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds((long)(t * 1000)), zone ?? TimeZoneInfo.Local);
        return at.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) + " · " + Word(phase);
    }
}
