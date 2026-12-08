namespace AgentBar.Core.Awake;

public enum KeepAwakeClockKind
{
    /// Nothing to count: working agents, a trigger, off, paused.
    None,
    /// Counts down to `End`. `From` is where the span began, for the bar; null draws no bar.
    Remaining,
    /// Counts up: "Indefinitely" has no end, so it says how long it has run.
    Elapsed,
}

public readonly record struct KeepAwakeClock(KeepAwakeClockKind Kind, DateTimeOffset End = default,
                                             DateTimeOffset? From = null, DateTimeOffset Since = default)
{
    public static KeepAwakeClock None => default;
    public static KeepAwakeClock Remaining(DateTimeOffset end, DateTimeOffset? from) =>
        new(KeepAwakeClockKind.Remaining, end, from);
    public static KeepAwakeClock Elapsed(DateTimeOffset since) => new(KeepAwakeClockKind.Elapsed, Since: since);
}

/// The line at the top of every Keep PC Awake menu and the figure beside the island's
/// cup: what is happening, and — whenever it will stop by itself — how long is left, to
/// the second.
///
/// macOS 1.48.0 to 1.52.0 said "Awake until 17:10 · 15 min left" once, in a grey row,
/// and the minutes only moved when the menu happened to be rebuilt: you picked "For 15
/// Minutes" and nothing on screen counted. This is the countdown. It is plain data — the
/// clock is a date, not a number of seconds — so a view can tick it every second without
/// asking `KeepAwake` anything, and a test can read it at any moment it likes.
public sealed record KeepAwakeStatusLine
{
    /// The headline when nothing counts, and the row's title for anything that reads
    /// titles (a test, a screen reader before the view draws).
    public string Title { get; set; } = "";
    /// The second line: what happens next.
    public string Detail { get; set; } = "";
    public KeepAwakeClock Clock { get; set; } = KeepAwakeClock.None;
    public bool On { get; set; }
    public bool Paused { get; set; }

    public static KeepAwakeStatusLine Off => new() { Title = "Off", Detail = "The PC sleeps as usual" };

    /// "12:34 left", "On for 1:02:03", or the title.
    public string Headline(DateTimeOffset now) => Clock.Kind switch
    {
        KeepAwakeClockKind.Remaining => $"{KeepAwakePolicy.Countdown((Clock.End - now).TotalSeconds)} left",
        KeepAwakeClockKind.Elapsed => $"On for {KeepAwakePolicy.Countdown(Math.Floor((now - Clock.Since).TotalSeconds))}",
        _ => Title,
    };

    /// The share of the span still to run, 1 at the start and 0 at the end; null when
    /// there is no span to draw.
    public double? RemainingFraction(DateTimeOffset now)
    {
        if (Clock.Kind != KeepAwakeClockKind.Remaining || Clock.From is not { } from) return null;
        var total = (Clock.End - from).TotalSeconds;
        if (total <= 0) return null;
        return Math.Min(1, Math.Max(0, (Clock.End - now).TotalSeconds / total));
    }

    /// The deadline, when there is one to count to.
    public DateTimeOffset? EndsAt => Clock.Kind == KeepAwakeClockKind.Remaining ? Clock.End : null;

    /// Worked out from what `KeepAwake` already knows. `since` is when the click that
    /// started the mode happened, null after a relaunch that did not keep it;
    /// `lastWorkAt` starts the five-minute grace.
    public static KeepAwakeStatusLine Make(KeepAwakeMode? mode, KeepAwakeDecision d, DateTimeOffset? since,
                                           DateTimeOffset? lastWorkAt)
    {
        if (mode is null && d.Trigger is null) return Off;
        var line = new KeepAwakeStatusLine { Title = d.Reason, Detail = "", On = true };
        if (d.Paused is not null)
        {
            line.Paused = true;
            line.Detail = "Comes back by itself";
            return line;
        }
        var grace = KeepAwakePolicy.Grace;
        if ((mode ?? d.Trigger?.Mode) is not { } m) return Off;
        switch (m.Kind)
        {
            case KeepAwakeModeKind.Until:
                line.Clock = KeepAwakeClock.Remaining(m.End, since);
                line.Detail = $"Until {KeepAwakePolicy.Clock(m.End)}, then the PC sleeps as usual";
                break;
            case KeepAwakeModeKind.Indefinite:
                if (d.Trigger is not null)
                {
                    line.Detail = "Started by itself · Turn Off snoozes it";
                }
                else
                {
                    line.Clock = since is { } s ? KeepAwakeClock.Elapsed(s) : KeepAwakeClock.None;
                    line.Detail = "Until you turn it off";
                }
                break;
            default:
                if (d.Working > 0)
                {
                    line.Detail = $"Then {KeepAwakePolicy.Span(grace)} more, and the PC may sleep";
                }
                else if (d.EndsAt is { } end)
                {
                    line.Title = "Agents done";
                    line.Clock = KeepAwakeClock.Remaining(end, lastWorkAt ?? end.AddSeconds(-grace));
                    line.Detail = "Then the PC sleeps — unless an agent starts";
                }
                else
                {
                    line.Detail = "The PC sleeps as usual until one does";
                }
                break;
        }
        return line;
    }
}
