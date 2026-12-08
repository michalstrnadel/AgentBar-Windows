using System.Globalization;

namespace AgentBar.Core.Usage;

/// When a quota window runs out at the pace you are going.
///
/// "73 % used" is a fact about the past; the question at 14:00 is whether the
/// afternoon fits. This keeps the last few hours of each window's readings and
/// fits a line through the recent ones. It speaks only when the line says the
/// window ends **before it resets** — a forecast that changes nothing would be
/// a number to read and nothing to do — and it never notifies: a forecast wants
/// no answer (CLAUDE.md rule 2).
public sealed class UsagePace
{
    public static UsagePace Shared { get; } = new();

    /// One reading of one window: when (Unix seconds) and how much was used.
    public readonly record struct Sample(double T, double Used);

    public sealed record Forecast(
        /// When the window reaches 100 % at this pace.
        DateTimeOffset RunsOutAt,
        /// Percent per hour, for the tooltip.
        double PerHour);

    /// How far back the fit looks, and how much it needs before it says anything.
    public const double FitWindow = 45 * 60;
    public const double MinSpan = 10 * 60;
    public const int MinSamples = 4;
    public const double Keep = 3 * 3600;

    private readonly Dictionary<string, List<Sample>> series = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> resets = new(StringComparer.Ordinal);
    private readonly object gate = new();

    public static string Key(string provider, string window) => provider + "\0" + window;

    private static double UnixNow() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;

    /// Called with every refresh's readings. A window whose reset moved, or whose
    /// percentage went down, started over: its history is dropped.
    public void Record(IEnumerable<UsageCenter.Reading> readings, double? now = null)
    {
        var t = now ?? UnixNow();
        lock (gate)
        {
            foreach (var r in readings)
            {
                // `expired()` against the wall clock, as on macOS: `now` only stamps
                // the samples.
                foreach (var w in r.Windows.Where(w => !w.Expired()))
                {
                    var k = Key(r.Provider, w.Name);
                    var s = series.TryGetValue(k, out var had) ? had : new List<Sample>();
                    if (w.ResetsAt is { } reset && resets.TryGetValue(k, out var was)
                        && Math.Abs((reset - was).TotalSeconds) > 60) s = new List<Sample>();
                    if (s.Count > 0 && w.UsedPercent < s[^1].Used - 0.5) s = new List<Sample>();
                    if (w.ResetsAt is { } r2) resets[k] = r2;
                    if (s.Count == 0 || s[^1].Used != w.UsedPercent || t - s[^1].T > 300)
                        s.Add(new Sample(t, w.UsedPercent));
                    s.RemoveAll(x => t - x.T > Keep);
                    series[k] = s;
                }
            }
        }
    }

    public Forecast? ForecastFor(string provider, UsageWindow window, double? now = null)
    {
        List<Sample> s;
        lock (gate)
            s = series.TryGetValue(Key(provider, window.Name), out var had) ? had.ToList() : new List<Sample>();
        return Fit(s, window.UsedPercent, window.ResetsAt, now ?? UnixNow());
    }

    /// The fit, pure. Least squares over the samples of the last `FitWindow`; a
    /// flat or falling line, too few points, or too short a span says nothing.
    /// (`UsagePace.forecast(_:used:resetsAt:now:)` on macOS.)
    public static Forecast? Fit(IReadOnlyList<Sample> samples, double used, DateTimeOffset? resetsAt, double now)
    {
        var recent = samples.Where(s => now - s.T <= FitWindow).ToList();
        if (recent.Count < MinSamples || recent[^1].T - recent[0].T < MinSpan || !(used < 100)) return null;
        var n = (double)recent.Count;
        var mt = recent.Sum(s => s.T) / n;
        var mu = recent.Sum(s => s.Used) / n;
        double num = 0, den = 0;
        foreach (var s in recent) { num += (s.T - mt) * (s.Used - mu); den += (s.T - mt) * (s.T - mt); }
        if (!(den > 0)) return null;
        var slope = num / den;                       // percent per second
        if (!(slope * 3600 >= 1)) return null;       // under 1 %/h is not a pace
        var eta = now + (100 - used) / slope;
        // Only a window that ends before it starts over is worth a sentence; with
        // no reset known, only one that ends within the working day.
        if (resetsAt is { } r) { if (!(eta < r.ToUnixTimeMilliseconds() / 1000.0)) return null; }
        else if (!(eta - now < 12 * 3600)) return null;
        return new Forecast(DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(eta * 1000)), slope * 3600);
    }

    /// "out ~15:40", the island's half-line.
    public static string Short(Forecast f, DateTimeOffset? now = null, TimeZoneInfo? zone = null) =>
        "out ~" + UsageCenter.When(f.RunsOutAt, now, zone);

    /// "At this pace: limit ~15:40 (+18 %/h)".
    public static string Sentence(Forecast f, DateTimeOffset? now = null, TimeZoneInfo? zone = null) =>
        "At this pace: limit ~" + UsageCenter.When(f.RunsOutAt, now, zone) + " (+"
        + ((long)Math.Round(f.PerHour, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture) + " %/h)";

    /// Less than half an hour left at this pace.
    public static bool Urgent(Forecast f, DateTimeOffset? now = null) =>
        f.RunsOutAt - (now ?? DateTimeOffset.UtcNow) < TimeSpan.FromMinutes(30);
}
