using AgentBar.Core.Sessions;

namespace AgentBar.Core.Surfaces;

/// How fast a session is going, so the mascot can go at the same pace: a session
/// firing off a tool every few seconds plays its loop quicker, one that changes
/// state twice a minute plays it slower, and one that has said nothing for
/// `StallsAfter` while it is meant to be working is stalled. Information, not
/// ornament — which is why it reaches the tray too: the mark moves only while a
/// session works, and how fast it moves is now something the session said rather
/// than a constant.
///
/// Pure, like `MascotPersonality.Celebrations`: every store tick is handed in with
/// its clock, so the whole of it can be read and tested without a timer.
public sealed class Tempo
{
    /// The span edges are counted over.
    public const double Window = 60;
    /// Edges a minute at which a loop plays at its own speed.
    public const double Natural = 8.0;
    /// Edges a minute at which it reaches `RangeUpper`.
    public const double Busy = 20.0;
    public const double RangeLower = 0.6;
    public const double RangeUpper = 1.6;
    public const double StallsAfter = 90;
    /// A session seen for less than this is measured over this much, so the first
    /// edge after launch does not read as sixty a minute.
    public const double Shortest = 15;

    public readonly record struct Sample(string Id, SessionState State, string Label);

    private Dictionary<string, (SessionState State, string Label)> _last = new();
    private Dictionary<string, List<double>> _edges = new();
    private Dictionary<string, double> _lastEdge = new();
    private Dictionary<string, double> _firstSeen = new();
    private HashSet<string> _working = new();

    /// One store tick. An edge is a change of state or label: a tool starting, a
    /// tool's result coming back, a new prompt.
    public void Observe(IEnumerable<Sample> samples, double now)
    {
        var list = samples.ToList();
        foreach (var s in list)
        {
            if (_last.TryGetValue(s.Id, out var prev))
            {
                if (prev.State != s.State || prev.Label != s.Label)
                {
                    if (!_edges.TryGetValue(s.Id, out var e)) _edges[s.Id] = e = new List<double>();
                    e.Add(now);
                    _lastEdge[s.Id] = now;
                }
            }
            else
            {
                _firstSeen[s.Id] = now;
                _lastEdge[s.Id] = now;
            }
            _last[s.Id] = (s.State, s.Label);
            if (_edges.TryGetValue(s.Id, out var edges)) edges.RemoveAll(t => !(now - t < Window));
            if (s.State.IsWorking()) _working.Add(s.Id); else _working.Remove(s.Id);
        }
        var live = list.Select(s => s.Id).ToHashSet();
        _last = _last.Where(kv => live.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
        _edges = _edges.Where(kv => live.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
        _lastEdge = _lastEdge.Where(kv => live.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
        _firstSeen = _firstSeen.Where(kv => live.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
        _working.IntersectWith(live);
    }

    /// Edges a minute, over the window or over as long as the session has been seen.
    public double Rate(string id, double now)
    {
        var n = _edges.TryGetValue(id, out var e) ? e.Count(t => now - t < Window) : 0;
        var seen = now - (_firstSeen.TryGetValue(id, out var f) ? f : now);
        return n * 60.0 / Math.Min(Window, Math.Max(Shortest, seen));
    }

    /// What the loop's speed is multiplied by: `RangeLower` with nothing happening, 1
    /// at `Natural`, `RangeUpper` from `Busy` up.
    public double Multiplier(string id, double now) => MultiplierFor(Rate(id, now));

    public static double MultiplierFor(double rate)
    {
        var r = Math.Max(0, rate);
        if (r <= Natural) return RangeLower + (1 - RangeLower) * r / Natural;
        return Math.Min(RangeUpper, 1 + (RangeUpper - 1) * (r - Natural) / (Busy - Natural));
    }

    /// Working, and nothing has changed for `StallsAfter`.
    public bool Stalled(string id, double now)
    {
        if (!_working.Contains(id) || !_lastEdge.TryGetValue(id, out var at)) return false;
        return now - at >= StallsAfter;
    }
}
