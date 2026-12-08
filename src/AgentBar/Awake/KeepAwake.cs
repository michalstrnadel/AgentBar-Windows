using System;
using System.Collections.Generic;
using System.Linq;
using System.Media;
using System.Windows.Threading;
using AgentBar.Core.Awake;
using Microsoft.Win32;

namespace AgentBar.Awake;

/// Keep PC Awake: gathers what `KeepAwakePolicy` needs, asks it, and applies the answer —
/// the power request, the battery watch, the presence nudge, the screen lock, sleep when
/// the agents are done and, when asked for, the closed-lid mode.
///
/// Turned on by a click (the island's cup, the shared menu, Settings), the shortcut (off
/// until switched on), or a trigger the person set up in Settings ▸ Awake Triggers. No
/// link, rule or agent turns it on, and nothing about it appears on screen by itself.
///
/// Lives on the UI thread: every public member is called there, and every event it
/// listens to is marshalled there.
public sealed class KeepAwake
{
    private static readonly Lazy<KeepAwake> shared = new(() => new KeepAwake());
    public static KeepAwake Shared => shared.Value;

    /// Fires when anything a surface shows may have changed.
    public event Action? Changed;

    public KeepAwakeMode? Mode { get; private set; }
    public KeepAwakeDecision Decision { get; private set; } = new();
    private IReadOnlyList<AwakeSession> sessions = Array.Empty<AwakeSession>();
    private DateTimeOffset? lastWorkAt;
    private bool wasWorking;
    /// When the current mode was started by a click.
    private DateTimeOffset? startedAt;
    /// "While agents work" started before any agent is working: how long the closed-lid
    /// half waits for one to start before it lets the lid sleep the PC again.
    public const double LidWaitForWork = 10 * 60;
    private bool userSessionActive = true;
    private readonly KeepAwakeAssertionHolder assertion = new();
    private readonly PresenceNudge nudge = new();
    private PowerSource.Watch? battery;
    private DispatcherTimer? timer;
    /// Polls the human idle clock while a lock or a sleep is waiting on it.
    private DispatcherTimer? idleTimer;
    /// Polls whether closed-lid mode still holds, while it runs.
    private DispatcherTimer? lidCheck;
    private bool started;
    private readonly KeepAwakeTriggerWatch triggerWatch = new();
    /// Triggers turned off by a click while they held; each waits for its condition to
    /// go away before it can hold again.
    private HashSet<KeepAwakeTrigger> snoozed = new();
    private TriggerHold? hold;
    /// The human idle time when AgentBar last locked the screen: no second lock until the
    /// person has been back.
    private double? lockedAtIdle;
    /// A sleep was asked for; nothing more until the PC wakes.
    private bool sleeping;
    /// Closed-lid mode was asked for with the current mode. Cleared when it ends for any
    /// reason; only another click starts it again — a UAC prompt must never appear
    /// because, say, the charger was plugged back in.
    private bool lidRequested;
    /// True only while handling the click that started a mode: the one moment a prompt
    /// is something the person just asked for.
    private bool inClick;
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;

    private KeepAwake() { }

    /// Restores a mode that was on when the app last quit, and starts listening for wake
    /// and user switches. Called once at launch, on the UI thread.
    public void Launch()
    {
        if (started) return;
        started = true;
        KeyboardLight.Shared.RestoreLeftover();
        // "Do nothing" on a lid close left by a session that never ended cleanly goes back
        // now, without a word, when no prompt is needed (`LidSleep`).
        LidSleep.Shared.RestoreLeftoverQuietly();
        if (KeepAwakePrefs.Mode() is { } saved)
        {
            if (saved.IsUntil && saved.End <= DateTimeOffset.Now)
            {
                KeepAwakePrefs.SetMode(null);
            }
            else
            {
                Mode = saved;
                startedAt = KeepAwakePrefs.Since();
            }
        }
        AwakeLog.Prune();
        SystemEvents.PowerModeChanged += (_, e) => dispatcher.BeginInvoke(() =>
        {
            if (e.Mode == PowerModes.Resume) sleeping = false;
            if (e.Mode != PowerModes.Suspend) Reevaluate();
        });
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Shutdown();
        ScreenLock.Shared.Changed += Reevaluate;
        triggerWatch.Changed += Reevaluate;
        SystemEvents.SessionSwitch += (_, e) =>
        {
            bool? active = e.Reason switch
            {
                SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect => false,
                SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect => true,
                _ => null,
            };
            if (active is not { } value) return;
            dispatcher.BeginInvoke(() =>
            {
                userSessionActive = value;
                Reevaluate();
            });
        };
        Reevaluate();
    }

    /// The app is quitting: the stretch ends in the log, and closed-lid mode lets go now
    /// rather than when the watcher notices. Safe to call more than once.
    public void Shutdown()
    {
        AwakeLog.Shared.Holding(null);
        LidSleep.Shared.Stop();
    }

    /// The real sessions, before any demo is merged in: a made-up request must never
    /// hold a real PC awake.
    public void Observe(IReadOnlyList<AwakeSession> sessions)
    {
        this.sessions = sessions;
        Reevaluate();
    }

    // MARK: - What a click does

    /// On by a click, or held by a trigger right now.
    public bool IsOn => Mode is not null || Decision.Trigger is not null;

    /// The cup: off → the last choice, on → off.
    public void Toggle()
    {
        if (IsOn) Stop(); else Start(KeepAwakePrefs.LastChoice());
    }

    public void Start(KeepAwakeChoice choice)
    {
        KeepAwakePrefs.SetLastChoice(choice);
        var now = DateTimeOffset.Now;
        SetMode(choice.Mode(now, KeepAwakePrefs.UntilMinutes()));
        startedAt = now;
        KeepAwakePrefs.SetSince(now);
        lastWorkAt = null;
        wasWorking = false;
        lidRequested = KeepAwakePrefs.Lid();
        inClick = true;
        Reevaluate();
        inClick = false;
    }

    /// What "Add 15 Minutes" adds.
    public const double ExtendStep = 15 * 60;

    /// "Add 15 Minutes": a running countdown gets longer instead of starting over, so the
    /// bar keeps its beginning and simply has more left. Only a deadline can be extended.
    /// A closed-lid session keeps the end its watcher was started with — moving that
    /// would take another start.
    public void Extend(double seconds = ExtendStep)
    {
        if (Mode is not { IsUntil: true } m) return;
        var now = DateTimeOffset.Now;
        SetMode(KeepAwakeMode.Until((m.End > now ? m.End : now).AddSeconds(seconds)));
        Reevaluate();
    }

    /// The deadline closed-lid mode was started with, when it runs.
    public DateTimeOffset? LidEndsAt => LidSleep.Shared.IsOn ? LidSleep.Shared.Deadline : null;

    /// The status line every Keep PC Awake menu opens with and the cup counts.
    public KeepAwakeStatusLine StatusLine =>
        IsOn ? KeepAwakeStatusLine.Make(Mode, Decision, startedAt, lastWorkAt) : KeepAwakeStatusLine.Off;

    /// A menu pick of the mode already on turns it off — the menu's toggle.
    public void Pick(KeepAwakeChoice choice)
    {
        if (CurrentChoice == choice) Stop(); else Start(choice);
    }

    /// Off. A trigger holding the PC up is snoozed until its condition goes away, so off
    /// means off.
    public void Stop()
    {
        if (Decision.Trigger?.Trigger is { } t) snoozed.Add(t);
        SetMode(null);
        lidRequested = false;
        LidSleep.Shared.ClearInterrupted();
        Reevaluate();
    }

    /// The global shortcut: the cup's click, with a sound to say which way it went, since
    /// nothing was clicked to look at.
    public void ToggleFromShortcut()
    {
        Toggle();
        (IsOn ? SystemSounds.Asterisk : SystemSounds.Beep).Play();
    }

    public KeepAwakeChoice? CurrentChoice => KeepAwakeChoices.Matching(Mode, KeepAwakePrefs.LastChoice());

    /// "Keep Screen On", from a menu or Settings.
    public void SetKeepDisplayOn(bool on)
    {
        KeepAwakePrefs.SetKeepDisplayOn(on);
        Reevaluate();
    }

    /// "Stay Awake With Lid Closed", from a menu or Settings. Switched on, it is a click
    /// asking for it now: if Keep Awake is off it starts with the last choice, and any
    /// prompt comes up inside this click. Switched off, the lid sleeps the PC again at once.
    public void SetLid(bool on)
    {
        KeepAwakePrefs.SetLid(on);
        if (!on)
        {
            lidRequested = false;
            Reevaluate();
            return;
        }
        if (!IsOn)
        {
            Start(KeepAwakePrefs.LastChoice());
        }
        else
        {
            lidRequested = true;
            inClick = true;
            Reevaluate();
            inClick = false;
        }
    }

    /// Settings changed something the decision reads (display, battery, nudge).
    public void SettingsChanged()
    {
        if (!KeepAwakePrefs.Lid()) lidRequested = false;
        Reevaluate();
    }

    // MARK: - Surface helpers

    /// A short summary for open-menu refreshes: changes whenever a row would.
    public string Signature
    {
        get
        {
            var minutes = Decision.EndsAt is { } e ? (int)((e - DateTimeOffset.Now).TotalSeconds / 60) : -1;
            return $"{CurrentChoice?.RawValue() ?? "off"}|{Decision.Reason}|{minutes}|{LidSleep.Shared.IsOn}"
                + $"|{KeepAwakePrefs.Settings().SleepWhenDone}";
        }
    }

    /// The menu badge: what is left, or where it is.
    public string? Badge
    {
        get
        {
            if (!IsOn) return null;
            if (Decision.Paused is not null) return "paused";
            if (Decision.Trigger is not null && Decision.EndsAt is null) return "auto";
            if (Decision.EndsAt is { } end) return KeepAwakePolicy.Badge((end - DateTimeOffset.Now).TotalSeconds);
            return Mode?.Kind switch
            {
                KeepAwakeModeKind.Indefinite => "∞",
                KeepAwakeModeKind.WhileAgentsWork => Decision.Working > 0 ? $"{Decision.Working}" : "armed",
                _ => null,
            };
        }
    }

    // MARK: - Applying the answer

    private void SetMode(KeepAwakeMode? m)
    {
        Mode = m;
        KeepAwakePrefs.SetMode(m);
    }

    private KeepAwakeInputs Inputs(DateTimeOffset now) => new()
    {
        Mode = Mode,
        Sessions = sessions,
        Now = now,
        LastWorkAt = lastWorkAt,
        Battery = battery is not null ? PowerSource.Reading() : null,
        UserSessionActive = userSessionActive,
        Settings = KeepAwakePrefs.Settings(),
        LowPower = PowerSource.BatterySaverOn(),
        ScreenLocked = ScreenLock.Shared.IsLocked,
        Trigger = hold,
    };

    public void Reevaluate()
    {
        var now = DateTimeOffset.Now;
        // The grace runs from the moment work was last seen, which is the moment it
        // stopped: a session that worked for an hour without a state change is still
        // "working" until the poll that says otherwise.
        var workingNow = sessions.Any(s => KeepAwakePolicy.IsLocalWork(s, now));
        if (workingNow || wasWorking) lastWorkAt = now;
        wasWorking = workingNow;

        // Triggers: what holds, and which snoozes have run out.
        var triggers = KeepAwakePrefs.Triggers();
        triggerWatch.Update(triggers);
        var conditions = triggerWatch.Conditions(workingNow);
        var stillSnoozed = KeepAwakeTriggerPolicy.LiftSnoozes(snoozed, conditions);
        var lifted = snoozed.Except(stillSnoozed).ToList();
        snoozed = stillSnoozed;
        // The agents trigger snoozed during work comes back armed for the next agent, not
        // holding the grace of the work that was turned off.
        if (lifted.Contains(KeepAwakeTrigger.Agents) && Mode is null) lastWorkAt = null;
        hold = triggers.Any
            ? KeepAwakeTriggerPolicy.Hold(triggers, conditions, snoozed, KeepAwakeTriggerWatch.AppName)
            : null;

        // The battery is watched only while something could hold the PC up.
        if ((Mode is not null || hold is not null) && battery is null)
        {
            battery = new PowerSource.Watch(Reevaluate);
        }
        else if (Mode is null && hold is null && battery is not null)
        {
            battery.Dispose();
            battery = null;
        }

        var d = KeepAwakePolicy.Decide(Inputs(now));
        if (d.Expired)
        {
            SetMode(null);
            lidRequested = false;
            d = KeepAwakePolicy.Decide(Inputs(now));
        }
        var settings = KeepAwakePrefs.Settings();
        var locked = ScreenLock.Shared.IsLocked;
        assertion.Apply(d.Assertion, d.Reason);
        AwakeLog.Shared.Holding(LogKind(d));
        // A locked PC shows Away whatever moves the pointer.
        nudge.SetRunning(d.IsOn && settings.Nudge && !locked);
        KeyboardLight.Shared.SetActive(d.IsOn && KeepAwakePrefs.KeyboardDark());
        ApplyLid(d, now);
        ApplyLockAndSleep(d, settings, locked, now);

        timer?.Stop();
        timer = null;
        var next = KeepAwakePolicy.NextEvaluation(Inputs(now));
        if (LidWaitEnd(now) is { } wait && (LidSleep.Shared.IsOn || LidSleep.Shared.IsStarting))
            next = next is { } n && n < wait ? n : wait;
        if (next is { } at)
        {
            var delay = at.AddSeconds(0.5) - DateTimeOffset.Now;
            var t = new DispatcherTimer(DispatcherPriority.Normal, dispatcher)
            {
                Interval = delay > TimeSpan.Zero ? delay : TimeSpan.FromMilliseconds(10),
            };
            t.Tick += (_, _) =>
            {
                t.Stop();
                Reevaluate();
            };
            t.Start();
            timer = t;
        }

        var changed = d != Decision;
        Decision = d;
        if (changed) Changed?.Invoke();
    }

    private AwakeLog.Kind? LogKind(KeepAwakeDecision d)
    {
        if (!d.IsOn) return null;
        if (d.Trigger is not null) return AwakeLog.Kind.Trigger;
        return Mode?.Kind switch
        {
            KeepAwakeModeKind.WhileAgentsWork => AwakeLog.Kind.Agents,
            KeepAwakeModeKind.Until => AwakeLog.Kind.Timed,
            KeepAwakeModeKind.Indefinite => AwakeLog.Kind.Indefinite,
            _ => null,
        };
    }

    /// Locks the screen once you have been gone long enough, and puts the PC to sleep once
    /// the agents are done and you are gone. Both read the human idle clock, which nothing
    /// announces, so a light poll runs while either waits.
    private void ApplyLockAndSleep(KeepAwakeDecision d, KeepAwakeSettings settings, bool locked, DateTimeOffset now)
    {
        var idle = InputIdleClock.Seconds();
        if (lockedAtIdle is { } at && idle < at) lockedAtIdle = null; // back since the lock
        if (lockedAtIdle is null && ScreenLock.Shared.CanLock && KeepAwakePolicy.ShouldLock(d, settings, idle, locked))
        {
            lockedAtIdle = idle;
            ScreenLock.Shared.Lock();
        }

        var effective = Mode ?? hold?.Mode;
        // Not while an app asked to keep the PC up: a forced sleep would cut an export or
        // a download short. Read last — it is the expensive question.
        if (!sleeping
            && KeepAwakePolicy.ShouldSleepNow(effective, settings, d.Working, lastWorkAt, idle, now)
            && AppSleepRequestsProbe.NobodyAsking())
        {
            SleepNow();
            return;
        }

        var lockWaits = d.Assertion == KeepAwakeAssertion.SystemAndDisplay && settings.LockWhenAway && !locked
            && ScreenLock.Shared.CanLock;
        var sleepWaits = settings.SleepWhenDone && effective is { Kind: KeepAwakeModeKind.WhileAgentsWork }
            && lastWorkAt is not null && d.Working == 0 && !sleeping;
        if (lockWaits || sleepWaits)
        {
            if (idleTimer is null)
            {
                idleTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(15) };
                idleTimer.Tick += (_, _) => Reevaluate();
                idleTimer.Start();
            }
        }
        else
        {
            idleTimer?.Stop();
            idleTimer = null;
        }
    }

    /// The agents are done and nobody is here: end the mode and sleep. A closed-lid
    /// session is let go first — the lid does nothing while it holds — and the PC sleeps
    /// once the lid action is back.
    private void SleepNow()
    {
        sleeping = true;
        if (Mode is not null) SetMode(null);
        else lastWorkAt = null; // a trigger stays armed for the next agent
        lidRequested = false;
        var lid = LidSleep.Shared;
        var delay = lid.IsOn ? TimeSpan.FromSeconds(7) : TimeSpan.FromSeconds(0.5);
        // With the lid closed the watcher carries out the lid action as it puts it back;
        // a second request would land after the wake.
        var watcherSleeps = lid.IsOn && lid.LidClosedSleeps();
        if (lid.IsOn) lid.Stop();
        Reevaluate();
        if (watcherSleeps) return;
        var t = new DispatcherTimer(DispatcherPriority.Normal, dispatcher) { Interval = delay };
        t.Tick += (_, _) =>
        {
            t.Stop();
            if (sleeping) SystemSleep.Now();
        };
        t.Start();
    }

    /// While "while agents work" waits for its first agent after a click, the end of that
    /// wait; null once work has been seen or the wait is over.
    private DateTimeOffset? LidWaitEnd(DateTimeOffset now)
    {
        if (Mode is not { Kind: KeepAwakeModeKind.WhileAgentsWork } || lastWorkAt is not null || startedAt is not { } s) return null;
        var end = s.AddSeconds(LidWaitForWork);
        return end > now ? end : null;
    }

    /// Closed-lid mode starts only inside a click — the one moment a prompt is something
    /// the person just asked for. Once it ends — agents done, battery low, turned off — it
    /// stays ended until the next click.
    ///
    /// It holds while the mode holds the PC up, with one addition: "while agents work"
    /// clicked before any agent has started waits ten minutes for one, so the usual order
    /// — start it, start the agent, close the lid — works.
    ///
    /// macOS also ends it when the Mac runs hot (`thermalState >= .serious`). Windows
    /// offers a standard user no thermal state to read, so that end condition is missing
    /// here; the 12-hour deadline and the battery pause still bound it.
    private void ApplyLid(KeepAwakeDecision d, DateTimeOffset now)
    {
        var lid = LidSleep.Shared;
        try
        {
            if (lid.CheckStillHeld(now))
            {
                // Something else changed the lid action back. Putting it back takes
                // another click: the switch goes off and the menu says why.
                lidRequested = false;
                KeepAwakePrefs.SetLid(false);
                Changed?.Invoke();
                return;
            }
            // Only a mode a click started: a trigger never holds the lid open.
            var holding = Mode is not null && (d.IsOn || (d.Paused is null && LidWaitEnd(now) is not null));
            var wanted = lidRequested && holding;
            if (wanted && inClick && !lid.IsOn && !lid.IsStarting)
            {
                var deadline = Mode is { IsUntil: true } m ? m.End : now.AddSeconds(LidSleep.MaxDuration);
                lid.Start(deadline, ok =>
                {
                    // Cancelled or refused: the switch goes back off, so it never shows a
                    // lid mode that is not running.
                    if (!ok)
                    {
                        lidRequested = false;
                        KeepAwakePrefs.SetLid(false);
                    }
                    Reevaluate(); // starts the watch on it
                    Changed?.Invoke();
                });
                return;
            }
            if (!wanted || (!lid.IsOn && !lid.IsStarting))
            {
                lidRequested = false;
                if (lid.IsOn)
                {
                    lid.Stop();
                    Changed?.Invoke();
                }
            }
        }
        finally
        {
            WatchLid();
        }
    }

    /// Nothing announces the lid action changing, so while closed-lid mode runs a light
    /// poll reads it — two power-plan values every few seconds.
    private void WatchLid()
    {
        if (LidSleep.Shared.IsOn)
        {
            if (lidCheck is not null) return;
            lidCheck = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
            {
                Interval = TimeSpan.FromSeconds(LidSleep.PollSeconds),
            };
            lidCheck.Tick += (_, _) => Reevaluate();
            lidCheck.Start();
        }
        else
        {
            lidCheck?.Stop();
            lidCheck = null;
        }
    }
}
