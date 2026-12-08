using AgentBar.Core.Sessions;
using AgentBar.Core.Usage;

namespace AgentBar.Core.Tests.Usage;

/// Claude's windows as Claude Code itself reported them: fresh or nothing, the
/// newest session's, under the names the other two doors use — and first.
public sealed class ClaudeLiveQuotaTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_791_146_583);

    private static ModReport Report(string id, double age, double? five = 62, double? seven = 28, double fiveResets = 3_600)
    {
        var limits = new List<ModReport.RateLimit>();
        if (five is { } f) limits.Add(new ModReport.RateLimit { Kind = "five_hour", PercentUsed = f, ResetsAt = Now.AddSeconds(fiveResets) });
        if (seven is { } s) limits.Add(new ModReport.RateLimit { Kind = "seven_day", PercentUsed = s, ResetsAt = Now.AddDays(5) });
        return new ModReport { SessionId = id, Ts = Now.ToUnixTimeSeconds() - age, RateLimits = limits };
    }

    /// The quota is the account's: when the last session ends and its sidecar is
    /// cleaned up, the meter keeps the last reading until it is too old to trust.
    [Fact]
    public void TheLastReadingOutlivesItsSession()
    {
        var live = new ClaudeLiveQuota(refreshUsage: () => { }, later: (_, _) => { });
        live.Update(new[] { Report("a", 60) }, Now);
        live.Update(Array.Empty<ModReport>(), Now);
        Assert.Equal(2, live.Latest(Now)!.Windows.Count);
        Assert.Null(live.Latest(Now.AddSeconds(ClaudeLiveQuota.MaxAge)));
    }

    [Fact]
    public void TheWindowsCarryTheNamesTheOtherDoorsUse()
    {
        var snap = ClaudeLiveQuota.Snapshot(new[] { Report("a", 10) }, Now)!;
        Assert.Equal(new[] { "5h", "weekly" }, snap.Windows.Select(w => w.Name));
        Assert.Equal(62, snap.Windows[0].UsedPercent);
        Assert.Null(snap.Account);
        Assert.Equal(Now.AddSeconds(-10), snap.At);
    }

    [Fact]
    public void TheNewestSessionSpeaks()
    {
        var snap = ClaudeLiveQuota.Snapshot(new[] { Report("old", 600, five: 10), Report("new", 5, five: 70) }, Now)!;
        Assert.Equal(70, snap.Windows[0].UsedPercent);
    }

    [Fact]
    public void AStaleReportIsSilence()
    {
        Assert.Null(ClaudeLiveQuota.Snapshot(new[] { Report("a", 31 * 60) }, Now));
        Assert.NotNull(ClaudeLiveQuota.Snapshot(new[] { Report("a", 29 * 60) }, Now));
        // A clock running ahead is not news from later.
        Assert.Null(ClaudeLiveQuota.Snapshot(new[] { Report("a", -3_600) }, Now));
    }

    [Fact]
    public void AWindowThatResetIsDropped()
    {
        var snap = ClaudeLiveQuota.Snapshot(new[] { Report("a", 10, fiveResets: -60) }, Now)!;
        Assert.Equal(new[] { "weekly" }, snap.Windows.Select(w => w.Name));
        var r = Report("b", 10, seven: null, fiveResets: -60);
        r = r with
        {
            RateLimits = r.RateLimits.Append(new ModReport.RateLimit { Kind = "seven_day", PercentUsed = 5, ResetsAt = Now.AddSeconds(-1) }).ToList(),
        };
        Assert.Null(ClaudeLiveQuota.Snapshot(new[] { r }, Now));
    }

    [Fact]
    public void AReportWithoutWindowsIsPassedOver()
    {
        var empty = new ModReport { SessionId = "x", Ts = Now.ToUnixTimeSeconds() };
        Assert.Equal(2, ClaudeLiveQuota.Snapshot(new[] { empty, Report("a", 60) }, Now)!.Windows.Count);
    }

    [Fact]
    public void AnExceededLimitFillsTheMeterAndNoMore()
    {
        var snap = ClaudeLiveQuota.Snapshot(new[] { Report("a", 1, five: 130) }, Now)!;
        Assert.Equal(100, snap.Windows[0].UsedPercent);
        Assert.Equal(0, snap.Windows[0].RemainingPercent);
    }

    [Fact]
    public void UnknownKindsAreNotMeters()
    {
        Assert.Empty(ClaudeLiveQuota.Windows(new[] { new ModReport.RateLimit { Kind = "seven_day_opus", PercentUsed = 5 } }, Now));
    }

    /// First in line: when Claude Code has spoken, neither the network nor the
    /// local token estimate is consulted, and the reading says where it came from.
    [Fact]
    public void TheLiveDoorIsTriedFirstAndSaysSo()
    {
        var live = new ClaudeQuota.Snapshot(
            new[] { new UsageWindow("5h", 40, DateTimeOffset.UtcNow.AddSeconds(3_600)) }, null, DateTimeOffset.UtcNow);
        var reading = new UsageCenter().ClaudeReading(live)!;
        Assert.Equal("Claude", reading.Provider);
        Assert.Equal(new[] { "5h" }, reading.Windows.Select(w => w.Name));
        Assert.StartsWith("60% left", reading.Text);
        Assert.Contains(ClaudeLiveQuota.SourceLine, reading.Detail);
    }

    [Fact]
    public void ABurstOfWritesRedrawsOnce()
    {
        var calls = 0;
        var scheduled = new List<Action>();
        var quota = new ClaudeLiveQuota(refreshUsage: () => Interlocked.Increment(ref calls), later: (delay, work) =>
        {
            Assert.Equal(ClaudeLiveQuota.Debounce, delay);
            scheduled.Add(work);
        });
        var now = DateTimeOffset.UtcNow;
        ModReport At(double used) => new()
        {
            SessionId = "a",
            Ts = now.ToUnixTimeSeconds(),
            RateLimits = new[] { new ModReport.RateLimit { Kind = "five_hour", PercentUsed = used, ResetsAt = now.AddSeconds(3_600) } },
        };
        quota.Update(new[] { At(10) }, now);
        quota.Update(new[] { At(11) }, now);
        quota.Update(new[] { At(11) }, now);
        // Three writes, one redraw put off — and nothing drawn until it comes due.
        Assert.Single(scheduled);
        Assert.Equal(0, calls);
        scheduled.ForEach(w => w());
        Assert.Equal(1, calls);
        Assert.Equal(11, quota.Latest(now)!.Windows[0].UsedPercent);
        // Once it has run, the next change schedules again.
        quota.Update(new[] { At(12) }, now);
        Assert.Equal(2, scheduled.Count);
    }

    /// The seam `SessionStore.LiveQuota` takes.
    [Fact]
    public void ObserveIsTheSessionStoreSeam()
    {
        var quota = new ClaudeLiveQuota(refreshUsage: () => { }, later: (_, _) => { });
        Action<IReadOnlyCollection<ModReport>> seam = quota.Observe;
        var now = DateTimeOffset.UtcNow;
        seam(new[] { new ModReport { SessionId = "a", Ts = now.ToUnixTimeSeconds(), RateLimits = new[]
        {
            new ModReport.RateLimit { Kind = "five_hour", PercentUsed = 10, ResetsAt = now.AddHours(1) },
        } } });
        Assert.NotNull(quota.Latest());
    }
}

/// When a quota window runs out at the pace you are going (`UsagePaceTests` in
/// `HandAndPaceTests.swift`; the rest of that file tests other units).
public sealed class UsagePaceTests
{
    private static List<UsagePace.Sample> Samples(double from, double perMinute, int minutes, double now) =>
        Enumerable.Range(0, minutes + 1)
            .Select(m => new UsagePace.Sample(now - (minutes - m) * 60.0, from + perMinute * m)).ToList();

    [Fact]
    public void ASteadyPaceRunsOutWhenTheLineSays()
    {
        const double now = 1_000_000;
        var s = Samples(40, 0.5, 20, now);   // 30 %/h, at 50 %
        var f = UsagePace.Fit(s, 50, DateTimeOffset.FromUnixTimeSeconds((long)now + 4 * 3600), now)!;
        var expected = now + 6_000;          // 50 % left at 30 %/h: 100 minutes
        Assert.True(Math.Abs(f.RunsOutAt.ToUnixTimeMilliseconds() / 1000.0 - expected) < 1);
        Assert.True(Math.Abs(f.PerHour - 30) < 0.01);
    }

    [Fact]
    public void AWindowThatResetsFirstSaysNothing()
    {
        const double now = 1_000_000;
        var s = Samples(40, 0.5, 20, now);
        Assert.Null(UsagePace.Fit(s, 50, DateTimeOffset.FromUnixTimeSeconds((long)now + 3600), now));
    }

    [Fact]
    public void TooLittleOrTooFlatSaysNothing()
    {
        const double now = 1_000_000;
        Assert.Null(UsagePace.Fit(Samples(40, 0.5, 5, now), 42.5, null, now));       // 5 minutes of data
        Assert.Null(UsagePace.Fit(Samples(40, 0.005, 30, now), 40.15, null, now));   // 0.3 %/h
        Assert.Null(UsagePace.Fit(Samples(60, -0.5, 30, now), 45, null, now));       // going down
    }

    [Fact]
    public void AResetClearsTheHistory()
    {
        var pace = new UsagePace();
        var reset = DateTimeOffset.UtcNow.AddDays(365);
        for (var m = 0; m < 20; m++)
            pace.Record(new[] { new UsageCenter.Reading("Codex", "", windows: new[] { new UsageWindow("5h", 40 + m, reset) }) },
                        1_000_000 + m * 60.0);
        var w = new UsageWindow("5h", 59, reset);
        Assert.NotNull(pace.ForecastFor("Codex", w, 1_001_140));
        pace.Record(new[] { new UsageCenter.Reading("Codex", "", windows: new[] { new UsageWindow("5h", 2, reset.AddHours(5)) }) },
                    1_000_000 + 20 * 60.0);
        Assert.Null(pace.ForecastFor("Codex", new UsageWindow("5h", 2, null), 1_000_000 + 20 * 60.0));
    }

    [Fact]
    public void TheWordsAndTheUrgency()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_789_646_400);
        var f = new UsagePace.Forecast(now.AddMinutes(20), 17.6);
        Assert.StartsWith("out ~", UsagePace.Short(f, now));
        Assert.StartsWith("At this pace: limit ~", UsagePace.Sentence(f, now));
        Assert.EndsWith("(+18 %/h)", UsagePace.Sentence(f, now));
        Assert.True(UsagePace.Urgent(f, now));
        Assert.False(UsagePace.Urgent(f with { RunsOutAt = now.AddMinutes(45) }, now));
    }
}
