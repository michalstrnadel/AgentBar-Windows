namespace AgentBar.Core.Sessions;

/// Which sessions just made a comeback — a test run that went green after a red one, or
/// a pull request opened (`comeback` on the row, written by the Claude Code hook). The
/// one celebration in AgentBar that is earned rather than scheduled: a finished turn is
/// not news (CLAUDE.md, rule 2), but getting the tests back to green is.
///
/// Pure, like `MascotPersonality.Celebrations`, and only the edge: the value moving
/// forward while AgentBar watches. A row seen for the first time already carrying one is
/// history, not news — the app launching is not a comeback — and one that reaches the
/// app late (`Fresh`) is let pass. Whether it then plays is the throttle's and the
/// personality switch's to say (`IslandMascot`).
public sealed class Comeback
{
    public const double Fresh = 120;

    /// `At` is the row's `comeback`, 0 when it has none.
    public readonly record struct Sample(string Id, double At);

    private Dictionary<string, double> _seen = new(StringComparer.Ordinal);

    /// One store tick, `now` on the same clock as the rows (Unix time). The ids whose
    /// comeback is new, in the order given.
    public List<string> Observe(IEnumerable<Sample> samples, double now)
    {
        var list = samples.ToList();
        var outp = new List<string>();
        foreach (var s in list)
        {
            if (_seen.TryGetValue(s.Id, out var before) && s.At > before && now - s.At < Fresh) outp.Add(s.Id);
            _seen[s.Id] = Math.Max(_seen.GetValueOrDefault(s.Id), s.At);
        }
        var live = list.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        _seen = _seen.Where(kv => live.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        return outp;
    }
}
