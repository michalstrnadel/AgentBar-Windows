using System.Globalization;

namespace AgentBar.Core.Awake;

/// What "keep the PC awake" means at this moment, worked out from plain values.
///
/// Caffeine-style apps (PowerToys Awake, Amphetamine on the Mac) keep a computer awake
/// for as long as you say. AgentBar can say something they cannot: *while your agents
/// work*. The rest — an hour, two, until a time, until you turn it off — is the familiar
/// set, so nobody has to keep a second app for it.
///
/// No WPF, Win32 or timers here: `KeepAwake` gathers the inputs, asks `Decide`, and
/// applies the answer. That keeps every rule below a test away from proven.
public enum KeepAwakeModeKind
{
    /// Awake while a session on this PC works, and `KeepAwakePolicy.Grace` after.
    WhileAgentsWork,
    /// Awake until a wall-clock moment. Wall clock, not a countdown: a PC that sleeps
    /// through the deadline anyway (lid closed) ends the mode on waking.
    Until,
    /// Awake until the person turns it off.
    Indefinite,
}

/// The live mode. A value: two modes with the same kind and end are equal.
public readonly record struct KeepAwakeMode(KeepAwakeModeKind Kind, DateTimeOffset End = default)
{
    public static KeepAwakeMode WhileAgentsWork => new(KeepAwakeModeKind.WhileAgentsWork);
    public static KeepAwakeMode Indefinite => new(KeepAwakeModeKind.Indefinite);
    public static KeepAwakeMode Until(DateTimeOffset end) => new(KeepAwakeModeKind.Until, end);

    public bool IsUntil => Kind == KeepAwakeModeKind.Until;
}

/// What a click remembers and the menu offers. "For 1 hour" is a choice; once made it
/// becomes `Until(now + 1h)`, so the mode itself never counts. The order is the menu's:
/// shortest first.
public enum KeepAwakeChoice
{
    WhileAgentsWork, FifteenMinutes, ThirtyMinutes, OneHour, TwoHours, UntilTime, Indefinite,
}

public static class KeepAwakeChoices
{
    public static readonly KeepAwakeChoice[] All =
    {
        KeepAwakeChoice.WhileAgentsWork, KeepAwakeChoice.FifteenMinutes, KeepAwakeChoice.ThirtyMinutes,
        KeepAwakeChoice.OneHour, KeepAwakeChoice.TwoHours, KeepAwakeChoice.UntilTime, KeepAwakeChoice.Indefinite,
    };

    /// The fixed spans, for the choices that are one.
    public static readonly KeepAwakeChoice[] Timed =
    {
        KeepAwakeChoice.FifteenMinutes, KeepAwakeChoice.ThirtyMinutes, KeepAwakeChoice.OneHour,
        KeepAwakeChoice.TwoHours,
    };

    /// The stored spelling, the same as the macOS raw values.
    public static string RawValue(this KeepAwakeChoice c) => c switch
    {
        KeepAwakeChoice.WhileAgentsWork => "whileAgentsWork",
        KeepAwakeChoice.FifteenMinutes => "fifteenMinutes",
        KeepAwakeChoice.ThirtyMinutes => "thirtyMinutes",
        KeepAwakeChoice.OneHour => "oneHour",
        KeepAwakeChoice.TwoHours => "twoHours",
        KeepAwakeChoice.UntilTime => "untilTime",
        _ => "indefinite",
    };

    public static KeepAwakeChoice? FromRaw(string? raw)
    {
        foreach (var c in All) if (c.RawValue() == raw) return c;
        return null;
    }

    /// `untilMinutes` is minutes past midnight for "Until 18:00".
    public static string Title(this KeepAwakeChoice c, int untilMinutes) => c switch
    {
        KeepAwakeChoice.WhileAgentsWork => "While Agents Work",
        KeepAwakeChoice.FifteenMinutes => "For 15 Minutes",
        KeepAwakeChoice.ThirtyMinutes => "For 30 Minutes",
        KeepAwakeChoice.OneHour => "For 1 Hour",
        KeepAwakeChoice.TwoHours => "For 2 Hours",
        KeepAwakeChoice.UntilTime => $"Until {KeepAwakePolicy.Clock(untilMinutes)}",
        _ => "Indefinitely",
    };

    public static KeepAwakeMode Mode(this KeepAwakeChoice c, DateTimeOffset now, int untilMinutes,
                                     TimeZoneInfo? zone = null) => c switch
    {
        KeepAwakeChoice.WhileAgentsWork => KeepAwakeMode.WhileAgentsWork,
        KeepAwakeChoice.FifteenMinutes => KeepAwakeMode.Until(now.AddSeconds(15 * 60)),
        KeepAwakeChoice.ThirtyMinutes => KeepAwakeMode.Until(now.AddSeconds(30 * 60)),
        KeepAwakeChoice.OneHour => KeepAwakeMode.Until(now.AddSeconds(3600)),
        KeepAwakeChoice.TwoHours => KeepAwakeMode.Until(now.AddSeconds(7200)),
        KeepAwakeChoice.UntilTime => KeepAwakeMode.Until(KeepAwakePolicy.NextOccurrence(untilMinutes, now, zone)),
        _ => KeepAwakeMode.Indefinite,
    };

    /// The choice a live mode came from, for the checkmark. A deadline cannot say which
    /// of the timed choices made it, so the caller passes what was last picked and a
    /// timed mode keeps that one ticked.
    public static KeepAwakeChoice? Matching(KeepAwakeMode? mode, KeepAwakeChoice lastChoice)
    {
        if (mode is not { } m) return null;
        return m.Kind switch
        {
            KeepAwakeModeKind.WhileAgentsWork => KeepAwakeChoice.WhileAgentsWork,
            KeepAwakeModeKind.Indefinite => KeepAwakeChoice.Indefinite,
            _ => Timed.Contains(lastChoice) || lastChoice == KeepAwakeChoice.UntilTime
                ? lastChoice : KeepAwakeChoice.UntilTime,
        };
    }
}

public readonly record struct BatteryReading(bool OnBattery, int Percent);

public sealed record KeepAwakeSettings
{
    public bool KeepDisplayOn { get; init; }
    public bool BatteryGuard { get; init; } = true;
    /// Pause below this percent on battery; `KeepAwakePolicy.AnyBattery` pauses on
    /// battery at all — "only while plugged in".
    public int BatteryFloor { get; init; } = 20;
    public bool Nudge { get; init; }
    /// Windows' Battery Saver is the Mac's Low Power Mode.
    public bool PauseInLowPower { get; init; } = true;
    /// Lock the screen after `LockAfter` seconds without input, while AgentBar holds
    /// the screen on.
    public bool LockWhenAway { get; init; }
    public double LockAfter { get; init; } = 10 * 60;
    /// "While agents work": put the PC to sleep once they are done and you are away.
    public bool SleepWhenDone { get; init; }

    /// AgentBar, not Windows, decides whether the screen stays on.
    public bool HoldsDisplay => KeepDisplayOn || Nudge;
}

public enum KeepAwakeAssertion
{
    None,
    /// The PC does not idle-sleep; the display may still turn off and lock.
    System,
    /// Neither the PC nor its display sleeps.
    SystemAndDisplay,
}

public enum KeepAwakePauseKind { Battery, OtherUser, LowPower }

public readonly record struct KeepAwakePause(KeepAwakePauseKind Kind, int Percent = 0)
{
    public static KeepAwakePause Battery(int percent) => new(KeepAwakePauseKind.Battery, percent);
    public static KeepAwakePause OtherUser => new(KeepAwakePauseKind.OtherUser);
    public static KeepAwakePause LowPower => new(KeepAwakePauseKind.LowPower);
}

public sealed record KeepAwakeDecision
{
    public KeepAwakeAssertion Assertion { get; set; } = KeepAwakeAssertion.None;
    /// One line for a tooltip or a menu row: what is happening and until when.
    public string Reason { get; set; } = "Off";
    /// When it stops by itself, if it will: a deadline, or the end of the grace.
    public DateTimeOffset? EndsAt { get; set; }
    public KeepAwakePause? Paused { get; set; }
    /// A timed mode whose deadline has passed — the coordinator clears it.
    public bool Expired { get; set; }
    /// Local sessions working (or waiting on you, within the cap) right now.
    public int Working { get; set; }
    /// The trigger holding the PC up, when no click did.
    public TriggerHold? Trigger { get; set; }

    public bool IsOn => Assertion != KeepAwakeAssertion.None;
}

/// What Keep Awake needs to know about one session. Plain values, so this unit does not
/// depend on the session model: the host maps each live session into one of these.
/// `Ts` is the state file's epoch seconds (0 when unknown).
public sealed record AwakeSession(string State, string? Entrypoint = null, bool Decayed = false, double Ts = 0)
{
    public bool IsWorking => State is "thinking" or "tool";
    /// An approval or a question is sitting in front of the human.
    public bool WaitsOnHuman => State is "permission" or "question";
}

public sealed record KeepAwakeInputs
{
    public KeepAwakeMode? Mode { get; init; }
    public IReadOnlyList<AwakeSession> Sessions { get; init; } = Array.Empty<AwakeSession>();
    public DateTimeOffset Now { get; init; }
    /// When work was last seen; the coordinator keeps it, so this stays pure.
    public DateTimeOffset? LastWorkAt { get; init; }
    public BatteryReading? Battery { get; init; }
    public bool UserSessionActive { get; init; } = true;
    public KeepAwakeSettings Settings { get; init; } = new();
    public bool LowPower { get; init; }
    public bool ScreenLocked { get; init; }
    /// A trigger that would hold the PC up; used only with no `Mode`.
    public TriggerHold? Trigger { get; init; }
}

public static class KeepAwakePolicy
{
    /// How long the PC stays up after the last agent stops. Claude Code enters `done`
    /// after every turn; five minutes covers reading the answer and typing the next
    /// prompt, and is short enough that a session left idle lets the PC sleep soon after.
    public const double Grace = 5 * 60;
    /// A request waiting on you is mid-work — the agent is blocked, not finished — but
    /// one nobody answers must not hold the PC up all night.
    public const double HumanWaitCap = 30 * 60;
    /// The battery floor that means "pause on battery at all".
    public const int AnyBattery = 100;

    /// Work on this PC. A cloud or ssh row (`entrypoint: "cloud"`) runs on a machine
    /// whose sleep is not ours, and a decayed row is already a guess.
    public static bool IsLocalWork(AwakeSession s, DateTimeOffset now)
    {
        if (s.Entrypoint == "cloud" || s.Decayed) return false;
        if (s.IsWorking) return true;
        if (s.WaitsOnHuman) return s.Ts <= 0 || now.ToUnixSeconds() - s.Ts < HumanWaitCap;
        return false;
    }

    public static KeepAwakeDecision Decide(KeepAwakeInputs i)
    {
        var d = new KeepAwakeDecision();
        var trigger = i.Mode is null ? i.Trigger : null;
        if ((i.Mode ?? trigger?.Mode) is not { } mode) return d;
        // Locked, the screen has nothing to show: it may sleep while the PC works.
        var kind = i.Settings.HoldsDisplay && !i.ScreenLocked
            ? KeepAwakeAssertion.SystemAndDisplay : KeepAwakeAssertion.System;
        d.Working = i.Sessions.Count(s => IsLocalWork(s, i.Now));

        switch (mode.Kind)
        {
            case KeepAwakeModeKind.Until:
                if (i.Now >= mode.End)
                {
                    d.Expired = true;
                    return d;
                }
                d.EndsAt = mode.End;
                d.Reason = $"Awake until {Clock(mode.End)} · {Left((mode.End - i.Now).TotalSeconds)}";
                break;
            case KeepAwakeModeKind.Indefinite:
                d.Reason = trigger is not null ? $"Awake while {trigger.Because}" : "Awake until you turn it off";
                break;
            default:
                if (d.Working > 0)
                {
                    d.Reason = d.Working == 1 ? "Awake while 1 agent works" : $"Awake while {d.Working} agents work";
                }
                else if (i.LastWorkAt is { } last && (i.Now - last).TotalSeconds < Grace)
                {
                    var end = last.AddSeconds(Grace);
                    d.EndsAt = end;
                    d.Reason = $"Agents done · sleeps in {Span((end - i.Now).TotalSeconds)}";
                }
                else
                {
                    // Armed by a trigger and nothing to hold up: that is simply off —
                    // the trigger is a setting, not a session.
                    if (trigger is not null) return new KeepAwakeDecision();
                    // Armed, nothing to hold up: the PC sleeps as usual until an agent starts.
                    d.Reason = "Waiting for an agent to start";
                    return d;
                }
                break;
        }
        d.Trigger = trigger;
        if (trigger is not null && mode.Kind == KeepAwakeModeKind.WhileAgentsWork) d.Reason += " · started by itself";

        // Paused, not ended: the mode stays, and comes back by itself.
        if (!i.UserSessionActive)
        {
            d.Paused = KeepAwakePause.OtherUser;
            d.Reason = "Paused — another user is signed in";
            return d;
        }
        if (i.Settings.BatteryGuard && i.Battery is { OnBattery: true } b
            && (i.Settings.BatteryFloor >= AnyBattery || b.Percent < i.Settings.BatteryFloor))
        {
            d.Paused = KeepAwakePause.Battery(b.Percent);
            d.Reason = i.Settings.BatteryFloor >= AnyBattery ? "Paused — on battery" : $"Paused — battery at {b.Percent}%";
            return d;
        }
        if (i.Settings.PauseInLowPower && i.LowPower)
        {
            d.Paused = KeepAwakePause.LowPower;
            d.Reason = "Paused — Battery Saver";
            return d;
        }
        d.Assertion = kind;
        if (i.ScreenLocked) d.Reason += " · locked";
        return d;
    }

    /// The next moment the answer can change without anything else happening: a
    /// deadline, the end of the grace, a waiting request reaching its cap, and — while a
    /// countdown shows — the next minute, so "42 min left" stays true.
    public static DateTimeOffset? NextEvaluation(KeepAwakeInputs i)
    {
        if ((i.Mode ?? i.Trigger?.Mode) is not { } mode) return null;
        var candidates = new List<DateTimeOffset>();
        var d = Decide(i);
        if (d.EndsAt is { } end)
        {
            candidates.Add(end);
            candidates.Add(i.Now.AddSeconds(60));
        }
        if (mode.Kind == KeepAwakeModeKind.WhileAgentsWork)
        {
            foreach (var s in i.Sessions)
                if (s.WaitsOnHuman && IsLocalWork(s, i.Now) && s.Ts > 0)
                    candidates.Add(FromUnixSeconds(s.Ts + HumanWaitCap));
        }
        var future = candidates.Where(c => c > i.Now).ToList();
        return future.Count == 0 ? null : future.Min();
    }

    /// Lock the screen now? Only while AgentBar holds the screen on — otherwise Windows'
    /// own screen timeout and sign-in settings decide — and only once per absence: a
    /// locked screen is not locked again.
    public static bool ShouldLock(KeepAwakeDecision d, KeepAwakeSettings settings, double humanIdle, bool locked) =>
        d.Assertion == KeepAwakeAssertion.SystemAndDisplay && settings.LockWhenAway && !locked
        && humanIdle >= settings.LockAfter;

    /// Put the PC to sleep now? "While agents work" with Sleep When Done: work was
    /// seen, none is left, the grace is over, and nobody has touched the PC for as long
    /// as the grace — it never sleeps a PC someone is using.
    public static bool ShouldSleepNow(KeepAwakeMode? mode, KeepAwakeSettings settings, int working,
                                      DateTimeOffset? lastWorkAt, double humanIdle, DateTimeOffset now)
    {
        if (!settings.SleepWhenDone || mode is not { Kind: KeepAwakeModeKind.WhileAgentsWork } || working != 0
            || lastWorkAt is not { } last) return false;
        return (now - last).TotalSeconds >= Grace && humanIdle >= Grace;
    }

    // MARK: - Words

    public static string Clock(int minutesPastMidnight)
    {
        var m = ((minutesPastMidnight % 1440) + 1440) % 1440;
        return $"{m / 60:00}:{m % 60:00}";
    }

    /// The local wall clock of `date` in `zone` (the machine's when null).
    public static string Clock(DateTimeOffset date, TimeZoneInfo? zone = null)
    {
        var local = TimeZoneInfo.ConvertTime(date, zone ?? TimeZoneInfo.Local);
        return Clock(local.Hour * 60 + local.Minute);
    }

    /// "42 min", "1 h 20 min", "under a minute".
    public static string Span(double seconds)
    {
        var minutes = (int)Math.Ceiling(seconds / 60);
        if (seconds < 60) return "under a minute";
        if (minutes < 60) return $"{minutes} min";
        int h = minutes / 60, m = minutes % 60;
        return m == 0 ? $"{h} h" : $"{h} h {m} min";
    }

    /// A clock face for a countdown: "4:05", "12:34", "1:02:03". Rounded up, so "For 15
    /// Minutes" starts at 15:00 and a second still to go reads 0:01.
    public static string Countdown(double seconds)
    {
        var total = Math.Max(0, (int)Math.Ceiling(seconds));
        int h = total / 3600, m = total % 3600 / 60, s = total % 60;
        return h > 0
            ? string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", h, m, s)
            : string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}", m, s);
    }

    /// "42 min left".
    public static string Left(double seconds) => $"{Span(seconds)} left";

    /// The short form for a menu badge: "42m", "1h 20m".
    public static string Badge(double seconds)
    {
        var minutes = Math.Max(1, (int)Math.Ceiling(seconds / 60));
        if (minutes < 60) return $"{minutes}m";
        int h = minutes / 60, m = minutes % 60;
        return m == 0 ? $"{h}h" : $"{h}h {m}m";
    }

    /// The next time the clock reads `minutesPastMidnight`, strictly after `now`: "Until
    /// 18:00" picked at 19:00 means tomorrow evening, not a mode that has already ended.
    public static DateTimeOffset NextOccurrence(int minutesPastMidnight, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var m = ((minutesPastMidnight % 1440) + 1440) % 1440;
        var localNow = TimeZoneInfo.ConvertTime(now, zone);
        DateTimeOffset At(DateTime day)
        {
            var wall = new DateTime(day.Year, day.Month, day.Day, m / 60, m % 60, 0, DateTimeKind.Unspecified);
            // A wall time the clocks skip over (spring forward) is read an hour later.
            if (zone.IsInvalidTime(wall)) wall = wall.AddHours(1);
            return new DateTimeOffset(wall, zone.GetUtcOffset(wall));
        }
        var today = At(localNow.Date);
        return today > now ? today : At(localNow.Date.AddDays(1));
    }

    public static double ToUnixSeconds(this DateTimeOffset d) => d.ToUnixTimeMilliseconds() / 1000.0;

    public static DateTimeOffset FromUnixSeconds(double s) => DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(s * 1000));
}
