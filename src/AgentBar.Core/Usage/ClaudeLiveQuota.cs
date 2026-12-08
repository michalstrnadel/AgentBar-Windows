using System.Globalization;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Usage;

/// Claude's 5-hour and weekly windows as Claude Code itself last reported them,
/// through the AgentBar mod (`mods.d`, `rate_limits`).
///
/// The best of the three doors to the same numbers: no network call, no credential,
/// no login, and fresher than a five-minute poll — Claude Code knows its own
/// windows from the answer to its last request. So `UsageCenter.ClaudeReading`
/// asks here first and falls back to `ClaudeWebQuota` / `ClaudeQuota` only when no
/// session has spoken recently.
///
/// Every session reports the same account's windows, so the newest report wins —
/// not an average, not a sum. With several Claude logins on one machine (split config
/// dirs) that is the login that worked last, which is also the one the person is
/// most likely looking at.
public sealed class ClaudeLiveQuota
{
    private static readonly Lazy<ClaudeLiveQuota> shared = new(() => new ClaudeLiveQuota());
    public static ClaudeLiveQuota Shared => shared.Value;

    /// The same stance `ClaudeQuota` takes: past half an hour a percentage is old
    /// enough to be wrong, and silence beats a stale one.
    public const double MaxAge = 30 * 60;
    /// The line a reading from here carries, next to the windows it explains.
    public const string SourceLine = "from Claude Code, live";
    /// How long a burst of sidecar writes is gathered before the meters redraw.
    public const double Debounce = 1;

    private readonly object gate = new();
    private List<ModReport> current = new();
    /// The newest report with windows ever seen, kept after its session's sidecar is
    /// cleaned up: a quota is the account's, not the session's, and it should not
    /// vanish from the meter the moment the last session ends. `MaxAge` still retires it.
    private ModReport? lastKnown;
    private string lastSignature = "";
    private bool pending;
    private readonly Action refreshUsage;
    /// How the redraw is put off: a timer in the app, a hand a test holds — a test
    /// that waited on a real clock failed whenever another suite kept the machine busy
    /// for longer than it waited.
    private readonly Action<double, Action> later;

    public ClaudeLiveQuota(Action? refreshUsage = null, Action<double, Action>? later = null)
    {
        this.refreshUsage = refreshUsage ?? (() => _ = UsageCenter.Shared.Refresh());
        this.later = later ?? ((delay, work) =>
            _ = Task.Delay(TimeSpan.FromSeconds(delay)).ContinueWith(_ => work(), TaskScheduler.Default));
    }

    /// `SessionStore.LiveQuota`'s seam (`Action<IReadOnlyCollection<ModReport>>`).
    public void Observe(IReadOnlyCollection<ModReport> reports) => Update(reports);

    /// Every sidecar's latest report, from `SessionStore`'s pass.
    /// When the windows that would be shown moved, the meters are asked to redraw —
    /// once per burst, not once per file.
    public void Update(IEnumerable<ModReport> reports, DateTimeOffset? now = null)
    {
        var t = now ?? DateTimeOffset.UtcNow;
        var withLimits = reports.Where(r => r.RateLimits.Count > 0).ToList();
        bool schedule;
        lock (gate)
        {
            var newest = withLimits.OrderByDescending(r => r.Ts).FirstOrDefault();
            if (newest is not null && newest.Ts >= (lastKnown?.Ts ?? 0)) lastKnown = newest;
            current = withLimits;
            var signature = Signature(Snapshot(All(), t));
            var moved = signature != lastSignature;
            lastSignature = signature;
            schedule = moved && !pending;
            if (schedule) pending = true;
        }
        if (!schedule) return;
        later(Debounce, () =>
        {
            lock (gate) pending = false;
            refreshUsage();
        });
    }

    /// The freshest windows, or null when no session reported any recently. Any thread.
    public ClaudeQuota.Snapshot? Latest(DateTimeOffset? now = null)
    {
        lock (gate) return Snapshot(All(), now ?? DateTimeOffset.UtcNow);
    }

    private List<ModReport> All() => lastKnown is null ? current : current.Append(lastKnown).ToList();

    // MARK: - Pure

    public static ClaudeQuota.Snapshot? Snapshot(IEnumerable<ModReport> reports, DateTimeOffset now)
    {
        var t = now.ToUnixTimeMilliseconds() / 1000.0;
        // A report from the future is a clock that is wrong, not news from later.
        var fresh = reports.Where(r => t - r.Ts < MaxAge && r.Ts - t < 300);
        foreach (var report in fresh.OrderByDescending(r => r.Ts))
        {
            var w = Windows(report.RateLimits, now);
            if (w.Count > 0)
                return new ClaudeQuota.Snapshot(w, null, DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(report.Ts * 1000)));
        }
        return null;
    }

    /// Claude Code's kinds under the names `ClaudeQuota.Parse` gives the same
    /// windows, so the meter cannot tell which door a number came through. A window
    /// that has already reset is dropped: its percentage belongs to the last one.
    public static List<UsageWindow> Windows(IReadOnlyList<ModReport.RateLimit> limits, DateTimeOffset now)
    {
        var names = new[] { ("five_hour", "5h"), ("seven_day", "weekly") };
        var outp = new List<UsageWindow>();
        foreach (var (kind, name) in names)
        {
            if (limits.FirstOrDefault(l => l.Kind == kind) is not { } l) continue;
            var w = new UsageWindow(name, Math.Min(Math.Max(l.PercentUsed, 0), 100), l.ResetsAt);
            if (!w.Expired(now)) outp.Add(w);
        }
        return outp;
    }

    private static string Signature(ClaudeQuota.Snapshot? s) =>
        string.Join(",", (s?.Windows ?? Array.Empty<UsageWindow>()).Select(w =>
            w.Name + ":" + ((long)Math.Round(w.UsedPercent, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture)
            + ":" + (w.ResetsAt?.ToUnixTimeSeconds() ?? 0).ToString(CultureInfo.InvariantCulture)));
}
