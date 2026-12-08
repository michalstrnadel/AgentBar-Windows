namespace AgentBar.Core.Mascot;

/// The working loop on screen, one frame per tick. A plain loop goes round and
/// round; a reel with a `next` asks what it should be playing only when the loop
/// on screen has played to its end. A Claude session hops between thinking and a
/// tool several times a second, and a scene cut on every hop would be a flicker
/// rather than a picture — so each scene plays whole, and the cut lands on its
/// last frame.
///
/// Generic over the frame type so Core never sees a bitmap: the WPF side plays
/// `ImageSource`s through it, the tests play plain objects.
public sealed class MascotReel<TFrame> where TFrame : class
{
    /// What is playing. A caller asking for the same key again keeps this reel
    /// and its place instead of starting over.
    public object Key { get; }
    private IReadOnlyList<TFrame> _frames;
    private readonly Func<IReadOnlyList<TFrame>>? _next;
    public int Index { get; private set; }

    public MascotReel(object key, IReadOnlyList<TFrame> frames, Func<IReadOnlyList<TFrame>>? next = null)
    {
        Key = key;
        _frames = frames;
        _next = next;
    }

    public TFrame? Current => _frames.Count == 0 ? null : _frames[Index];

    public TFrame? Advance()
    {
        if (_frames.Count == 0) return null;
        Index += 1;
        if (Index >= _frames.Count)
        {
            Index = 0;
            if (_next is not null)
            {
                var upcoming = _next();
                if (upcoming.Count > 0) _frames = upcoming;
            }
        }
        return _frames[Index];
    }
}
