using System.Globalization;
using AgentBar.Core.Usage;
using Reading = AgentBar.Core.Usage.UsageCenter.Reading;
using Row = AgentBar.Core.Usage.UsageMeterRows.Row;

namespace AgentBar.Core.Tests.Usage;

/// What the providers say is left. Most of these are about the cases where the
/// honest answer is a gap: a window nobody has written since it rolled over, a
/// ceiling that does not exist locally, a number that is somebody else's day.
///
/// Not ported here: the Copilot ledger and `claudeConfigDirs` tests (they test
/// `WeightReader`, which `WeightTests` covers), the WebKit main-thread hop (no
/// WebKit on Windows), and the Keychain `OSStatus` mappings (`lookup(forKeychain:)`,
/// `allowed(after:was:)` — no Keychain on Windows).
public sealed class UsageTests
{
    /// 2026-09-17 12:00:00 UTC.
    private static readonly DateTimeOffset Noon = DateTimeOffset.FromUnixTimeSeconds(1_789_646_400);

    private static string Rollout(params string[] lines) => string.Join("\n", lines) + "\n";

    private static string TokenCount(string? limitID, string primary = "null", string secondary = "null",
                                     string credits = "null", DateTimeOffset? at = null)
    {
        var iso = (at ?? Noon).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var id = limitID is null ? "null" : "\"" + limitID + "\"";
        return "{\"timestamp\":\"" + iso + "\",\"payload\":{\"type\":\"token_count\",\"info\":{},\"rate_limits\":"
             + "{\"limit_id\":" + id + ",\"primary\":" + primary + ",\"secondary\":" + secondary + ",\"credits\":" + credits + "}}}";
    }

    private static string Window(double percent, int minutes, DateTimeOffset resets) =>
        "{\"used_percent\":" + percent.ToString(CultureInfo.InvariantCulture) + ",\"window_minutes\":" + minutes
        + ",\"resets_at\":" + resets.ToUnixTimeSeconds() + "}";

    // MARK: - Codex

    /// The regression this release exists for: a rollout carries more than one
    /// bucket, and on a real machine the **last** `token_count` line was the
    /// `premium` one with both windows null.
    [Fact]
    public void CodexReadsPastAPremiumLineToTheAccountWindows()
    {
        var tail = Rollout(
            TokenCount("codex", primary: Window(97, 300, Noon.AddSeconds(1800)),
                       secondary: Window(27, 10080, Noon.AddSeconds(86400))),
            TokenCount("premium", credits: """{"has_credits":false,"unlimited":false,"balance":"0"}"""));
        var usage = UsageCenter.CodexUsageOf(tail, Noon)!;
        Assert.Equal(2, usage.Windows.Count);
        Assert.Equal("5h", usage.Windows[0].Name);
        Assert.Equal(97, usage.Windows[0].UsedPercent);
        Assert.Equal("weekly", usage.Windows[1].Name);
        Assert.Equal(27, usage.Windows[1].UsedPercent);
    }

    [Fact]
    public void CodexShowsNoCreditLineWithoutCredits()
    {
        var tail = Rollout(
            TokenCount("codex", primary: Window(10, 300, Noon.AddSeconds(600))),
            TokenCount("premium", credits: """{"has_credits":false,"unlimited":false,"balance":"0"}"""));
        Assert.Null(UsageCenter.CodexUsageOf(tail, Noon)!.CreditsNote);
    }

    [Fact]
    public void CodexShowsTheBalanceWhenThereAreCredits()
    {
        var tail = Rollout(
            TokenCount("codex", primary: Window(10, 300, Noon.AddSeconds(600))),
            TokenCount("premium", credits: """{"has_credits":true,"unlimited":false,"balance":"12.50"}"""));
        Assert.Equal("12.50 credits left", UsageCenter.CodexUsageOf(tail, Noon)!.CreditsNote);
    }

    [Fact]
    public void CodexIgnoresPerModelBuckets()
    {
        var tail = Rollout(
            TokenCount("codex", primary: Window(80, 300, Noon.AddSeconds(600))),
            TokenCount("codex_gpt-5", primary: Window(3, 300, Noon.AddSeconds(600))));
        var usage = UsageCenter.CodexUsageOf(tail, Noon)!;
        Assert.Single(usage.Windows);
        Assert.Equal(80, usage.Windows[0].UsedPercent);
    }

    [Fact]
    public void CodexTreatsAMissingLimitIDAsTheAccount()
    {
        var tail = Rollout(TokenCount(null, primary: Window(42, 300, Noon.AddSeconds(600))));
        Assert.Equal(42, UsageCenter.CodexUsageOf(tail, Noon)!.Windows[0].UsedPercent);
    }

    [Fact]
    public void CodexRefusesAStaleTail()
    {
        var old = Noon.AddHours(-48);
        var tail = Rollout(TokenCount("codex", primary: Window(97, 300, old.AddSeconds(600)), at: old));
        Assert.Null(UsageCenter.CodexUsageOf(tail, Noon));
    }

    [Fact]
    public void CodexSkipsNullWindows()
    {
        var tail = Rollout(TokenCount("codex", primary: Window(55, 300, Noon.AddSeconds(600)), secondary: "null"));
        Assert.Single(UsageCenter.CodexUsageOf(tail, Noon)!.Windows);
    }

    [Fact]
    public void CodexWithNothingToSaySaysNothing()
    {
        Assert.Null(UsageCenter.CodexUsageOf("", Noon));
        Assert.Null(UsageCenter.CodexUsageOf("not json at all\n", Noon));
    }

    [Fact]
    public void WindowNamesComeFromTheirMinutes()
    {
        var tail = Rollout(TokenCount("codex", primary: Window(5, 90, Noon.AddSeconds(600)),
                                      secondary: Window(5, 120, Noon.AddSeconds(600))));
        var usage = UsageCenter.CodexUsageOf(tail, Noon)!;
        Assert.Equal(new[] { "90m", "2h" }, usage.Windows.Select(w => w.Name));
    }

    [Fact]
    public void TheNewestRolloutIsFoundByNameThenByMtime()
    {
        using var dir = new TempDir("agentbar-codex");
        var older = dir.File("sessions/2026/09/16/rollout-a.jsonl", "x");
        var day = dir.File("sessions/2026/09/17/rollout-b.jsonl", "x");
        var resumed = dir.File("sessions/2026/09/17/rollout-a.jsonl", "x");
        File.SetLastWriteTimeUtc(day, DateTime.UtcNow.AddMinutes(-10));
        File.SetLastWriteTimeUtc(resumed, DateTime.UtcNow);
        dir.File("sessions/2026/09/17/notes.txt", "x");
        Assert.Equal(resumed, UsageCenter.NewestRollout(dir.Path));
        Assert.NotEqual(older, UsageCenter.NewestRollout(dir.Path));
        Assert.Null(UsageCenter.NewestRollout(Path.Combine(dir.Path, "nowhere")));
    }

    // MARK: - The sentence

    [Fact]
    public void RemainingIsWhatIsLeft()
    {
        var w = new UsageWindow("5h", 97, null);
        Assert.Equal(3, w.RemainingPercent);
        Assert.Equal("3% left", UsageCenter.Short(w, Noon));
    }

    [Fact]
    public void ARolledOverWindowSaysSoInsteadOfQuotingTheOldNumber()
    {
        var w = new UsageWindow("5h", 97, Noon.AddSeconds(-60));
        Assert.True(w.Expired(Noon));
        Assert.Equal("window reset", UsageCenter.Short(w, Noon));
    }

    /// A clock for today, a weekday for anything further out: "resets 14:31" for
    /// next Thursday is not an answer.
    [Fact]
    public void ResetsReadAsAClockOrAWeekday()
    {
        var soon = new UsageWindow("5h", 50, Noon.AddSeconds(3600));
        Assert.Contains("resets", UsageCenter.Short(soon, Noon));
        var far = new UsageWindow("weekly", 50, Noon.AddDays(4));
        var text = UsageCenter.Short(far, Noon);
        Assert.Contains("50% left", text);
        Assert.DoesNotContain(":", text);   // a weekday, not a time of day
        // English whatever the system's language.
        Assert.Equal("Mon", UsageCenter.When(Noon.AddDays(4), Noon, TimeZoneInfo.Utc));
    }

    [Fact]
    public void TheOneLineFormLeadsWithAWindowThatHasNews()
    {
        var r = UsageCenter.ReadingOf("Codex", new[]
        {
            new UsageWindow("5h", 97, Noon.AddSeconds(-60)),
            new UsageWindow("weekly", 26, Noon.AddDays(4)),
        }, Noon)!;
        Assert.StartsWith("74% left", r.Text);
        Assert.Contains("5h: window reset", r.Detail);
    }

    [Fact]
    public void AllWindowsResetStillSaysSo()
    {
        var r = UsageCenter.ReadingOf("Codex", new[] { new UsageWindow("5h", 97, Noon.AddSeconds(-60)) }, Noon)!;
        Assert.Equal("window reset", r.Text);
    }

    [Fact]
    public void NoWindowsAndNoNoteIsNoReading()
    {
        Assert.Null(UsageCenter.ReadingOf("Codex", Array.Empty<UsageWindow>(), Noon));
        Assert.Equal("12 credits left", UsageCenter.ReadingOf("Codex", Array.Empty<UsageWindow>(), Noon, note: "12 credits left")!.Text);
    }

    /// The meter rows: a provider says its name once, an expired window carries no
    /// meter at all, and a note rides along without pretending to be a window.
    [Fact]
    public void MeterRowsSayTheNameOnceAndSkipMetersNobodyMeasured()
    {
        var reading = new Reading("Codex", "x", null, new[]
        {
            new UsageWindow("5h", 97, DateTimeOffset.FromUnixTimeSeconds(1)),
            new UsageWindow("weekly", 27, DateTimeOffset.UtcNow.AddDays(1)),
        }, "12.50 credits left");
        var rows = UsageMeterRows.Rows(new[] { reading }, new UsagePace());
        Assert.Equal(3, rows.Count);
        Assert.Equal("Codex", rows[0].Provider);
        Assert.Null(rows[0].Used);           // rolled over: no meter
        Assert.Empty(rows[1].Provider);      // said once
        Assert.Equal(27, rows[1].Used);
        Assert.Equal("12.50 credits left", rows[2].Trailing);
        Assert.Empty(rows[2].Window);
    }

    [Fact]
    public void AProviderWithoutACeilingGetsNoMeter()
    {
        var rows = UsageMeterRows.Rows(new[] { new Reading("Copilot", "2.4 AIU today") }, new UsagePace());
        Assert.Single(rows);
        Assert.Null(rows[0].Used);
        Assert.Equal("2.4 AIU today", rows[0].Trailing);
    }

    [Fact]
    public void TheIslandLineTakesTheWindowWithNews()
    {
        var reading = new Reading("Codex", "x", windows: new[]
        {
            new UsageWindow("5h", 97, DateTimeOffset.FromUnixTimeSeconds(1)),
            new UsageWindow("weekly", 26, DateTimeOffset.UtcNow.AddDays(1)),
        });
        var rows = UsageMeterRows.CompactRows(new[] { reading }, new UsagePace());
        Assert.Single(rows);
        Assert.Equal(26, rows[0].Used);          // the 5h one rolled over
        Assert.Equal("74% left", rows[0].Trailing);
    }

    [Fact]
    public void TheIslandNumberSaysWhichHalfItIs()
    {
        var reading = new Reading("Codex", "x", windows: new[] { new UsageWindow("5h", 97, DateTimeOffset.UtcNow.AddSeconds(600)) });
        Assert.Equal("3% left", UsageMeterRows.CompactRows(new[] { reading }, new UsagePace())[0].Trailing);
    }

    [Fact]
    public void TheIslandLineSaysWhenEveryWindowReset()
    {
        var reading = new Reading("Codex", "x", windows: new[] { new UsageWindow("5h", 97, DateTimeOffset.FromUnixTimeSeconds(1)) });
        var row = UsageMeterRows.CompactRows(new[] { reading }, new UsagePace())[0];
        Assert.Null(row.Used);
        Assert.Equal("window reset", row.Trailing);
    }

    [Fact]
    public void TheIslandLineKeepsAProviderWithoutACeiling()
    {
        var rows = UsageMeterRows.CompactRows(new[] { new Reading("Copilot", "2.4 AIU today") }, new UsagePace());
        Assert.Single(rows);
        Assert.Null(rows[0].Used);
        Assert.Equal("2.4 AIU today", rows[0].Trailing);
        // …and one with nothing at all to say is left out.
        Assert.Empty(UsageMeterRows.CompactRows(new[] { new Reading("Copilot", "") }, new UsagePace()));
    }

    [Fact]
    public void AMissingMeterSaysWhyOnTheIslandToo()
    {
        var rows = UsageMeterRows.CompactRows(new[]
        {
            new Reading("Claude", "~1.1M tok this 5h block", note: "the stored login is empty"),
        }, new UsagePace());
        Assert.Equal("~1.1M tok this 5h block · the stored login is empty", rows[0].Trailing);
        var quiet = UsageMeterRows.CompactRows(new[] { new Reading("Copilot", "2.4 AIU today") }, new UsagePace());
        Assert.Equal("2.4 AIU today", quiet[0].Trailing);
    }

    /// When the pace says a window runs out before it resets, the menu gets a line
    /// under it and the island's number gets the time — amber only inside the half hour.
    [Fact]
    public void APaceThatRunsOutShowsInBothForms()
    {
        var pace = new UsagePace();
        var now = DateTimeOffset.UtcNow;
        var t0 = now.ToUnixTimeSeconds();
        var reset = now.AddHours(4);
        for (var m = 0; m <= 20; m++)
            pace.Record(new[] { new Reading("Codex", "", windows: new[] { new UsageWindow("5h", 40 + 0.5 * m, reset) }) },
                        t0 - (20 - m) * 60);
        var reading = new Reading("Codex", "", windows: new[] { new UsageWindow("5h", 50, reset) });
        var rows = UsageMeterRows.Rows(new[] { reading }, pace, now);
        Assert.Equal(2, rows.Count);
        Assert.True(rows[1].Spans);
        Assert.True(rows[1].Warn);
        Assert.StartsWith("At this pace: limit ~", rows[1].Trailing);
        Assert.EndsWith("(+30 %/h)", rows[1].Trailing);
        var compact = UsageMeterRows.CompactRows(new[] { reading }, pace, now)[0];
        Assert.StartsWith("50% left · out ~", compact.Trailing);
        Assert.False(compact.Warn);   // 100 minutes away
    }

    [Fact]
    public void AiuKeepsTheDecimalsThatMatter()
    {
        Assert.Equal("0.03", UsageCenter.Aiu(33_104_000));
        Assert.Equal("2.4", UsageCenter.Aiu(2_373_072_000));
        Assert.Equal("42", UsageCenter.Aiu(42_000_000_000));
    }

    // MARK: - Which providers the island's one line is for

    private static Reading R(string provider, double? used, double resets = 3_600)
    {
        if (used is not { } u) return new Reading(provider, "no ceiling");
        return new Reading(provider, "", windows: new[] { new UsageWindow("5h", u, DateTimeOffset.UtcNow.AddSeconds(resets)) });
    }

    private static HashSet<string> Set(params string[] s) => new(s);

    [Fact]
    public void TheIslandLineShowsWhatIsRunning()
    {
        var all = new[] { R("Codex", 26), R("Claude", 40) };
        Assert.Equal(new[] { "Claude" }, UsageCenter.Relevant(all, Set("Claude")).Select(r => r.Provider));
    }

    [Fact]
    public void WhatIsRunningComesFirst()
    {
        var all = new[] { R("Codex", 90), R("Claude", 40), R("Copilot", null) };
        Assert.Equal(new[] { "Claude", "Copilot", "Codex" },
                     UsageCenter.Relevant(all, Set("Claude", "Copilot")).Select(r => r.Provider));
    }

    [Fact]
    public void AProviderNearlyOutStaysOnTheLine()
    {
        var all = new[] { R("Codex", 84), R("Claude", 12) };
        Assert.Equal(new[] { "Claude", "Codex" }, UsageCenter.Relevant(all, Set("Claude")).Select(r => r.Provider));
        // …but only while the number still stands for something.
        var stale = new Reading("Codex", "", windows: new[] { new UsageWindow("5h", 99, DateTimeOffset.UtcNow.AddSeconds(-60)) });
        Assert.Equal(new[] { "Claude" }, UsageCenter.Relevant(new[] { stale, R("Claude", 12) }, Set("Claude")).Select(r => r.Provider));
    }

    [Fact]
    public void WithNothingRunningTheLastProviderStays()
    {
        var all = new[] { R("Codex", 26), R("Claude", 40) };
        Assert.Equal(new[] { "Claude" }, UsageCenter.Relevant(all, Set(), "Claude").Select(r => r.Provider));
        Assert.Equal(new[] { "Codex" }, UsageCenter.Relevant(all, Set()).Select(r => r.Provider));
        Assert.Empty(UsageCenter.Relevant(Array.Empty<Reading>(), Set()));
    }

    [Fact]
    public void AgentsMapOntoTheAccountTheySpendFrom()
    {
        Assert.Equal("Claude", UsageCenter.Provider("claude"));
        Assert.Equal("Claude", UsageCenter.Provider("cowork"));
        Assert.Equal("Codex", UsageCenter.Provider("codex"));
        Assert.Equal("Copilot", UsageCenter.Provider("copilot"));
        Assert.Null(UsageCenter.Provider("gemini"));
    }

    [Fact]
    public void ALookalikeIdSpendsFromNobody()
    {
        Assert.Null(UsageCenter.Provider("codex-fork"));
        Assert.Null(UsageCenter.Provider("claudette"));
        Assert.Null(UsageCenter.Provider("copilot-x"));
        Assert.Null(UsageCenter.Provider(""));
    }

    [Fact]
    public void SentencesGetTheWidthAndValuesKeepTheirColumn()
    {
        var rows = UsageMeterRows.Rows(new[]
        {
            new Reading("Claude", "~12k tok this 5h block", note: "the login file can't be read"),
            R("Codex", 26),
        }, new UsagePace());
        Assert.Equal(3, rows.Count);
        Assert.True(rows[0].Spans);                       // a provider with no ceiling
        Assert.True(rows[1].Spans);                       // its note
        Assert.Equal("the login file can't be read", rows[1].Trailing);
        Assert.False(rows[2].Spans);                      // a window with a meter
    }

    [Fact]
    public void TheMenuColumnsOpenOnlyWhenSomeRowUsesThem()
    {
        static double W(string s) => s.Length * 6;
        var copilotOnly = UsageMeterRows.MenuColumns(new[] { new Row("Copilot", "", null, "2.4 AIU today", Spans: true) }, W);
        Assert.Equal(0, copilotOnly.Window);
        Assert.Equal(0, copilotOnly.Meter);
        Assert.Equal(52, copilotOnly.Provider);
        var both = UsageMeterRows.MenuColumns(new[] { new Row("Codex", "5h", 40, "60% left") }, W);
        Assert.Equal(UsageMeterRows.WindowWidth, both.Window);
        Assert.Equal(UsageMeterRows.MeterWidth + 10, both.Meter);
        Assert.Equal(UsageMeterRows.MeterFill.Red, UsageMeterRows.FillFor(95));
        Assert.Equal(UsageMeterRows.MeterFill.Amber, UsageMeterRows.FillFor(80));
        Assert.Equal(UsageMeterRows.MeterFill.Ink, UsageMeterRows.FillFor(79.9));
        Assert.Equal(4, UsageMeterRows.FillWidth(1, 70, 4));   // a sliver, never nothing
        Assert.Equal(0, UsageMeterRows.FillWidth(0, 70, 4));
        Assert.Equal(70, UsageMeterRows.FillWidth(130, 70, 4));
    }

    [Fact]
    public void TheTooltipHoldsEveryProvider()
    {
        var readings = new[] { new Reading("Codex", "60% left", "weekly: 70% left"), new Reading("Copilot", "2.4 AIU today") };
        Assert.Equal("Codex\nweekly: 70% left", UsageMeterRows.Tooltip(readings, UsageMeterRows.Style.Menu));
        Assert.Equal("Codex 60% left\nweekly: 70% left\nCopilot 2.4 AIU today",
                     UsageMeterRows.Tooltip(readings, UsageMeterRows.Style.IslandFooter));
    }

    // MARK: - Claude's quota (parsing only — nothing here reaches the network)

    private const string Payload = """
    {"five_hour":{"utilization":33.0,"resets_at":"2026-09-16T17:00:00.528743+00:00"},
     "seven_day":{"utilization":13.0,"resets_at":"2026-09-20T00:59:59.951713+00:00"},
     "seven_day_opus":null,
     "extra_usage":{"is_enabled":false,"monthly_limit":null,"used_credits":null}}
    """;

    [Fact]
    public void QuotaParsesBothWindows()
    {
        var snap = ClaudeQuota.Parse(Payload, "someone")!;
        Assert.Equal(2, snap.Windows.Count);
        Assert.Equal("5h", snap.Windows[0].Name);
        Assert.Equal(33, snap.Windows[0].UsedPercent);
        Assert.Equal("weekly", snap.Windows[1].Name);
        Assert.NotNull(snap.Windows[1].ResetsAt);
        Assert.Equal("someone", snap.Account);
    }

    [Fact]
    public void QuotaTreatsUtilizationAsAPercentageNotAFraction()
    {
        var snap = ClaudeQuota.Parse("""{"five_hour":{"utilization":1.0,"resets_at":null}}""")!;
        Assert.Equal(1, snap.Windows[0].UsedPercent);
    }

    [Fact]
    public void QuotaSkipsWindowsTheAccountDoesNotHave()
    {
        var snap = ClaudeQuota.Parse("""{"five_hour":null,"seven_day":{"utilization":8.0,"resets_at":null}}""")!;
        Assert.Single(snap.Windows);
        Assert.Equal("weekly", snap.Windows[0].Name);
    }

    [Fact]
    public void QuotaWithNoWindowsIsNoReading()
    {
        Assert.Null(ClaudeQuota.Parse("""{"extra_usage":{}}"""));
        Assert.Null(ClaudeQuota.Parse("nonsense"));
    }

    /// One credential record, many logins. Claude Code keeps its own OAuth token
    /// beside an `accessToken` for **every MCP server the user has authorised**,
    /// so a search by key name returns whichever one comes first — and this token is
    /// put in an `Authorization` header to Anthropic. So the field is named and never
    /// searched for.
    [Fact]
    public void OnlyClaudesOwnTokenIsEverRead()
    {
        var real = T.El("""
            {"claudeAiOauth":{"accessToken":"sk-ant-oat01-real","expiresAt":0},
             "mcpOAuth":{"figma|abc":{"accessToken":"figd_thirdparty","clientSecret":"shh"},
                         "supabase|def":{"accessToken":"sbp_thirdparty"}}}
            """);
        Assert.Equal("sk-ant-oat01-real", ClaudeQuota.AccessToken(real));

        // Signed out of Claude, still holding other people's tokens: nothing leaves.
        var loggedOut = T.El("""
            {"mcpOAuth":{"figma|abc":{"accessToken":"figd_thirdparty"},
                         "supabase|def":{"accessToken":"sbp_thirdparty"},
                         "sentry|ghi":{"accessToken":"sntrys_thirdparty"}},
             "claudeAiOauth":{"accessToken":"","expiresAt":0}}
            """);
        Assert.Null(ClaudeQuota.AccessToken(loggedOut));
        Assert.True(ClaudeQuota.LoggedOut(loggedOut));
        Assert.False(ClaudeQuota.LoggedOut(real));

        // The file form's own spellings still work; an unknown shape reads as nothing.
        Assert.Equal("sk-y", ClaudeQuota.AccessToken(T.El("""{"access_token":"sk-y"}""")));
        Assert.Null(ClaudeQuota.AccessToken(T.El("""{"accessToken":""}""")));
        Assert.Null(ClaudeQuota.AccessToken(T.El("""{"somethingElse":1}""")));
        // And what is kept of a credential holds none of the third-party tokens.
        var kept = ClaudeQuota.Credential.From(loggedOut);
        Assert.Null(kept.AccessToken);
        Assert.True(kept.HasClaudeSection);
        Assert.DoesNotContain("thirdparty", kept.ToString());
        Assert.DoesNotContain("sk-ant", ClaudeQuota.Credential.From(real).ToString());
    }

    [Fact]
    public void TheExpiryIsClaudesOwnOrNothing()
    {
        var mixed = T.El("""
            {"claudeAiOauth":{"accessToken":"sk-ant-oat01-real","expiresAt":0},
             "mcpOAuth":{"figma|abc":{"expiresAt":1000000}}}
            """);
        Assert.False(ClaudeQuota.Expired(mixed, Noon));
        Assert.Null(ClaudeQuota.Expiry(mixed));   // zero means no expiry, not 1970
    }

    [Fact]
    public void AnExpiredCredentialIsNotUsed()
    {
        Assert.True(ClaudeQuota.Expired(T.El("""{"claudeAiOauth":{"expiresAt":1000000}}"""), Noon));
        var future = (Noon.ToUnixTimeMilliseconds() + 60_000).ToString(CultureInfo.InvariantCulture);
        Assert.False(ClaudeQuota.Expired(T.El("{\"claudeAiOauth\":{\"expiresAt\":" + future + "}}"), Noon));
        Assert.False(ClaudeQuota.Expired(T.El("""{"no":"expiry"}"""), Noon));
        // Seconds, not milliseconds, are told apart by magnitude.
        Assert.Equal(Noon, ClaudeQuota.Expiry(Noon.ToUnixTimeSeconds()));
        Assert.Equal(Noon, ClaudeQuota.Expiry(Noon.ToUnixTimeMilliseconds()));
    }

    [Fact]
    public void TheUserAgentNamesBothProgrammes()
    {
        using var home = new TempDir("agentbar-ua");
        var ua = ClaudeQuota.UserAgent("1.19.0", home.Path);
        Assert.StartsWith("claude-code/", ua);
        Assert.Contains("AgentBar/1.19.0", ua);
        Assert.Equal("claude-code/2.1.0 AgentBar/1.19.0", ua);
    }

    [Fact]
    public void TheInstalledCLIVersionIsTheNewestNumerically()
    {
        using var home = new TempDir("agentbar-ver");
        home.Sub(".local/share/claude/versions/2.1.9");
        home.Sub(".local/share/claude/versions/2.1.10");
        home.Sub(".local/share/claude/versions/latest");
        Assert.Equal("2.1.10", ClaudeQuota.InstalledCLIVersion(home.Path));

        using var other = new TempDir("agentbar-ver2");
        other.File(".claude-work/.last-update-result.json", """{"version_from":"2.0.1","version_to":"2.0.5"}""");
        Assert.Equal("2.0.5", ClaudeQuota.InstalledCLIVersion(other.Path));
    }

    [Fact]
    public void TheKindComesFromTheSchemeAlone()
    {
        Assert.Equal("sk-ant-oat01-… token", ClaudeQuota.Kind("sk-ant-oat01-zz"));
        Assert.Equal("token of an unknown shape", ClaudeQuota.Kind("figd_abc"));
    }

    [Fact]
    public void TheServersMessageIsShortAndOnlyTheMessage()
    {
        Assert.Equal("bad token", ClaudeQuota.Message("""{"error":{"message":"bad token","type":"x"}}"""u8.ToArray()));
        Assert.Equal("nope", ClaudeQuota.Message("""{"message":"nope"}"""u8.ToArray()));
        Assert.Equal("denied", ClaudeQuota.Message("""{"error":"denied"}"""u8.ToArray()));
        Assert.Null(ClaudeQuota.Message("""{"error":""}"""u8.ToArray()));
        Assert.Null(ClaudeQuota.Message(null));
        var longText = new string('a', 200);
        Assert.Equal(new string('a', 120) + "…", ClaudeQuota.Message(System.Text.Encoding.UTF8.GetBytes("{\"message\":\"" + longText + "\"}")));
    }

    // MARK: - Saying why there is no number

    [Fact]
    public void EveryFailureHasASentenceAndACause()
    {
        ClaudeQuota.Status[] cases =
        {
            new ClaudeQuota.Status.Off(), new ClaudeQuota.Status.Asking(), new ClaudeQuota.Status.NoCredential(),
            new ClaudeQuota.Status.LoggedOut(), new ClaudeQuota.Status.NotAsked(), new ClaudeQuota.Status.Refused(5),
            new ClaudeQuota.Status.ExpiredToken(Noon), new ClaudeQuota.Status.Declined(401, null),
            new ClaudeQuota.Status.RateLimited(Noon), new ClaudeQuota.Status.Unreachable(), new ClaudeQuota.Status.Unexpected(503),
        };
        foreach (var status in cases)
        {
            var sentence = ClaudeQuota.Sentence(status, Noon);
            Assert.True(sentence.Length > 15, sentence);
            Assert.EndsWith(".", sentence);
        }
        Assert.Contains("login file", ClaudeQuota.Sentence(new ClaudeQuota.Status.Refused(5)));
        Assert.Contains("someone", ClaudeQuota.Sentence(new ClaudeQuota.Status.Ok(Noon, "someone"), Noon));
    }

    [Fact]
    public void TheMenuNoteAppearsOnlyWhenSomethingIsWrong()
    {
        Assert.Null(ClaudeQuota.ShortReason(new ClaudeQuota.Status.Off()));
        Assert.Null(ClaudeQuota.ShortReason(new ClaudeQuota.Status.Ok(Noon, null)));
        Assert.Equal("the login file can't be read", ClaudeQuota.ShortReason(new ClaudeQuota.Status.Refused(5)));
        ClaudeQuota.Status[] all =
        {
            new ClaudeQuota.Status.Asking(), new ClaudeQuota.Status.NoCredential(), new ClaudeQuota.Status.LoggedOut(),
            new ClaudeQuota.Status.NotAsked(), new ClaudeQuota.Status.ExpiredToken(Noon),
            new ClaudeQuota.Status.Declined(401, null), new ClaudeQuota.Status.RateLimited(Noon),
            new ClaudeQuota.Status.Unreachable(), new ClaudeQuota.Status.Refused(5),
        };
        foreach (var status in all) Assert.True((ClaudeQuota.ShortReason(status) ?? "").Length <= 34);
    }

    private static ClaudeQuota.Lookup Found(string json, string? account = null) =>
        new ClaudeQuota.Lookup.Found(ClaudeQuota.Credential.From(T.El(json)), account);

    [Fact]
    public void ATokenGivenOnPurposeWins()
    {
        var record = Found("""{"claudeAiOauth":{"accessToken":"from-the-cli"}}""", "someone");
        var mine = ClaudeQuota.Token("pasted-by-hand", record);
        Assert.Equal("pasted-by-hand", mine.Token);
        Assert.Equal("your own token", mine.Account);

        var cli = ClaudeQuota.Token(null, record);
        Assert.Equal("from-the-cli", cli.Token);
        Assert.Equal("someone", cli.Account);
        Assert.DoesNotContain("from-the-cli", cli.ToString());
    }

    [Fact]
    public void NoTokenSaysWhichKindOfNothing()
    {
        ClaudeQuota.Status? Failure(ClaudeQuota.Lookup lookup) => ClaudeQuota.Token(null, lookup).Failure;
        Assert.Equal(new ClaudeQuota.Status.NoCredential(), Failure(new ClaudeQuota.Lookup.Missing()));
        Assert.Equal(new ClaudeQuota.Status.Refused(5), Failure(new ClaudeQuota.Lookup.Refused(5)));
        Assert.Equal(new ClaudeQuota.Status.LoggedOut(), Failure(Found("""{"claudeAiOauth":{"accessToken":""}}""")));
        Assert.Equal(new ClaudeQuota.Status.NoCredential(), Failure(Found("""{"nothing":1}""")));
        Assert.Equal(new ClaudeQuota.Status.ExpiredToken(DateTimeOffset.FromUnixTimeSeconds(1_000_000)),
                     Failure(Found("""{"claudeAiOauth":{"accessToken":"long-lapsed","expiresAt":1000000}}""")));
    }

    [Fact]
    public void AQuestionNotAskedIsNotALoginNotThere()
    {
        Assert.Equal(new ClaudeQuota.Status.NotAsked(), ClaudeQuota.Token(null, new ClaudeQuota.Lookup.NotAsked()).Failure);
        Assert.Equal(new ClaudeQuota.Status.NoCredential(), ClaudeQuota.Token(null, new ClaudeQuota.Lookup.Missing()).Failure);
        Assert.Contains("Check now", ClaudeQuota.Sentence(new ClaudeQuota.Status.NotAsked()));
        Assert.Equal("pasted-by-hand", ClaudeQuota.Token("pasted-by-hand", new ClaudeQuota.Lookup.NotAsked()).Token);
    }

    // MARK: - The credential file (Windows: `.credentials.json`, never a Keychain)

    private static readonly Dictionary<string, string?> NoEnv = new();

    [Fact]
    public void TheCredentialIsReadFromEveryClaudeConfigDir()
    {
        using var home = new TempDir("agentbar-cred");
        Assert.IsType<ClaudeQuota.Lookup.Missing>(ClaudeQuota.ReadCredential(home.Path, NoEnv));
        home.Sub(".claude");
        home.File(".claude-work/.credentials.json",
                  """{"claudeAiOauth":{"accessToken":"oat-work","expiresAt":4102444800000},"mcpOAuth":{"x":{"accessToken":"other"}}}""");
        var found = Assert.IsType<ClaudeQuota.Lookup.Found>(ClaudeQuota.ReadCredential(home.Path, NoEnv));
        Assert.Equal(".claude-work", found.Account);
        Assert.Equal("oat-work", found.Credential.AccessToken);
        Assert.Equal("oat-work", ClaudeQuota.Token(null, found, Noon).Token);
        // The default directory, when it has one, comes first.
        home.File(".claude/.credentials.json", """{"claudeAiOauth":{"accessToken":"oat-main"}}""");
        Assert.Equal(".claude", Assert.IsType<ClaudeQuota.Lookup.Found>(ClaudeQuota.ReadCredential(home.Path, NoEnv)).Account);
    }

    [Fact]
    public void TheEnvironmentsConfigDirIsLookedAtFirst()
    {
        using var home = new TempDir("agentbar-cred-env");
        home.File(".claude/.credentials.json", """{"claudeAiOauth":{"accessToken":"default"}}""");
        var elsewhere = home.File("elsewhere/.credentials.json", """{"claudeAiOauth":{"accessToken":"relocated"}}""");
        var env = new Dictionary<string, string?> { ["CLAUDE_CONFIG_DIR"] = Path.GetDirectoryName(elsewhere) };
        var found = Assert.IsType<ClaudeQuota.Lookup.Found>(ClaudeQuota.ReadCredential(home.Path, env));
        Assert.Equal("relocated", found.Credential.AccessToken);
        Assert.Equal("elsewhere", found.Account);
    }

    [Fact]
    public void ABrokenCredentialFileIsPassedOver()
    {
        using var home = new TempDir("agentbar-cred-bad");
        home.File(".claude/.credentials.json", "{not json");
        home.File(".claude-two/.credentials.json", """{"claudeAiOauth":{"accessToken":"two"}}""");
        Assert.Equal("two", Assert.IsType<ClaudeQuota.Lookup.Found>(ClaudeQuota.ReadCredential(home.Path, NoEnv)).Credential.AccessToken);
    }

    [Fact]
    public void CandidatesNameEachLoginAndNeverItsToken()
    {
        using var home = new TempDir("agentbar-cand");
        home.File(".claude/.credentials.json", """{"claudeAiOauth":{"accessToken":"sk-ant-oat01-HIDDEN","expiresAt":0}}""");
        var lines = ClaudeQuota.Candidates(home.Path);
        Assert.Single(lines);
        Assert.StartsWith("login .claude: sk-ant-oat01-… token, written ", lines[0]);
        Assert.EndsWith("expires no expiry", lines[0]);
        Assert.DoesNotContain("HIDDEN", lines[0]);
    }

    // MARK: - The island's line, measured

    private static double NameW(string s) => s.Length * 6.0;
    private static double DigitsW(string s) => s.Length * 6.2;

    [Fact]
    public void TheIslandLineStatesItsOwnWidth()
    {
        var one = new[] { new Row("Claude", "", 16, "84% left") };
        var two = one.Append(new Row("Codex", "", 97, "3% left")).ToArray();
        var single = UsageMeterRows.CompactWidth(one, NameW, DigitsW);
        Assert.True(single > 60);
        Assert.True(UsageMeterRows.CompactWidth(two, NameW, DigitsW) > single);
        var bare = UsageMeterRows.CompactWidth(new[] { new Row("Claude", "", null, "~654k tok this 5h block") }, NameW, DigitsW);
        Assert.True(bare > 0);
        Assert.Equal(0, UsageMeterRows.CompactWidth(Array.Empty<Row>(), NameW, DigitsW));
    }

    [Fact]
    public void TheIslandLineStaysInsideTheWidthItIsGiven()
    {
        var rows = new[]
        {
            new Row("Codex", "", 42, "58% left"),
            new Row("Claude", "", null, "~605k tok this 5h block · resets 19:00 · the stored login is empty"),
        };
        const double given = 380;
        Assert.True(UsageMeterRows.CompactWidth(rows, NameW, DigitsW) > given);

        var placed = UsageMeterRows.CompactLayout(rows, given, NameW, DigitsW);
        Assert.NotEmpty(placed);
        foreach (var p in placed)
        {
            Assert.True(p.Width >= 0);
            Assert.True(p.X + p.Width <= given);
        }
        // The sentence is cut short at the edge rather than dropped.
        Assert.Equal(given, placed[^1].X + placed[^1].Width);
        Assert.Equal(UsageMeterRows.PieceKind.Trailing, placed[^1].Piece.Kind);
        Assert.Contains("605k", placed[^1].Piece.Text);

        var cramped = UsageMeterRows.CompactLayout(rows, 30, NameW, DigitsW);
        Assert.True(cramped.Count < placed.Count);
        foreach (var p in cramped)
        {
            Assert.True(p.Width > 0);
            Assert.True(p.X + p.Width <= 30);
        }

        var wide = UsageMeterRows.CompactLayout(rows, 10_000, NameW, DigitsW);
        Assert.Equal(placed.Count, wide.Count);
        Assert.Equal(UsageMeterRows.CompactWidth(rows, NameW, DigitsW), wide[^1].X + wide[^1].Width);
    }

    // MARK: - The signed-in web session

    [Fact]
    public void TheAccountComesFromTheOrganisationsCall()
    {
        var org = ClaudeWeb.Organization("""
            [{"uuid":"org-1","name":"Slevomat Group","capabilities":["chat"]},
             {"uuid":"org-2","name":"Personal"}]
            """)!.Value;
        Assert.Equal("org-1", org.Uuid);
        Assert.Equal("Slevomat Group", org.Name);
        Assert.Equal("org-9", ClaudeWeb.Organization("""[{"name":"no uuid"},{"uuid":"org-9"}]""")!.Value.Uuid);
        Assert.Null(ClaudeWeb.Organization("{}"));
        Assert.Null(ClaudeWeb.Organization("nonsense"));
    }

    [Fact]
    public void TheWebPathFailsInTheSameWords()
    {
        Assert.Equal(new ClaudeQuota.Status.LoggedOut(), ClaudeWebQuota.StatusFor(new ClaudeWeb.Failure.NoSession()));
        Assert.Equal(new ClaudeQuota.Status.Declined(401, null), ClaudeWebQuota.StatusFor(new ClaudeWeb.Failure.Declined(401)));
        Assert.Equal(new ClaudeQuota.Status.Unreachable(), ClaudeWebQuota.StatusFor(new ClaudeWeb.Failure.Unreachable()));
        Assert.Equal(new ClaudeQuota.Status.Unexpected(503), ClaudeWebQuota.StatusFor(new ClaudeWeb.Failure.Unexpected(503)));
    }

    [Fact]
    public void BothDoorsShareOneParser()
    {
        var snap = ClaudeQuota.Parse(Payload, "Personal")!;
        Assert.Equal(new[] { "5h", "weekly" }, snap.Windows.Select(w => w.Name));
        Assert.Equal("Personal", snap.Account);
    }

    [Fact]
    public void TheSessionCookieIsClaudesOwnAndAlive()
    {
        var now = Noon;
        ClaudeWeb.Cookie[] jar =
        {
            new("sessionKey", ".example.com", "nope", null),
            new("other", ".claude.ai", "nope", null),
            new("sessionKey", ".claude.ai", "", null),
            new("sessionKey", ".claude.ai", "sid-live", now.AddDays(30)),
        };
        Assert.Equal("sid-live", ClaudeWeb.PickSession(jar, now)!.Value.Value);
        Assert.Null(ClaudeWeb.PickSession(new[] { new ClaudeWeb.Cookie("sessionKey", "claude.ai", "x", now.AddSeconds(-1)) }, now));
        Assert.DoesNotContain("live", jar[3].ToString());
    }

    // MARK: - Numbers that came from somebody else's file

    [Fact]
    public void AResetTimeNobodyCouldMeetIsNotAResetTime()
    {
        var tail = Rollout(TokenCount("codex", primary: """{"used_percent":40,"window_minutes":300,"resets_at":1e19}"""));
        var usage = UsageCenter.CodexUsageOf(tail, Noon)!;
        Assert.Single(usage.Windows);
        Assert.Equal(40, usage.Windows[0].UsedPercent);
        Assert.Null(usage.Windows[0].ResetsAt);
        _ = UsageCenter.Signature(new Reading("codex", "", windows: usage.Windows));
    }

    [Fact]
    public void AnOrdinaryResetTimeStillArrives()
    {
        var tail = Rollout(TokenCount("codex", primary: Window(40, 300, Noon.AddSeconds(1800))));
        Assert.Equal(Noon.AddSeconds(1800), UsageCenter.CodexUsageOf(tail, Noon)!.Windows[0].ResetsAt);
    }

    [Fact]
    public void TheSignatureSeesAMeterMoveUnderTheSameSentence()
    {
        var a = new Reading("Codex", "same", windows: new[] { new UsageWindow("5h", 40, Noon) });
        var b = new Reading("Codex", "same", windows: new[] { new UsageWindow("5h", 41, Noon) });
        Assert.NotEqual(UsageCenter.Signature(a), UsageCenter.Signature(b));
    }
}

/// Claude's local half-measure: tokens in the current five-hour block. It reads the
/// quota switch (`ClaudeQuota.Enabled`), so it runs against a temporary prefs file,
/// in the collection every test touching `UsagePrefs` shares.
[Collection(UsagePrefsCollection.Name)]
public sealed class ClaudeLocalBlockTests : IDisposable
{
    private readonly TempDir prefs = new("agentbar-usage-prefs");
    private readonly AgentBar.Core.Awake.AwakePrefsStore saved = UsagePrefs.Store;

    public ClaudeLocalBlockTests() =>
        UsagePrefs.Store = new AgentBar.Core.Awake.AwakePrefsStore(Path.Combine(prefs.Path, "usage-prefs.json"));

    public void Dispose()
    {
        UsagePrefs.Store = saved;
        prefs.Dispose();
    }


    private static string Assistant(string id, DateTimeOffset at, long input, long output) =>
        "{\"type\":\"assistant\",\"timestamp\":\"" + at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)
        + "\",\"message\":{\"id\":\"" + id + "\",\"usage\":{\"input_tokens\":" + input + ",\"output_tokens\":" + output + "}}}";

    [Fact]
    public void TheLocalBlockCountsEachMessageOnceAndResumesWhereItStopped()
    {
        using var home = new TempDir("agentbar-block");
        var now = DateTimeOffset.UtcNow;
        var file = home.File(".claude/projects/-p/s.jsonl",
            Assistant("m1", now.AddMinutes(-5), 1000, 200) + "\n" + Assistant("m1", now.AddMinutes(-5), 1000, 200) + "\n");
        var center = new UsageCenter(home: home.Path);
        var r = center.ClaudeReading(null);
        Assert.NotNull(r);
        Assert.StartsWith("~1k tok this 5h block · resets ", r!.Text);
        Assert.Empty(r.Windows);
        // Appended bytes are read on the next pass, and only those.
        File.AppendAllText(file, Assistant("m2", now.AddMinutes(-1), 5800, 300) + "\n{\"type\":\"assist");
        Assert.StartsWith("~7k tok", center.ClaudeReading(null)!.Text);
        var (entries, consumed) = UsageCenter.TokenEntries(file, 0);
        Assert.Equal(2, entries.Count);
        Assert.True(consumed < new FileInfo(file).Length);   // the torn last line waits
    }

    [Fact]
    public void NoTranscriptsIsNoClaudeReading()
    {
        using var home = new TempDir("agentbar-block-none");
        Assert.Null(new UsageCenter(home: home.Path).ClaudeReading(null));
    }
}
