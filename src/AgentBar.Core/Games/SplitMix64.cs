namespace AgentBar.Core.Games;

/// A small, fast, seedable generator: the games' only source of chance.
/// A value type, like the Swift original, so copying a game copies its dice.
public struct SplitMix64 : IEquatable<SplitMix64>
{
    private ulong _state;

    public SplitMix64(ulong seed) { _state = seed; }

    public ulong Next()
    {
        unchecked
        {
            _state += 0x9E3779B97F4A7C15;
            var z = _state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EB;
            return z ^ (z >> 31);
        }
    }

    /// In [0, 1).
    public double Unit() => (Next() >> 11) / (double)(1UL << 53);

    public bool Equals(SplitMix64 other) => _state == other._state;
    public override bool Equals(object? obj) => obj is SplitMix64 o && Equals(o);
    public override int GetHashCode() => _state.GetHashCode();
}
