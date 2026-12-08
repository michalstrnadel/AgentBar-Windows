using AgentBar.Core.Recap;

namespace AgentBar.Core.Tests.Recap;

/// The day's account. Every number here is one a person would quote back, so the
/// tests are mostly about the cases where the honest answer is to say less.
public sealed class HistoryDigestTests
{
    /// 2026-09-17 12:00:00 UTC, and a fixed UTC zone — "today" is defined by local
    /// midnight, and a test that inherits the runner's timezone would pass in Prague
    /// and fail in CI.
    private const double Noon = 1_789_646_400;
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;

    private static HistoryStore.Record Record(string id, string agent = "claude", string project = "AgentBar",
                                              string state = "done", double started = 0, double ended = 0,
                                              long? tokens = null, int? files = null,
                                              (double, double)[]? spans = null)
    {
        var extra = "";
        // Working the whole time it was open, unless `spans` says otherwise; a
        // session with no start was never timed, so it carries none.
        var worked = spans ?? (started > 0 ? new[] { (started, ended) } : Array.Empty<(double, double)>());
        if ((started > 0 && ended >= started) || spans is not null)
            extra += ",\"spans\":[" + string.Join(",", worked.Select(w => $"[{(long)w.Item1},{(long)w.Item2}]")) + "]";
        // Output only, so `Total` is exactly what was asked for.
        if (tokens is { } t)
            extra += ",\"weight\":{\"in\":0,\"out\":" + t + ",\"cacheWrite\":0,\"cacheRead\":9999,\"src\":\"claude-transcript\"}";
        if (files is { } f)
            extra += ",\"change\":{\"files\":" + f + ",\"added\":210,\"removed\":80,\"base\":\"3a30264\"}";
        var json = $"{{\"agent\":\"{agent}\",\"sessionId\":\"{id}\",\"project\":\"{project}\",\"state\":\"{state}\","
                 + $"\"startedAt\":{(long)started},\"endedAt\":{(long)ended},\"cwd\":\"/tmp/x\"{extra}}}";
        return HistoryStore.Record.FromJsonLine(json)!;
    }

    // MARK: - The window

    /// "Today" means since local midnight. A digest that starts counting from
    /// whenever you happen to open the menu is not a day.
    [Fact]
    public void YesterdayIsNotToday()
    {
        var today = Record("a", started: Noon - 600, ended: Noon - 300);
        var yesterday = Record("b", started: Noon - 90_000, ended: Noon - 89_000);
        var (summary, entries) = HistoryDigest.Today(new[] { today, yesterday }, Noon, Utc);
        Assert.Equal(1, summary.Sessions);
        Assert.Equal(new[] { "claude" }, entries.Select(e => e.Agent));
    }

    /// Midnight is the zone's, not UTC's: at 01:00 in Prague (23:00 UTC the day
    /// before), a session that ended at 00:30 Prague time is today's.
    [Fact]
    public void TodayStartsAtTheZonesMidnight()
    {
        var prague = TimeZoneInfo.CreateCustomTimeZone("Test+2", TimeSpan.FromHours(2), "Test+2", "Test+2");
        var now = Noon + 11 * 3600;          // 2026-09-18 01:00 at +02:00 (23:00 UTC)
        var afterMidnight = Record("a", started: now - 2_000, ended: now - 1_800);   // 00:30 local
        var beforeMidnight = Record("b", started: now - 4_000, ended: now - 3_700);  // 23:58 local, the 17th
        var (summary, entries) = HistoryDigest.Today(new[] { afterMidnight, beforeMidnight }, now, prague);
        Assert.Equal(1, summary.Sessions);
        Assert.Equal(new[] { "AgentBar" }, entries.Select(e => e.Project));
        Assert.Equal(new[] { now - 1_800 }, entries.Select(e => e.EndedAt));
    }

    [Fact]
    public void EntriesComeBackNewestFirst()
    {
        var early = Record("a", started: Noon - 3_000, ended: Noon - 2_400);
        var late = Record("b", project: "Other", started: Noon - 600, ended: Noon - 300);
        var (_, entries) = HistoryDigest.Today(new[] { early, late }, Noon, Utc);
        Assert.Equal(new[] { "Other", "AgentBar" }, entries.Select(e => e.Project));
    }

    // MARK: - Numbers that must not overstate

    /// Open from nine to nine, working one hour of it: one hour. The window's span
    /// is how long it was open, and summing that is how a day reached 52 hours.
    [Fact]
    public void AWindowOpenAllDayCountsOnlyItsWork()
    {
        var a = Record("a", started: Noon - 10_800, ended: Noon, spans: new[] { (Noon - 7_200, Noon - 3_600) });
        var (summary, entries) = HistoryDigest.Today(new[] { a }, Noon, Utc);
        Assert.Equal(3_600, summary.Seconds);
        Assert.Equal(3_600, entries.First().Duration);
    }

    [Fact]
    public void DurationsAddUpAndFailuresAreCounted()
    {
        var a = Record("a", started: Noon - 3_600, ended: Noon - 1_800);                 // 30m
        var b = Record("b", state: "error", started: Noon - 900, ended: Noon - 300);     // 10m
        var (summary, _) = HistoryDigest.Today(new[] { a, b }, Noon, Utc);
        Assert.Equal(2, summary.Sessions);
        Assert.Equal(1, summary.Failed);
        Assert.Equal(2_400, summary.Seconds);
        Assert.Equal(2, summary.Measured);
        Assert.Equal("2 sessions · 40m · 1 failed", HistoryDigest.Headline(summary));
    }

    /// `started_at` is optional in the protocol, so some rows cannot be timed at all.
    /// Summing the ones that can and presenting it as the day's total would be a
    /// number someone quotes — say what it covers instead.
    [Fact]
    public void APartialTotalSaysWhatItCovers()
    {
        var timed = Record("a", started: Noon - 3_600, ended: Noon - 1_800);
        var untimed = Record("b", project: "Untimed", started: 0, ended: Noon - 300);
        var (summary, entries) = HistoryDigest.Today(new[] { timed, untimed }, Noon, Utc);
        Assert.Equal(1, summary.Measured);
        Assert.Equal(2, summary.Sessions);
        Assert.Equal("2 sessions · 30m across 1", HistoryDigest.Headline(summary));
        // And the untimed row must not invent a duration of its own.
        Assert.Equal(1_800, entries.First(e => e.Project == "AgentBar").Duration);
        Assert.Null(entries.First(e => e.Project == "Untimed").Duration);
    }

    /// A clock that went backwards, or a writer that stamped them out of order.
    [Fact]
    public void AnEndBeforeItsStartIsNotATimedSession()
    {
        var backwards = Record("a", started: Noon, ended: Noon - 60);
        var (_, entries) = HistoryDigest.Digest(new[] { backwards }, 0, Noon);
        Assert.Null(entries.First().Duration);
    }

    [Fact]
    public void AnEmptyDaySaysSoRatherThanShowingZeroes()
    {
        var (summary, entries) = HistoryDigest.Today(Array.Empty<HistoryStore.Record>(), Noon, Utc);
        Assert.Empty(entries);
        Assert.Equal("Nothing finished yet today", HistoryDigest.Headline(summary));
    }

    [Fact]
    public void OneSessionIsNotPluralised()
    {
        var one = Record("a", started: Noon - 60, ended: Noon - 30);
        var (summary, _) = HistoryDigest.Today(new[] { one }, Noon, Utc);
        Assert.Equal("1 session · <1m", HistoryDigest.Headline(summary));
    }

    // MARK: - Formatting

    [Theory]
    [InlineData(0.0, "<1m")]
    [InlineData(59.0, "<1m")]
    [InlineData(60.0, "1m")]
    [InlineData(3_599.0, "59m")]
    [InlineData(3_600.0, "1h")]
    [InlineData(13_200.0, "3h 40m")]
    public void DurationsReadTheWayTheLiveRowsDo(double seconds, string want)
    {
        Assert.Equal(want, HistoryDigest.Duration(seconds));
    }

    /// A session with no project falls back to the agent's name; a bare row that
    /// says nothing about whose work it was is not worth a line in the menu.
    [Fact]
    public void ARowWithoutAProjectNamesTheAgent()
    {
        var e = Record("a", agent: "codex", project: "", started: 0, ended: Noon);
        var (_, entries) = HistoryDigest.Digest(new[] { e }, 0, Noon);
        Assert.Equal("Codex", HistoryDigest.Line(entries[0]));
    }

    // MARK: - Weight

    [Fact]
    public void TokensJoinTheHeadlineWhenEverySessionWasMeasured()
    {
        var a = Record("a", started: Noon - 3_600, ended: Noon - 1_800, tokens: 2_100_000);
        var b = Record("b", started: Noon - 900, ended: Noon - 300, tokens: 2_000_000);
        var (summary, _) = HistoryDigest.Today(new[] { a, b }, Noon, Utc);
        Assert.Equal(2, summary.TokensMeasured);
        Assert.Equal("2 sessions · 40m · 4.1M tokens", HistoryDigest.Headline(summary));
    }

    /// Seven of the ten agents publish nothing to measure, so a partial total is the
    /// normal case here — not the exception. Quoting it as the day's spend would be
    /// wrong most days.
    [Fact]
    public void APartialTokenTotalSaysWhatItCovers()
    {
        var measured = Record("a", started: Noon - 3_600, ended: Noon - 1_800, tokens: 1_200_000);
        var unmeasured = Record("b", agent: "gemini", started: Noon - 900, ended: Noon - 300);
        var (summary, _) = HistoryDigest.Today(new[] { measured, unmeasured }, Noon, Utc);
        Assert.Equal(1, summary.TokensMeasured);
        Assert.Equal("2 sessions · 40m · 1.2M tokens across 1", HistoryDigest.Headline(summary));
    }

    [Fact]
    public void ADayNobodyCouldMeasureDropsTheClauseRatherThanShowingZero()
    {
        var e = Record("a", agent: "gemini", started: Noon - 600, ended: Noon - 300);
        var (summary, _) = HistoryDigest.Today(new[] { e }, Noon, Utc);
        Assert.Equal(0, summary.TokensMeasured);
        Assert.Equal("1 session · 5m", HistoryDigest.Headline(summary));
    }

    /// Cache reads are stored but never shown: they are two orders of magnitude bigger
    /// than the rest and say how long a conversation is, not what it did.
    [Fact]
    public void CacheReadsDoNotReachTheHeadline()
    {
        var e = Record("a", started: Noon - 600, ended: Noon - 300, tokens: 1_000);
        var (summary, _) = HistoryDigest.Today(new[] { e }, Noon, Utc);
        Assert.Equal(1_000, summary.Tokens);
    }

    // MARK: - Rows

    [Fact]
    public void ARowCarriesEveryClauseItActuallyHas()
    {
        var e = Record("a", started: Noon - 2_040, ended: Noon, tokens: 1_200_000, files: 7);
        var (_, entries) = HistoryDigest.Digest(new[] { e }, 0, Noon);
        Assert.Equal("AgentBar · 34m · 1.2M · 7 files +210 −80", HistoryDigest.Line(entries[0]));
    }

    /// The clauses are dropped, not zero-filled, so a row never pads itself out to
    /// look more complete than it is.
    [Fact]
    public void ARowWithNothingMeasuredIsJustItsName()
    {
        var e = Record("a", agent: "gemini", started: 0, ended: Noon);
        var (_, entries) = HistoryDigest.Digest(new[] { e }, 0, Noon);
        Assert.Equal("AgentBar", HistoryDigest.Line(entries[0]));
    }
}
