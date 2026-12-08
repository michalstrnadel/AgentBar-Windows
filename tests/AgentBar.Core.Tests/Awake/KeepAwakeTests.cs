using AgentBar.Core.Awake;

namespace AgentBar.Core.Tests.Awake;

internal static class KA
{
    public static readonly DateTimeOffset T0 = DateTimeOffset.FromUnixTimeSeconds(1_000);

    public static AwakeSession Session(string state = "thinking", string? entrypoint = null, bool decayed = false,
                                       double ts = 1_000) => new(state, entrypoint, decayed, ts);

    public static KeepAwakeInputs Inputs(KeepAwakeMode? mode, IReadOnlyList<AwakeSession>? sessions = null,
                                         DateTimeOffset? now = null, DateTimeOffset? lastWorkAt = null,
                                         BatteryReading? battery = null, bool active = true,
                                         KeepAwakeSettings? settings = null, bool lowPower = false,
                                         bool locked = false, TriggerHold? trigger = null) => new()
    {
        Mode = mode,
        Sessions = sessions ?? Array.Empty<AwakeSession>(),
        Now = now ?? T0,
        LastWorkAt = lastWorkAt,
        Battery = battery,
        UserSessionActive = active,
        Settings = settings ?? new KeepAwakeSettings(),
        LowPower = lowPower,
        ScreenLocked = locked,
        Trigger = trigger,
    };

    public static AwakePrefsStore Suite() =>
        new(Path.Combine(Path.GetTempPath(), $"agentbar-keepawake-{Guid.NewGuid():N}.json"));
}

/// Keep PC Awake: what holds the PC up, for how long, and what lets it go.
public class KeepAwakePolicyTests
{
    private static readonly DateTimeOffset T0 = KA.T0;

    [Fact]
    public void OffHoldsNothing()
    {
        var d = KeepAwakePolicy.Decide(KA.Inputs(null));
        Assert.Equal(KeepAwakeAssertion.None, d.Assertion);
        Assert.False(d.IsOn);
        Assert.Null(KeepAwakePolicy.NextEvaluation(KA.Inputs(null)));
    }

    [Fact]
    public void OnlyLocalLiveWorkCounts()
    {
        Assert.True(KeepAwakePolicy.IsLocalWork(KA.Session(), T0));
        Assert.True(KeepAwakePolicy.IsLocalWork(KA.Session("tool"), T0));
        foreach (var s in new[] { KA.Session("done"), KA.Session("idle"), KA.Session("error"), KA.Session(entrypoint: "cloud") })
            Assert.False(KeepAwakePolicy.IsLocalWork(s, T0), s.ToString());
        Assert.False(KeepAwakePolicy.IsLocalWork(KA.Session(decayed: true), T0));
    }

    /// A request waiting on you is mid-work, but only for so long.
    [Fact]
    public void AWaitingRequestCountsUntilItsCap()
    {
        var waiting = KA.Session("permission", ts: 1_000);
        Assert.True(KeepAwakePolicy.IsLocalWork(waiting, T0.AddMinutes(29)));
        Assert.False(KeepAwakePolicy.IsLocalWork(waiting, T0.AddMinutes(31)));
        var next = KeepAwakePolicy.NextEvaluation(KA.Inputs(KeepAwakeMode.WhileAgentsWork, new[] { waiting }));
        Assert.Equal(T0.AddSeconds(KeepAwakePolicy.HumanWaitCap), next);
        Assert.True(KeepAwakePolicy.IsLocalWork(KA.Session("question", ts: 0), T0.AddDays(3)), "no ts: no cap to measure");
    }

    [Fact]
    public void WhileAgentsWorkHoldsWhileWorkingAndForTheGraceAfter()
    {
        var d = KeepAwakePolicy.Decide(KA.Inputs(KeepAwakeMode.WhileAgentsWork, new[] { KA.Session(), KA.Session("tool") }));
        Assert.Equal(KeepAwakeAssertion.System, d.Assertion);
        Assert.Equal(2, d.Working);
        Assert.Equal("Awake while 2 agents work", d.Reason);

        var done = KA.Session("done");
        var inGrace = KeepAwakePolicy.Decide(KA.Inputs(KeepAwakeMode.WhileAgentsWork, new[] { done }, now: T0.AddSeconds(120), lastWorkAt: T0));
        Assert.Equal(KeepAwakeAssertion.System, inGrace.Assertion);
        Assert.Equal(T0.AddSeconds(KeepAwakePolicy.Grace), inGrace.EndsAt);
        Assert.Equal("Agents done · sleeps in 3 min", inGrace.Reason);

        var after = KeepAwakePolicy.Decide(KA.Inputs(KeepAwakeMode.WhileAgentsWork, new[] { done },
                                                     now: T0.AddSeconds(KeepAwakePolicy.Grace + 1), lastWorkAt: T0));
        Assert.Equal(KeepAwakeAssertion.None, after.Assertion);
        Assert.Equal("Waiting for an agent to start", after.Reason);
        Assert.False(after.Expired, "the mode stays armed for the next agent");
    }

    /// Wall clock, not a countdown: a deadline that passed while the PC slept ends the
    /// mode on the first look after waking.
    [Fact]
    public void ADeadlineExpiresOnTheWallClock()
    {
        var end = T0.AddSeconds(3600);
        var running = KeepAwakePolicy.Decide(KA.Inputs(KeepAwakeMode.Until(end), now: T0.AddMinutes(18)));
        Assert.Equal(KeepAwakeAssertion.System, running.Assertion);
        Assert.Equal(end, running.EndsAt);
        Assert.EndsWith("· 42 min left", running.Reason);
        var woke = KeepAwakePolicy.Decide(KA.Inputs(KeepAwakeMode.Until(end), now: T0.AddHours(5)));
        Assert.True(woke.Expired);
        Assert.Equal(KeepAwakeAssertion.None, woke.Assertion);
    }

    [Fact]
    public void IndefiniteHoldsUntilTurnedOff()
    {
        var d = KeepAwakePolicy.Decide(KA.Inputs(KeepAwakeMode.Indefinite));
        Assert.Equal(KeepAwakeAssertion.System, d.Assertion);
        Assert.Null(d.EndsAt);
        Assert.Null(KeepAwakePolicy.NextEvaluation(KA.Inputs(KeepAwakeMode.Indefinite)));
    }

    [Fact]
    public void TheDisplayStaysOnWhenAskedOrWhenTheNudgeRuns()
    {
        Assert.Equal(KeepAwakeAssertion.SystemAndDisplay,
            KeepAwakePolicy.Decide(KA.Inputs(KeepAwakeMode.Indefinite, settings: new() { KeepDisplayOn = true })).Assertion);
        Assert.Equal(KeepAwakeAssertion.SystemAndDisplay,
            KeepAwakePolicy.Decide(KA.Inputs(KeepAwakeMode.Indefinite, settings: new() { Nudge = true })).Assertion);
    }

    /// Paused, not ended: the mode stays, and a pause never holds the PC up.
    [Fact]
    public void BatteryPausesOnlyOnBatteryBelowTheFloor()
    {
        var low = new BatteryReading(true, 15);
        var paused = KeepAwakePolicy.Decide(KA.Inputs(KeepAwakeMode.Indefinite, battery: low));
        Assert.Equal(KeepAwakePause.Battery(15), paused.Paused);
        Assert.Equal(KeepAwakeAssertion.None, paused.Assertion);
        Assert.Equal("Paused — battery at 15%", paused.Reason);
        Assert.Equal(KeepAwakeAssertion.System, KeepAwakePolicy.Decide(KA.Inputs(KeepAwakeMode.Indefinite, battery: new BatteryReading(false, 15))).Assertion);
        Assert.Equal(KeepAwakeAssertion.System, KeepAwakePolicy.Decide(KA.Inputs(KeepAwakeMode.Indefinite, battery: new BatteryReading(true, 20))).Assertion);
        Assert.Equal(KeepAwakeAssertion.System, KeepAwakePolicy.Decide(KA.Inputs(KeepAwakeMode.Indefinite, battery: null)).Assertion);
        Assert.Equal(KeepAwakeAssertion.System, KeepAwakePolicy.Decide(KA.Inputs(KeepAwakeMode.Indefinite, battery: low, settings: new() { BatteryGuard = false })).Assertion);
    }

    [Fact]
    public void AnotherUserPauses()
    {
        var d = KeepAwakePolicy.Decide(KA.Inputs(KeepAwakeMode.Indefinite, active: false));
        Assert.Equal(KeepAwakePause.OtherUser, d.Paused);
        Assert.Equal(KeepAwakeAssertion.None, d.Assertion);
    }

    [Fact]
    public void TheNextLookIsTheEarliestBoundary()
    {
        var end = T0.AddSeconds(3600);
        Assert.Equal(T0.AddSeconds(60), KeepAwakePolicy.NextEvaluation(KA.Inputs(KeepAwakeMode.Until(end))));
        var nearEnd = T0.AddSeconds(3590);
        Assert.Equal(end, KeepAwakePolicy.NextEvaluation(KA.Inputs(KeepAwakeMode.Until(end), now: nearEnd)));
    }

    [Fact]
    public void Words()
    {
        Assert.Equal("under a minute left", KeepAwakePolicy.Left(30));
        Assert.Equal("42 min left", KeepAwakePolicy.Left(42 * 60));
        Assert.Equal("1 h 20 min left", KeepAwakePolicy.Left(80 * 60));
        Assert.Equal("2 h left", KeepAwakePolicy.Left(120 * 60));
        Assert.Equal("42m", KeepAwakePolicy.Badge(42 * 60));
        Assert.Equal("1h 20m", KeepAwakePolicy.Badge(80 * 60));
        Assert.Equal("18:00", KeepAwakePolicy.Clock(18 * 60));
        Assert.Equal("09:05", KeepAwakePolicy.Clock(9 * 60 + 5));
        Assert.Equal("23:59", KeepAwakePolicy.Clock(-1));
    }

    /// "Until 18:00" picked at 19:00 is tomorrow evening, not a mode already over.
    [Fact]
    public void UntilATimeIsItsNextOccurrence()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Prague");
        DateTimeOffset At(int h, int m, int day = 8)
        {
            var wall = new DateTime(2026, 10, day, h, m, 0, DateTimeKind.Unspecified);
            return new DateTimeOffset(wall, zone.GetUtcOffset(wall));
        }
        Assert.Equal(At(18, 0), KeepAwakePolicy.NextOccurrence(18 * 60, At(9, 0), zone));
        Assert.Equal(At(18, 0, 9), KeepAwakePolicy.NextOccurrence(18 * 60, At(19, 0), zone));
        Assert.Equal(At(18, 0, 9), KeepAwakePolicy.NextOccurrence(18 * 60, At(18, 0), zone)); // exactly now is already past
        Assert.Equal("18:00", KeepAwakePolicy.Clock(At(18, 0), zone));
    }

    /// Across the autumn clock change the wall time stays the wall time.
    [Fact]
    public void UntilATimeKeepsTheWallClockAcrossDaylightSaving()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Prague");
        // 2026-10-25 03:00 CEST → 02:00 CET. Picked on the 24th at 20:00 for 18:00.
        var picked = new DateTimeOffset(2026, 10, 24, 20, 0, 0, TimeSpan.FromHours(2));
        var end = KeepAwakePolicy.NextOccurrence(18 * 60, picked, zone);
        Assert.Equal(new DateTimeOffset(2026, 10, 25, 18, 0, 0, TimeSpan.FromHours(1)), end);
    }

    [Fact]
    public void ChoicesBecomeModes()
    {
        var t0 = T0;
        Assert.Equal(KeepAwakeMode.Until(t0.AddSeconds(900)), KeepAwakeChoice.FifteenMinutes.Mode(t0, 0));
        Assert.Equal(KeepAwakeMode.Until(t0.AddSeconds(1800)), KeepAwakeChoice.ThirtyMinutes.Mode(t0, 0));
        Assert.Equal(KeepAwakeChoice.FifteenMinutes, KeepAwakeChoices.Matching(KeepAwakeMode.Until(t0), KeepAwakeChoice.FifteenMinutes));
        Assert.Equal(KeepAwakeMode.Until(t0.AddSeconds(3600)), KeepAwakeChoice.OneHour.Mode(t0, 0));
        Assert.Equal(KeepAwakeMode.Until(t0.AddSeconds(7200)), KeepAwakeChoice.TwoHours.Mode(t0, 0));
        Assert.Equal(KeepAwakeMode.WhileAgentsWork, KeepAwakeChoice.WhileAgentsWork.Mode(t0, 0));
        Assert.Equal(KeepAwakeMode.Indefinite, KeepAwakeChoice.Indefinite.Mode(t0, 0));
        Assert.Equal(KeepAwakeChoice.TwoHours, KeepAwakeChoices.Matching(KeepAwakeMode.Until(t0), KeepAwakeChoice.TwoHours));
        Assert.Equal(KeepAwakeChoice.UntilTime, KeepAwakeChoices.Matching(KeepAwakeMode.Until(t0), KeepAwakeChoice.Indefinite));
        Assert.Null(KeepAwakeChoices.Matching(null, KeepAwakeChoice.TwoHours));
    }

    [Fact]
    public void ChoiceTitlesAndRawValuesRoundTrip()
    {
        Assert.Equal("Until 07:30", KeepAwakeChoice.UntilTime.Title(7 * 60 + 30));
        Assert.Equal("While Agents Work", KeepAwakeChoice.WhileAgentsWork.Title(0));
        foreach (var c in KeepAwakeChoices.All) Assert.Equal(c, KeepAwakeChoices.FromRaw(c.RawValue()));
        Assert.Null(KeepAwakeChoices.FromRaw("nonsense"));
    }
}

public class KeepAwakePrefsTests
{
    [Fact]
    public void Defaults()
    {
        var d = KA.Suite();
        Assert.Equal(KeepAwakeChoice.WhileAgentsWork, KeepAwakePrefs.LastChoice(d));
        Assert.Equal(18 * 60, KeepAwakePrefs.UntilMinutes(d));
        Assert.Equal(new KeepAwakeSettings { KeepDisplayOn = false, BatteryGuard = true, BatteryFloor = 20, Nudge = false },
                     KeepAwakePrefs.Settings(d));
        Assert.True(KeepAwakePrefs.Settings(d).PauseInLowPower);
        Assert.False(KeepAwakePrefs.Settings(d).LockWhenAway, "a screen asked to stay on is not locked unasked");
        Assert.Equal(600, KeepAwakePrefs.Settings(d).LockAfter);
        Assert.False(KeepAwakePrefs.Settings(d).SleepWhenDone);
        Assert.False(KeepAwakePrefs.Shortcut(d), "no chord is claimed until asked for");
        Assert.Equal(new KeepAwakeTriggerSettings(), KeepAwakePrefs.Triggers(d));
        Assert.False(KeepAwakePrefs.Lid(d));
        Assert.Null(KeepAwakePrefs.Mode(d));
        Assert.True(KeepAwakePrefs.KeyboardDark(d), "the keys go dark unless that is switched off");
        KeepAwakePrefs.SetKeyboardDark(false, d);
        Assert.False(KeepAwakePrefs.KeyboardDark(d));
    }

    [Fact]
    public void RoundTrips()
    {
        var d = KA.Suite();
        try
        {
            KeepAwakePrefs.SetLastChoice(KeepAwakeChoice.TwoHours, d);
            KeepAwakePrefs.SetUntilMinutes(21 * 60 + 30, d);
            KeepAwakePrefs.SetKeepDisplayOn(true, d);
            KeepAwakePrefs.SetBatteryGuard(false, d);
            KeepAwakePrefs.SetBatteryFloor(30, d);
            KeepAwakePrefs.SetNudge(true, d);
            KeepAwakePrefs.SetLid(true, d);
            KeepAwakePrefs.SetLockWhenAway(true, d);
            KeepAwakePrefs.SetLockMinutes(15, d);
            KeepAwakePrefs.SetSleepWhenDone(true, d);
            KeepAwakePrefs.SetPauseInLowPower(false, d);
            KeepAwakePrefs.SetShortcut(true, d);

            // Read back from the file, not from memory: what survives a relaunch.
            var again = new AwakePrefsStore(d.FilePath);
            Assert.Equal(KeepAwakeChoice.TwoHours, KeepAwakePrefs.LastChoice(again));
            Assert.Equal(21 * 60 + 30, KeepAwakePrefs.UntilMinutes(again));
            Assert.Equal(new KeepAwakeSettings
            {
                KeepDisplayOn = true, BatteryGuard = false, BatteryFloor = 30, Nudge = true, LockWhenAway = true,
                LockAfter = 15 * 60, SleepWhenDone = true, PauseInLowPower = false,
            }, KeepAwakePrefs.Settings(again));
            Assert.True(KeepAwakePrefs.Lid(again));
            Assert.True(KeepAwakePrefs.Shortcut(again));
            foreach (var mode in new[] { KeepAwakeMode.WhileAgentsWork, KeepAwakeMode.Indefinite, KeepAwakeMode.Until(KA.T0) })
            {
                KeepAwakePrefs.SetMode(mode, d);
                Assert.Equal(mode, KeepAwakePrefs.Mode(new AwakePrefsStore(d.FilePath)));
            }
            KeepAwakePrefs.SetSince(KA.T0, d);
            Assert.Equal(KA.T0, KeepAwakePrefs.Since(d));
            KeepAwakePrefs.SetMode(null, d);
            Assert.Null(KeepAwakePrefs.Mode(d));
            Assert.Null(KeepAwakePrefs.Since(d)); // off forgets when it started
        }
        finally
        {
            File.Delete(d.FilePath);
        }
    }

    [Fact]
    public void OutOfRangeValuesFallBack()
    {
        var d = KA.Suite();
        KeepAwakePrefs.SetBatteryFloor(37, d);
        Assert.Equal(20, KeepAwakePrefs.Settings(d).BatteryFloor);
        KeepAwakePrefs.SetUntilMinutes(5000, d);
        Assert.Equal(1439, KeepAwakePrefs.UntilMinutes(d));
        KeepAwakePrefs.SetLockMinutes(7, d);
        Assert.Equal(10, KeepAwakePrefs.LockMinutes(d));
        d.Set("keepAwakeLastChoice", "nonsense");
        Assert.Equal(KeepAwakeChoice.WhileAgentsWork, KeepAwakePrefs.LastChoice(d));
        File.Delete(d.FilePath);
    }

    /// A torn or hand-edited file reads as defaults; it never throws into a click.
    [Fact]
    public void AnUnreadableFileReadsAsDefaults()
    {
        var path = Path.Combine(Path.GetTempPath(), $"agentbar-keepawake-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, "{\"keepAwakeDisplay\": tru");
        var d = new AwakePrefsStore(path);
        Assert.False(KeepAwakePrefs.Settings(d).KeepDisplayOn);
        File.WriteAllText(path, "{\"keepAwakeMode\": {\"kind\": \"until\", \"end\": \"soon\"}, \"keepAwakeBatteryFloor\": \"x\"}");
        d = new AwakePrefsStore(path);
        Assert.Null(KeepAwakePrefs.Mode(d));
        Assert.Equal(20, KeepAwakePrefs.Settings(d).BatteryFloor);
        File.Delete(path);
    }
}

/// Our own nudge must not convince AgentBar that you never leave.
public class InputIdleNudgeTests
{
    private static readonly DateTimeOffset T0 = KA.T0;

    [Fact]
    public void WithoutANudgeTheSystemIsRight() => Assert.Equal(42, InputIdle.HumanIdle(42, null, T0));

    [Fact]
    public void NothingSinceTheNudgeMeansStillAway()
    {
        // 30 s after our nudge, the system clock says 30 s: that was us.
        Assert.Equal(270, InputIdle.HumanIdle(30, (T0, 240), T0.AddSeconds(30)));
    }

    [Fact]
    public void ARealInputAfterTheNudgeWins()
    {
        // The person touched the touchpad 5 s ago, 25 s after the nudge.
        Assert.Equal(5, InputIdle.HumanIdle(5, (T0, 240), T0.AddSeconds(30)));
    }

    [Fact]
    public void TheNudgeWaitsForFourMinutesAndThePermission()
    {
        Assert.False(PresenceNudgePolicy.ShouldNudge(200, true));
        Assert.True(PresenceNudgePolicy.ShouldNudge(240, true));
        Assert.False(PresenceNudgePolicy.ShouldNudge(600, false));
    }
}

public class PowerSourceTests
{
    [Fact]
    public void ReadsPercentAndSource()
    {
        Assert.Equal(new BatteryReading(true, 18), PowerSourceReading.From(acLineStatus: 0, batteryFlag: 0, lifePercent: 18));
        Assert.Equal(new BatteryReading(false, 25), PowerSourceReading.From(1, 8, 25)); // charging
        Assert.Null(PowerSourceReading.From(1, 128, 255)); // a desktop: no system battery
        Assert.Null(PowerSourceReading.From(1, 255, 50)); // status unknown
        Assert.Null(PowerSourceReading.From(0, 1, 255)); // percent unknown
        Assert.Equal(new BatteryReading(false, 60), PowerSourceReading.From(255, 0, 60)); // AC unknown: nothing pauses on a guess
        Assert.True(PowerSourceReading.BatterySaverOn(1));
        Assert.False(PowerSourceReading.BatterySaverOn(0));
    }
}

/// The closed-lid mode's watcher command and its safety rules are built here; nothing
/// is ever written to a power plan in a test.
public class LidSleepTests
{
    private static LidSleepPolicy.LidWatchArgs Args(LidSleepPolicy.WatchMode mode = LidSleepPolicy.WatchMode.Watch) =>
        new(mode, 4242, 133_000_000_000_000_000, @"C:\Users\me\.agentbar\awake-lid.stop",
            @"C:\Users\me\.agentbar\awake-lid.json", 1_900_000_000,
            new Guid("381b4222-f694-41f0-9685-ff5bb260df2e"), new LidSleepPolicy.LidActions(1, 1));

    [Fact]
    public void TheWatcherCommandRoundTrips()
    {
        var a = Args();
        Assert.Equal(a, LidSleepPolicy.LidWatchArgs.Parse(a.ToArgs()));
        var line = a.CommandLine();
        Assert.StartsWith(LidSleepPolicy.WatchFlag + " --mode watch --pid 4242", line);
        Assert.Contains("1900000000", line);
        Assert.Contains(@"C:\Users\me\.agentbar\awake-lid.stop", line);
        foreach (var m in new[] { LidSleepPolicy.WatchMode.Apply, LidSleepPolicy.WatchMode.Restore })
            Assert.Equal(m, LidSleepPolicy.LidWatchArgs.Parse(Args(m).ToArgs())!.Mode);
    }

    /// A watcher handed anything it cannot read writes nothing at all.
    [Fact]
    public void AMalformedWatcherCommandIsRefused()
    {
        var good = Args().ToArgs().ToList();
        Assert.Null(LidSleepPolicy.LidWatchArgs.Parse(Array.Empty<string>()));
        Assert.Null(LidSleepPolicy.LidWatchArgs.Parse(good.Skip(1).ToList()));
        List<string> With(string key, string value)
        {
            var copy = good.ToList();
            copy[copy.IndexOf(key) + 1] = value;
            return copy;
        }
        Assert.Null(LidSleepPolicy.LidWatchArgs.Parse(With("--pid", "-1")));
        Assert.Null(LidSleepPolicy.LidWatchArgs.Parse(With("--ac", "7")));
        Assert.Null(LidSleepPolicy.LidWatchArgs.Parse(With("--scheme", "not-a-guid")));
        Assert.Null(LidSleepPolicy.LidWatchArgs.Parse(With("--mode", "sudo")));
        // The elevated watcher starts in System32: a relative path would land there.
        Assert.Null(LidSleepPolicy.LidWatchArgs.Parse(With("--stop", @"relative\awake-lid.stop")));
        Assert.Null(LidSleepPolicy.LidWatchArgs.Parse(good.Where(x => x != "--deadline").ToList()));
    }

    /// A path with a quote in it cannot break out of its quoting.
    [Fact]
    public void ArgumentsAreQuotedForTheCommandLine()
    {
        Assert.Equal("plain", LidSleepPolicy.QuoteArgument("plain"));
        Assert.Equal("\"\"", LidSleepPolicy.QuoteArgument(""));
        Assert.Equal("\"C:\\Users\\o neil\\x\"", LidSleepPolicy.QuoteArgument(@"C:\Users\o neil\x"));
        Assert.Equal("\"a\\\"b\"", LidSleepPolicy.QuoteArgument("a\"b"));
        // A trailing backslash is doubled so it does not escape the closing quote.
        Assert.Equal("\"C:\\dir with space\\\\\"", LidSleepPolicy.QuoteArgument(@"C:\dir with space\"));
        Assert.Equal("\"x\\\\\\\"y\"", LidSleepPolicy.QuoteArgument("x\\\"y"));
    }

    [Fact]
    public void ChangedBackUnderneathIsNoticedBeforeTheDeadlineOnly()
    {
        var now = DateTimeOffset.Now;
        var later = now.AddSeconds(600);
        Assert.True(LidSleepPolicy.WasTurnedOffUnderneath(true, later, now, held: false));
        Assert.False(LidSleepPolicy.WasTurnedOffUnderneath(true, later, now, held: true));
        Assert.False(LidSleepPolicy.WasTurnedOffUnderneath(true, now, later, held: false), "past the deadline the watcher did it");
        Assert.False(LidSleepPolicy.WasTurnedOffUnderneath(false, later, now, held: false));
    }

    [Fact]
    public void ALeftoverIsOnlyAMarkerWithDoNothingStillInPlaceFromSomebodyElse()
    {
        Assert.True(LidSleepPolicy.IsLeftover(true, true, false));
        Assert.False(LidSleepPolicy.IsLeftover(true, true, true));
        Assert.False(LidSleepPolicy.IsLeftover(true, false, false));
        Assert.False(LidSleepPolicy.IsLeftover(false, true, false), "somebody else's Do nothing is not ours to undo");
    }

    /// macOS regression: sleep stayed disabled for four days with no marker and nothing
    /// said so. Not ours to call a leftover — but said.
    [Fact]
    public void DoNothingWithNoMarkerIsStillSaid()
    {
        Assert.True(LidSleepPolicy.IsSleepOffElsewhere(false, true, false));
        Assert.False(LidSleepPolicy.IsSleepOffElsewhere(true, true, false), "that one is a leftover");
        Assert.False(LidSleepPolicy.IsSleepOffElsewhere(false, true, true));
        Assert.False(LidSleepPolicy.IsSleepOffElsewhere(false, false, false));
    }

    /// Only ours is put back: a value somebody changed in the meantime is theirs.
    [Fact]
    public void RestoreWritesOnlyWhereDoNothingIsStillInPlace()
    {
        var before = new LidSleepPolicy.LidActions(LidSleepPolicy.Sleep, LidSleepPolicy.Hibernate);
        Assert.Equal((LidSleepPolicy.Sleep, LidSleepPolicy.Hibernate),
            LidSleepPolicy.Restore(before, new(LidSleepPolicy.DoNothing, LidSleepPolicy.DoNothing)));
        Assert.Equal(((uint?)null, (uint?)LidSleepPolicy.Hibernate),
            LidSleepPolicy.Restore(before, new(LidSleepPolicy.ShutDown, LidSleepPolicy.DoNothing)));
        // It was Do nothing before: nothing to write.
        Assert.Equal(((uint?)null, (uint?)null),
            LidSleepPolicy.Restore(new(LidSleepPolicy.DoNothing, LidSleepPolicy.DoNothing), new(0, 0)));
    }

    /// macOS regression: the session ended with the lid closed and the Mac stayed up in
    /// the bag — the OS acts on the lid's event, which came while the action was off.
    [Fact]
    public void TheWatcherCarriesOutTheOldActionOnAClosedLid()
    {
        var restored = new LidSleepPolicy.LidActions(LidSleepPolicy.Sleep, LidSleepPolicy.Hibernate);
        Assert.Equal(LidSleepPolicy.AfterRestore.Nothing, LidSleepPolicy.ActionAfterRestore(false, true, restored));
        Assert.Equal(LidSleepPolicy.AfterRestore.Sleep, LidSleepPolicy.ActionAfterRestore(true, false, restored));
        Assert.Equal(LidSleepPolicy.AfterRestore.Hibernate, LidSleepPolicy.ActionAfterRestore(true, true, restored));
        // The person's own Do nothing on battery.
        Assert.Equal(LidSleepPolicy.AfterRestore.Nothing, LidSleepPolicy.ActionAfterRestore(true, true, new(1, 0)));
        // Shut down is softened to sleep.
        Assert.Equal(LidSleepPolicy.AfterRestore.Sleep, LidSleepPolicy.ActionAfterRestore(true, false, new(3, 3)));
    }

    [Fact]
    public void TheMarkerRoundTripsAndRefusesGarbage()
    {
        var m = new LidSleepPolicy.Marker(1_000, 2_000, new Guid("381b4222-f694-41f0-9685-ff5bb260df2e"),
                                          new LidSleepPolicy.LidActions(1, 2), Elevated: true);
        Assert.Equal(m, LidSleepPolicy.Marker.Parse(m.Json()));
        Assert.Null(LidSleepPolicy.Marker.Parse(null));
        Assert.Null(LidSleepPolicy.Marker.Parse("{\"started\":1"));
        Assert.Null(LidSleepPolicy.Marker.Parse("{\"started\":1,\"until\":2,\"scheme\":\"x\",\"ac\":1,\"dc\":1}"));
        Assert.Null(LidSleepPolicy.Marker.Parse("{\"started\":1,\"until\":2,\"scheme\":\"381b4222-f694-41f0-9685-ff5bb260df2e\",\"ac\":9,\"dc\":1}"));
    }

    [Fact]
    public void WindowsPathsAreJudgedTheSameOnAnyMachine()
    {
        Assert.True(LidSleepPolicy.IsFullyQualifiedWindowsPath(@"C:\x"));
        Assert.True(LidSleepPolicy.IsFullyQualifiedWindowsPath(@"\\server\share\x"));
        Assert.False(LidSleepPolicy.IsFullyQualifiedWindowsPath(@"C:x"));
        Assert.False(LidSleepPolicy.IsFullyQualifiedWindowsPath(@"x\y"));
    }
}

public class KeyboardLightPolicyTests
{
    [Fact]
    public void DarkOnlyWhileKeptAwakeAndAway()
    {
        Assert.False(KeyboardLightPolicy.ShouldBeDark(false, 3600, false));
        Assert.False(KeyboardLightPolicy.ShouldBeDark(false, 3600, true), "Keep Awake ending gives the light back");
        Assert.False(KeyboardLightPolicy.ShouldBeDark(true, 29, false));
        Assert.True(KeyboardLightPolicy.ShouldBeDark(true, 30, false));
    }

    [Fact]
    public void TheFirstKeystrokeBringsItBack()
    {
        Assert.True(KeyboardLightPolicy.ShouldBeDark(true, 5, true),
            "once dark it stays dark until the person is back, not merely under the threshold");
        Assert.False(KeyboardLightPolicy.ShouldBeDark(true, 0.3, true));
    }

    [Fact]
    public void OurOwnNudgeDoesNotCountAsComingBack()
    {
        // Four minutes away, then the nudge resets the system clock to zero.
        var now = DateTimeOffset.Now;
        var idle = InputIdle.HumanIdle(0.2, (now, 240), now);
        Assert.True(KeyboardLightPolicy.ShouldBeDark(true, idle, true));
    }
}

public class KeepAwakeBeyondTests
{
    private static readonly DateTimeOffset T0 = KA.T0;
    private const string Devenv = @"C:\Program Files\Microsoft Visual Studio\2022\Community\Common7\IDE\devenv.exe";
    private static readonly TriggerHold Vs = new(KeepAwakeTrigger.App(Devenv), KeepAwakeMode.Indefinite, "Visual Studio is running");

    [Fact]
    public void OnlyWhilePluggedInPausesOnAnyBattery()
    {
        var always = new KeepAwakeSettings { BatteryFloor = KeepAwakePolicy.AnyBattery };
        var d = KeepAwakePolicy.Decide(KA.Inputs(KeepAwakeMode.Indefinite, battery: new BatteryReading(true, 98), settings: always));
        Assert.Equal(KeepAwakePause.Battery(98), d.Paused);
        Assert.Equal("Paused — on battery", d.Reason);
        Assert.Equal(KeepAwakeAssertion.System, KeepAwakePolicy.Decide(KA.Inputs(KeepAwakeMode.Indefinite, battery: new BatteryReading(false, 98), settings: always)).Assertion);
        Assert.Equal(KeepAwakeAssertion.System, KeepAwakePolicy.Decide(KA.Inputs(KeepAwakeMode.Indefinite, battery: null, settings: always)).Assertion);
    }

    [Fact]
    public void BatterySaverPausesOnlyWhenAskedTo()
    {
        var d = KeepAwakePolicy.Decide(KA.Inputs(KeepAwakeMode.Indefinite, lowPower: true));
        Assert.Equal(KeepAwakePause.LowPower, d.Paused);
        Assert.Equal("Paused — Battery Saver", d.Reason);
        Assert.Equal(KeepAwakeAssertion.System,
            KeepAwakePolicy.Decide(KA.Inputs(KeepAwakeMode.Indefinite, settings: new() { PauseInLowPower = false }, lowPower: true)).Assertion);
    }

    [Fact]
    public void ALockedScreenMaySleepWhileThePcWorks()
    {
        var lit = new KeepAwakeSettings { KeepDisplayOn = true };
        Assert.Equal(KeepAwakeAssertion.SystemAndDisplay, KeepAwakePolicy.Decide(KA.Inputs(KeepAwakeMode.Indefinite, settings: lit)).Assertion);
        var locked = KeepAwakePolicy.Decide(KA.Inputs(KeepAwakeMode.Indefinite, settings: lit, locked: true));
        Assert.Equal(KeepAwakeAssertion.System, locked.Assertion);
        Assert.Equal("Awake until you turn it off · locked", locked.Reason);
    }

    [Fact]
    public void LocksOnceWhenYouLeaveAndOnlyWhileTheScreenIsHeld()
    {
        var lit = new KeepAwakeSettings { KeepDisplayOn = true };
        Assert.False(KeepAwakePolicy.ShouldLock(KeepAwakePolicy.Decide(KA.Inputs(KeepAwakeMode.Indefinite, settings: lit)), lit, 3600, false),
            "never unless switched on");
        lit = lit with { LockWhenAway = true };
        var held = KeepAwakePolicy.Decide(KA.Inputs(KeepAwakeMode.Indefinite, settings: lit));
        Assert.False(KeepAwakePolicy.ShouldLock(held, lit, 599, false));
        Assert.True(KeepAwakePolicy.ShouldLock(held, lit, 600, false));
        Assert.False(KeepAwakePolicy.ShouldLock(held, lit, 3600, true), "already locked");
        Assert.False(KeepAwakePolicy.ShouldLock(held, lit with { LockWhenAway = false }, 3600, false));
        var dark = new KeepAwakeSettings();
        var systemOnly = KeepAwakePolicy.Decide(KA.Inputs(KeepAwakeMode.Indefinite, settings: dark));
        Assert.False(KeepAwakePolicy.ShouldLock(systemOnly, dark, 3600, false),
            "the screen is Windows' to lock when AgentBar is not holding it on");
        // Ten minutes of absence, then our own nudge: the human clock still says away.
        var now = DateTimeOffset.Now;
        var idle = InputIdle.HumanIdle(1, (now, 600), now);
        Assert.True(KeepAwakePolicy.ShouldLock(held, lit, idle, false));
    }

    [Fact]
    public void SleepsOnlyWhenTheAgentsAreDoneAndNobodyIsHere()
    {
        var on = new KeepAwakeSettings { SleepWhenDone = true };
        var done = T0.AddSeconds(-KeepAwakePolicy.Grace);
        bool Sleep(KeepAwakeMode? mode, KeepAwakeSettings? s = null, int working = 0, DateTimeOffset? last = null,
                   bool noLast = false, double idle = 600) =>
            KeepAwakePolicy.ShouldSleepNow(mode, s ?? on, working, noLast ? null : last ?? done, idle, T0);
        Assert.True(Sleep(KeepAwakeMode.WhileAgentsWork));
        Assert.False(Sleep(KeepAwakeMode.WhileAgentsWork, new KeepAwakeSettings()), "off unless switched on");
        Assert.False(Sleep(KeepAwakeMode.WhileAgentsWork, working: 1), "an agent still works");
        Assert.False(Sleep(KeepAwakeMode.WhileAgentsWork, noLast: true), "no work was ever seen");
        Assert.False(Sleep(KeepAwakeMode.WhileAgentsWork, last: T0.AddSeconds(-60)), "still in the grace");
        Assert.False(Sleep(KeepAwakeMode.WhileAgentsWork, idle: 30), "someone is using the PC");
        Assert.False(Sleep(KeepAwakeMode.Indefinite) || Sleep(KeepAwakeMode.Until(T0.AddSeconds(60))), "only while agents work");
    }

    [Fact]
    public void ATriggerHoldsWithoutAClickAndSaysWhich()
    {
        var d = KeepAwakePolicy.Decide(KA.Inputs(null, trigger: Vs));
        Assert.Equal(KeepAwakeAssertion.System, d.Assertion);
        Assert.Equal(Vs, d.Trigger);
        Assert.Equal("Awake while Visual Studio is running", d.Reason);
        // A click beats a trigger: the mode speaks, and no trigger is named.
        var clicked = KeepAwakePolicy.Decide(KA.Inputs(KeepAwakeMode.Until(T0.AddSeconds(600)), trigger: Vs));
        Assert.Null(clicked.Trigger);
        Assert.StartsWith("Awake until", clicked.Reason);
        // Pauses still apply to a trigger.
        Assert.Equal(KeepAwakePause.LowPower, KeepAwakePolicy.Decide(KA.Inputs(null, lowPower: true, trigger: Vs)).Paused);
    }

    [Fact]
    public void TheAgentsTriggerIsOffUntilAnAgentWorks()
    {
        var agents = new TriggerHold(KeepAwakeTrigger.Agents, KeepAwakeMode.WhileAgentsWork, "an agent works");
        var idle = KeepAwakePolicy.Decide(KA.Inputs(null, trigger: agents));
        Assert.Equal(new KeepAwakeDecision(), idle); // armed is not on: no cup, no row, no assertion
        var working = KeepAwakePolicy.Decide(KA.Inputs(null, new[] { KA.Session() }, trigger: agents));
        Assert.Equal(KeepAwakeAssertion.System, working.Assertion);
        Assert.Equal("Awake while 1 agent works · started by itself", working.Reason);
        var grace = KeepAwakePolicy.Decide(KA.Inputs(null, lastWorkAt: T0.AddSeconds(-60), trigger: agents));
        Assert.True(grace.IsOn, "the grace after the last turn holds too");
    }
}

public class KeepAwakeTriggerPolicyTests
{
    private const string Devenv = @"C:\Program Files\Microsoft Visual Studio\2022\Community\Common7\IDE\devenv.exe";
    private static string Name(string id) => id == Devenv ? "Visual Studio" : id;
    private static readonly HashSet<KeepAwakeTrigger> None = new();

    [Fact]
    public void EachConditionHoldsAndReleases()
    {
        var s = new KeepAwakeTriggerSettings { Charger = true, Display = true, Apps = new[] { Devenv } };
        var c = new KeepAwakeTriggerConditions();
        Assert.Null(KeepAwakeTriggerPolicy.Hold(s, c, None, Name));
        c = c with { PluggedIn = true };
        Assert.Equal(KeepAwakeTrigger.Charger, KeepAwakeTriggerPolicy.Hold(s, c, None, Name)?.Trigger);
        c = c with { ExternalDisplay = true };
        Assert.Equal(KeepAwakeTrigger.Display, KeepAwakeTriggerPolicy.Hold(s, c, None, Name)?.Trigger);
        c = c with { RunningApps = new HashSet<string> { "devenv", "other" } };
        var app = KeepAwakeTriggerPolicy.Hold(s, c, None, Name);
        Assert.Equal(KeepAwakeTrigger.App(Devenv), app?.Trigger);
        Assert.Equal("Visual Studio is running", app?.Because);
        Assert.Equal(KeepAwakeMode.Indefinite, app?.Mode);
    }

    /// Apps that update into a new versioned folder keep their exe name.
    [Fact]
    public void AnAppIsItsExecutableNameWhereverItMoved()
    {
        Assert.Equal("discord", KeepAwakeTriggerPolicy.AppKey(@"C:\Users\me\AppData\Local\Discord\app-1.0.9\Discord.exe"));
        Assert.Equal("devenv", KeepAwakeTriggerPolicy.AppKey("devenv.EXE"));
        Assert.Equal("blender", KeepAwakeTriggerPolicy.AppKey("C:/Program Files/Blender/blender.exe"));
    }

    [Fact]
    public void SwitchedOffTriggersNeverHold()
    {
        var c = new KeepAwakeTriggerConditions
        {
            PluggedIn = true, ExternalDisplay = true, RunningApps = new HashSet<string> { "x" }, AgentsWorking = true,
        };
        Assert.Null(KeepAwakeTriggerPolicy.Hold(new KeepAwakeTriggerSettings(), c, None, Name));
    }

    [Fact]
    public void TheAgentsTriggerIsArmedAllTheTimeAndComesLast()
    {
        var s = new KeepAwakeTriggerSettings { Agents = true, Charger = true };
        Assert.Equal(KeepAwakeMode.WhileAgentsWork, KeepAwakeTriggerPolicy.Hold(s, new(), None, Name)?.Mode);
        Assert.Equal(KeepAwakeTrigger.Charger, KeepAwakeTriggerPolicy.Hold(s, new() { PluggedIn = true }, None, Name)?.Trigger);
    }

    [Fact]
    public void ASnoozeLastsUntilItsConditionGoesAway()
    {
        var s = new KeepAwakeTriggerSettings { Charger = true };
        var plugged = new KeepAwakeTriggerConditions { PluggedIn = true };
        Assert.Null(KeepAwakeTriggerPolicy.Hold(s, plugged, new HashSet<KeepAwakeTrigger> { KeepAwakeTrigger.Charger }, Name));
        Assert.Equal(new[] { KeepAwakeTrigger.Charger }, KeepAwakeTriggerPolicy.LiftSnoozes(new[] { KeepAwakeTrigger.Charger }, plugged));
        Assert.Empty(KeepAwakeTriggerPolicy.LiftSnoozes(new[] { KeepAwakeTrigger.Charger }, new()));
        Assert.Equal(new[] { KeepAwakeTrigger.Agents },
            KeepAwakeTriggerPolicy.LiftSnoozes(new[] { KeepAwakeTrigger.Agents }, new() { AgentsWorking = true }));
    }

    [Fact]
    public void TriggersRoundTripWithoutDuplicates()
    {
        var d = KA.Suite();
        KeepAwakePrefs.SetTriggers(new() { Agents = true, Display = true, Apps = new[] { @"C:\a.exe", @"C:\b.exe", @"c:\A.EXE" }, Asking = true }, d);
        Assert.Equal(new KeepAwakeTriggerSettings { Agents = true, Display = true, Apps = new[] { @"C:\a.exe", @"C:\b.exe" }, Asking = true },
                     KeepAwakePrefs.Triggers(new AwakePrefsStore(d.FilePath)));
        File.Delete(d.FilePath);
    }

    [Fact]
    public void AnAppAskingToStayAwakeHoldsAndNamesIt()
    {
        var s = new KeepAwakeTriggerSettings { Charger = true, Asking = true };
        var c = new KeepAwakeTriggerConditions { PluggedIn = true };
        Assert.Equal(KeepAwakeTrigger.Charger, KeepAwakeTriggerPolicy.Hold(s, c, None, Name)?.Trigger);
        c = c with { Asking = new[] { "Premiere Pro" } };
        var one = KeepAwakeTriggerPolicy.Hold(s, c, None, Name);
        Assert.Equal(KeepAwakeTrigger.Asking, one?.Trigger);
        Assert.Equal("Premiere Pro asks to stay awake", one?.Because);
        c = c with { Asking = new[] { "robocopy", "Firefox" } };
        Assert.Equal("robocopy and 1 more asks to stay awake", KeepAwakeTriggerPolicy.Hold(s, c, None, Name)?.Because);
        Assert.Equal(KeepAwakeTrigger.Charger,
            KeepAwakeTriggerPolicy.Hold(s, c, new HashSet<KeepAwakeTrigger> { KeepAwakeTrigger.Asking }, Name)?.Trigger);
        Assert.Empty(KeepAwakeTriggerPolicy.LiftSnoozes(new[] { KeepAwakeTrigger.Asking }, new()));
        Assert.Null(KeepAwakeTriggerPolicy.Hold(new(), c, None, Name));
    }

    private sealed class FakeInputs : IAwakeInputs
    {
        public int Reads;
        public bool PluggedIn { get { Reads++; return true; } }
        public bool ExternalDisplay { get { Reads++; return true; } }
        public IReadOnlySet<string> RunningApps { get { Reads++; return new HashSet<string> { "devenv" }; } }
        public IReadOnlyList<string> AppsAsking { get { Reads++; return new[] { "x" }; } }
    }

    /// A switched-off trigger costs nothing: no process walk, no display query.
    [Fact]
    public void OnlyWhatASwitchedOnTriggerNeedsIsRead()
    {
        var f = new FakeInputs();
        var none = KeepAwakeTriggerConditions.Read(f, new KeepAwakeTriggerSettings(), agentsWorking: true);
        Assert.Equal(0, f.Reads);
        Assert.True(none.AgentsWorking);
        Assert.False(none.PluggedIn || none.ExternalDisplay);
        var all = KeepAwakeTriggerConditions.Read(f, new() { Charger = true, Display = true, Apps = new[] { Devenv }, Asking = true }, false);
        Assert.Equal(4, f.Reads);
        Assert.True(all.PluggedIn && all.ExternalDisplay);
        Assert.Contains("devenv", all.RunningApps);
        Assert.Equal(new[] { "x" }, all.Asking);
    }

    [Fact]
    public void TheBuiltInPanelIsNotAnExternalDisplay()
    {
        Assert.False(DisplayKinds.ExternalConnected(new[] { DisplayKinds.Internal }));
        Assert.False(DisplayKinds.ExternalConnected(new[] { DisplayKinds.DisplayPortEmbedded }));
        Assert.True(DisplayKinds.ExternalConnected(new[] { DisplayKinds.Internal, 5u /* HDMI */ }));
        Assert.True(DisplayKinds.ExternalConnected(new[] { 10u /* DisplayPort */ }), "a desktop's monitor is external");
        Assert.False(DisplayKinds.ExternalConnected(Array.Empty<uint>()));
    }
}

public class AppSleepRequestsTests
{
    [Fact]
    public void SystemProcessesDoNotCountAppsDo()
    {
        Assert.Null(AppSleepRequests.Owner(@"C:\Windows\System32\svchost.exe"));
        Assert.Null(AppSleepRequests.Owner(@"\Device\HarddiskVolume3\Windows\System32\audiodg.exe"));
        Assert.Equal(@"\Device\HarddiskVolume3\Program Files\Adobe\Premiere Pro.exe",
            AppSleepRequests.Owner(@"\Device\HarddiskVolume3\Program Files\Adobe\Premiere Pro.exe"));
        Assert.Null(AppSleepRequests.Owner(""));
        Assert.Equal("Premiere Pro", AppSleepRequests.NameOfOwner(@"C:\Program Files\Adobe\Premiere Pro.exe"));
    }

    private const string Output = """
        DISPLAY:
        [PROCESS] \Device\HarddiskVolume3\Program Files\VideoLAN\VLC\vlc.exe
        Video Wake Lock

        SYSTEM:
        [DRIVER] Realtek High Definition Audio (HDAUDIO\FUNC_01&VEN_10EC)
        An audio stream is currently in use.
        [PROCESS] \Device\HarddiskVolume3\Program Files\Adobe\Premiere Pro.exe
        Exporting
        [PROCESS] \Device\HarddiskVolume3\Windows\System32\robocopy.exe
        [PROCESS] \Device\HarddiskVolume3\Tools\robocopy.exe
        [SERVICE] \Device\HarddiskVolume3\Windows\System32\svchost.exe (wuauserv)
        [PROCESS] \Device\HarddiskVolume3\Users\me\AppData\Local\AgentBar\AgentBar.exe
        AgentBar: Awake while 1 agent works
        [PROCESS] \Device\HarddiskVolume3\Users\me\.local\bin\claude.exe

        AWAYMODE:
        None.

        EXECUTION:
        None.

        PERFBOOST:
        None.
        """;

    [Fact]
    public void OnlySleepRequestsFromOthersCount()
    {
        var names = AppSleepRequests.Asking(Output.Replace("\n", "\r\n"), @"C:\Users\me\AppData\Local\AgentBar\AgentBar.exe");
        Assert.Equal(new[] { "Premiere Pro", "robocopy" }, names); // a video holding only the screen is not work
        Assert.Empty(AppSleepRequests.Asking("SYSTEM:\n[PROCESS] \\Device\\HarddiskVolume3\\Users\\me\\.local\\bin\\claude.exe\n", @"C:\x.exe"));
    }

    [Fact]
    public void TheAggregateCountsOnlyRequestsThatHoldThePcUp()
    {
        Assert.True(AppSleepRequests.AnyoneAsking(0x80000001));
        Assert.True(AppSleepRequests.AnyoneAsking(0x00000040));
        Assert.False(AppSleepRequests.AnyoneAsking(0x80000002), "a display-only request");
        Assert.False(AppSleepRequests.AnyoneAsking(0));
    }
}

public class AwakeLogTests
{
    private static readonly DateTimeOffset T0 = KA.T0;
    private static string NewFile() => Path.Combine(Path.GetTempPath(), $"awake-{Guid.NewGuid():N}.jsonl");

    [Fact]
    public void AStretchIsWrittenAtStartAndEndAndTheLastLineWins()
    {
        var path = NewFile();
        try
        {
            using var log = new AwakeLog(path);
            log.Holding(AwakeLog.Kind.Agents, T0);
            log.Holding(AwakeLog.Kind.Agents, T0.AddSeconds(60)); // same kind, same stretch
            log.Holding(null, T0.AddSeconds(3600));
            var all = AwakeLog.Read(path);
            Assert.Single(all);
            Assert.Equal(T0, all[0].Start);
            Assert.Equal(T0.AddSeconds(3600), all[0].End);
            Assert.Equal(AwakeLog.Kind.Agents, all[0].Kind);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ATornLineCostsOnlyItself()
    {
        var path = NewFile();
        try
        {
            File.WriteAllText(path, "{\"end\":2000,\"id\":\"a\",\"kind\":\"timed\",\"start\":1000}\n{\"end\":30\n");
            Assert.Equal(new[] { "a" }, AwakeLog.Read(path).Select(s => s.Id));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void StretchesAreClippedToTheRange()
    {
        var s = new[]
        {
            new AwakeLog.Stretch("a", T0, T0.AddSeconds(7200), AwakeLog.Kind.Agents),
            new AwakeLog.Stretch("b", T0.AddSeconds(7200), T0.AddSeconds(9000), AwakeLog.Kind.Timed),
        };
        var total = AwakeLog.Total(s, T0.AddSeconds(3600), T0.AddSeconds(8000));
        Assert.Equal(3600 + 800, total.All);
        Assert.Equal(3600, total.Agents);
    }

    [Fact]
    public void PruneDropsAMonthOldStretch()
    {
        var path = NewFile();
        try
        {
            var now = T0.AddDays(40);
            using var log = new AwakeLog(path);
            log.Holding(AwakeLog.Kind.Timed, T0);
            log.Holding(null, T0.AddSeconds(60));
            log.Holding(AwakeLog.Kind.Agents, now.AddSeconds(-60));
            log.Holding(null, now);
            AwakeLog.Prune(path, now);
            Assert.Equal(new[] { AwakeLog.Kind.Agents }, AwakeLog.Read(path).Select(s => s.Kind));
        }
        finally { File.Delete(path); }
    }

    /// The same line macOS writes reads here, so a log carried over still counts.
    [Fact]
    public void ALineIsTheSameShapeAsMacOSWrites()
    {
        var line = new AwakeLog.Stretch("x", T0, T0.AddSeconds(90), AwakeLog.Kind.Trigger).Json();
        Assert.Equal("{\"end\":1090,\"id\":\"x\",\"kind\":\"trigger\",\"start\":1000}", line);
        Assert.Null(AwakeLog.Stretch.Parse("{\"end\":10,\"id\":\"x\",\"kind\":\"trigger\",\"start\":20}"));
        Assert.Null(AwakeLog.Stretch.Parse("{\"end\":30,\"id\":\"x\",\"kind\":\"nap\",\"start\":20}"));
    }
}

/// The countdown: picking "For 15 Minutes" has to show, to the second, how long is left.
public class KeepAwakeStatusLineTests
{
    private static readonly DateTimeOffset T0 = KA.T0;

    private static KeepAwakeStatusLine Line(KeepAwakeMode? mode, IReadOnlyList<AwakeSession>? sessions = null,
                                            DateTimeOffset? now = null, DateTimeOffset? since = null, bool noSince = false,
                                            DateTimeOffset? lastWorkAt = null, BatteryReading? battery = null,
                                            TriggerHold? trigger = null)
    {
        var d = KeepAwakePolicy.Decide(KA.Inputs(mode, sessions, now: now ?? T0, lastWorkAt: lastWorkAt, battery: battery, trigger: trigger));
        return KeepAwakeStatusLine.Make(mode, d, noSince ? null : since ?? T0, lastWorkAt);
    }

    [Fact]
    public void AClockFace()
    {
        Assert.Equal("15:00", KeepAwakePolicy.Countdown(15 * 60));
        Assert.Equal("15:00", KeepAwakePolicy.Countdown(14 * 60 + 59.2)); // rounded up: never 0:00 while it holds
        Assert.Equal("1:05", KeepAwakePolicy.Countdown(65));
        Assert.Equal("0:01", KeepAwakePolicy.Countdown(0.4));
        Assert.Equal("0:00", KeepAwakePolicy.Countdown(-3));
        Assert.Equal("1:02:03", KeepAwakePolicy.Countdown(3723));
    }

    [Fact]
    public void ATimedChoiceCountsDownWithABar()
    {
        var end = T0.AddMinutes(15);
        var l = Line(KeepAwakeMode.Until(end), now: T0.AddMinutes(5));
        Assert.True(l.On);
        Assert.Equal(end, l.EndsAt);
        Assert.Equal("10:00 left", l.Headline(T0.AddMinutes(5)));
        Assert.Equal("9:59 left", l.Headline(T0.AddSeconds(5 * 60 + 1)));
        Assert.Equal(2.0 / 3, l.RemainingFraction(T0.AddMinutes(5))!.Value, 10);
        Assert.StartsWith("Until ", l.Detail);
        // No start (a relaunch that did not keep it): still counts, draws no bar.
        var noStart = Line(KeepAwakeMode.Until(end), noSince: true);
        Assert.Equal("15:00 left", noStart.Headline(T0));
        Assert.Null(noStart.RemainingFraction(T0));
    }

    [Fact]
    public void IndefiniteCountsUp()
    {
        var l = Line(KeepAwakeMode.Indefinite, now: T0.AddSeconds(3723));
        Assert.Equal("On for 1:02:03", l.Headline(T0.AddSeconds(3723.9)));
        Assert.Null(l.EndsAt);
        Assert.Null(l.RemainingFraction(T0));
        Assert.Equal("Until you turn it off", l.Detail);
    }

    [Fact]
    public void AgentsWorkingSayWhyAndTheGraceCountsDown()
    {
        var working = Line(KeepAwakeMode.WhileAgentsWork, new[] { KA.Session() });
        Assert.Equal(KeepAwakeClock.None, working.Clock);
        Assert.Equal("Awake while 1 agent works", working.Headline(T0));

        var done = Line(KeepAwakeMode.WhileAgentsWork, new[] { KA.Session("done") }, now: T0.AddSeconds(60), lastWorkAt: T0);
        Assert.Equal("Agents done", done.Title);
        Assert.Equal("4:00 left", done.Headline(T0.AddSeconds(60)));
        Assert.Equal(0.8, done.RemainingFraction(T0.AddSeconds(60))!.Value, 10);

        var armed = Line(KeepAwakeMode.WhileAgentsWork, now: T0.AddSeconds(3600));
        Assert.Equal("Waiting for an agent to start", armed.Headline(T0));
    }

    [Fact]
    public void PausedOffAndTriggersCountNothing()
    {
        var paused = Line(KeepAwakeMode.Until(T0.AddSeconds(600)), battery: new BatteryReading(true, 5));
        Assert.True(paused.Paused);
        Assert.Equal(KeepAwakeClock.None, paused.Clock);
        Assert.Equal("Paused — battery at 5%", paused.Headline(T0));
        Assert.Equal(KeepAwakeStatusLine.Off, Line(null));
        var held = Line(null, noSince: true,
                        trigger: new TriggerHold(KeepAwakeTrigger.Charger, KeepAwakeMode.Indefinite, "the charger is in"));
        Assert.True(held.On);
        Assert.Equal(KeepAwakeClock.None, held.Clock); // no click started it, so there is nothing to count from
        Assert.Equal("Awake while the charger is in", held.Headline(T0));
    }
}
