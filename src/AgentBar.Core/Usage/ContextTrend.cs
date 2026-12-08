using AgentBar.Core.Sessions;

namespace AgentBar.Core.Usage;

/// Whether a Claude Code (or Codex) session is about to auto-compact, from how its
/// context grew over the turns AgentBar watched.
///
/// **The measure is turns, not minutes.** Context grows when the agent reads,
/// writes and answers, and a turn is the unit in which that happens: a session
/// that sits waiting on you for an hour adds nothing, so a clock would forecast
/// a compaction that never comes. A turn is counted where the agent says one
/// ends (the row going from working to done/idle/failed); its figure is the last
/// percent reported before the next turn began, so a measurement that lands a
/// second after `done` still belongs to the turn it measured.
///
/// **The rule.** Growth per turn is the mean of the last `Window` turn-to-turn
/// changes; at least `MinIncreases` of them must be real increases, or there is
/// no forecast — say nothing rather than guess. The forecast speaks only at
/// `ContextGauge.ShowFrom` (70%) and up, and only when that pace reaches
/// `CompactsAt` within `Horizon` turns.
///
/// **Any drop resets the history.** Context only shrinks when Claude Code
/// compacted or the person ran `/clear`; what came before says nothing about the
/// conversation that follows.
///
/// **Where it compacts is an assumption.** The mod reports `context.percent` and
/// nothing about the auto-compact point, and Claude Code does not publish it as a
/// number (it keeps a reserve that has changed between versions). `CompactsAt` is
/// 90%: a margin under 100% on the early side, so the warning comes a turn too
/// soon rather than a turn too late. If the mod ever reports the threshold, it
/// should replace this constant.
///
/// Fed from the store's ticks, like `SessionTimeline`; only what was seen while the
/// app ran counts. Thread-safe: the store's pass and the surfaces may call from
/// different threads.
public sealed class ContextTrend
{
    public static ContextTrend Shared { get; } = new();

    /// Assumed auto-compact point, in percent of the window (see above).
    public const int CompactsAt = 90;
    /// How many turns ahead a forecast may reach.
    public const int Horizon = 3;
    /// How many turn-to-turn changes the pace is averaged over.
    public const int Window = 4;
    /// Fewer real increases than this and there is no forecast.
    public const int MinIncreases = 2;
    public const int Keep = 8;

    public readonly record struct Forecast(int Turns)
    {
        /// "compacts in about 2 turns", or "compacts soon" once at the point.
        public string Text => Turns switch
        {
            <= 0 => "compacts soon",
            1 => "compacts in about 1 turn",
            _ => $"compacts in about {Turns} turns",
        };
    }

    /// One session's history. `Ends` is the figure each watched turn ended on, oldest
    /// first; the first entry is the baseline: where the session stood when first seen
    /// or reset.
    public sealed record Track(IReadOnlyList<int> Ends, bool Resting, int Last)
    {
        public bool Equals(Track? other) =>
            other is not null && Resting == other.Resting && Last == other.Last && Ends.SequenceEqual(other.Ends);

        public override int GetHashCode() => HashCode.Combine(Resting, Last, Ends.Count);
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Track> _tracks = new(StringComparer.Ordinal);

    /// A snapshot of every session's track.
    public IReadOnlyDictionary<string, Track> Tracks
    {
        get { lock (_gate) return new Dictionary<string, Track>(_tracks, StringComparer.Ordinal); }
    }

    public void Observe(IEnumerable<Session> sessions)
    {
        lock (_gate)
        {
            var live = new HashSet<string>(StringComparer.Ordinal);
            foreach (var s in sessions)
            {
                live.Add(s.Id);
                if (s.ContextPercent is not { } p) continue;
                _tracks[s.Id] = Step(_tracks.TryGetValue(s.Id, out var t) ? t : null, p, Resting(s));
            }
            foreach (var id in _tracks.Keys.Where(k => !live.Contains(k)).ToList()) _tracks.Remove(id);
        }
    }

    public Forecast? ForecastFor(Session s)
    {
        if (s.ContextPercent is not { } p) return null;
        lock (_gate)
        {
            if (!_tracks.TryGetValue(s.Id, out var t)) return null;
            return ForecastOf(t.Ends, p);
        }
    }

    // MARK: - Pure

    public static bool Resting(Session s)
    {
        if (s.HeldByMod) return false;
        return s.State switch
        {
            SessionState.Idle or SessionState.Done or SessionState.Error => true,
            _ => false,
        };
    }

    /// One tick of one session.
    public static Track Step(Track? prior, int percent, bool resting)
    {
        // First sight, or the context shrank: a fresh baseline.
        if (prior is null || percent < prior.Last)
            return new Track(new[] { percent }, resting, percent);
        var ends = prior.Ends.ToList();
        if (resting)
        {
            // Entering rest closes a turn; while resting, a late measurement still
            // belongs to the turn that just ended.
            if (prior.Resting) ends[^1] = percent; else ends.Add(percent);
        }
        return new Track(ends.Count > Keep ? ends.Skip(ends.Count - Keep).ToList() : ends, resting, percent);
    }

    public static Forecast? ForecastOf(IReadOnlyList<int> ends, int current)
    {
        if (current < ContextGauge.ShowFrom || ends.Count < 2) return null;
        var all = new List<int>();
        for (var i = 1; i < ends.Count; i++) all.Add(ends[i] - ends[i - 1]);
        var deltas = all.Count > Window ? all.Skip(all.Count - Window).ToList() : all;
        if (deltas.Count(d => d > 0) < MinIncreases) return null;
        var perTurn = (double)deltas.Sum() / deltas.Count;
        if (perTurn <= 0) return null;
        var left = CompactsAt - current;
        var turns = left <= 0 ? 0 : (int)Math.Ceiling(left / perTurn);
        return turns <= Horizon ? new Forecast(turns) : null;
    }
}
