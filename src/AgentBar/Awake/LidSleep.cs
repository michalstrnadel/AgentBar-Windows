using AgentBar.Core.Home;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using AgentBar.Core.Awake;

namespace AgentBar.Awake;

/// Awake with the lid closed — the one part of Keep PC Awake that changes a setting
/// outside AgentBar. `LidSleepPolicy` explains the safety design; this is the part that
/// touches the power plan.
///
/// Elevation: writing the lid action is normally allowed for a standard user, so most
/// starts need no prompt at all. Where a policy forbids it (ERROR_ACCESS_DENIED), the
/// watcher is started elevated through UAC and writes the value itself — and that UAC
/// prompt appears only from `Start`, which `KeepAwake` calls only inside a click.
/// Nothing here ever prompts by itself.
public sealed class LidSleep
{
    private static readonly Lazy<LidSleep> shared = new(() => new LidSleep());
    public static LidSleep Shared => shared.Value;
    public static double MaxDuration => LidSleepPolicy.MaxDuration;
    public static int PollSeconds => LidSleepPolicy.PollSeconds;

    public bool IsOn { get; private set; }
    /// When the watcher puts the lid action back by itself, while it runs.
    public DateTimeOffset? Deadline { get; private set; }
    public bool IsStarting { get; private set; }
    /// Why the last start did not happen ("" when it did, or nothing was tried).
    public string LastError { get; private set; } = "";
    /// The last session ended because something else changed the lid action back.
    /// Cleared by the next start, or `ClearInterrupted`.
    public bool Interrupted { get; private set; }

    private Guid scheme;
    private LidSleepPolicy.LidActions previous;
    private bool elevatedSession;
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private LidSwitch? lidSwitch;

    public string StopFile => AgentBarHome.PathOf("awake-lid.stop");
    public string MarkerFile => AgentBarHome.PathOf("awake-lid.json");

    private LidSleep() { }

    /// This PC has a lid. A desktop has no closed-lid mode to offer; Settings hides it.
    public static bool IsAvailable => SystemSleep.LidPresent();

    /// The active plan is the one this session changed, and both its values still read
    /// "Do nothing".
    private bool Held() =>
        LidPlan.ActiveScheme() == scheme && LidPlan.Read(scheme) is { BothDoNothing: true };

    /// Ends the session if something else changed the lid action back. True when it did.
    public bool CheckStillHeld(DateTimeOffset? now = null)
    {
        if (!LidSleepPolicy.WasTurnedOffUnderneath(IsOn, Deadline, now ?? DateTimeOffset.Now, Held())) return false;
        Stop();
        Interrupted = true;
        return true;
    }

    public void ClearInterrupted() => Interrupted = false;

    private LidSleepPolicy.Marker? ReadMarker()
    {
        try { return File.Exists(MarkerFile) ? LidSleepPolicy.Marker.Parse(File.ReadAllText(MarkerFile)) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// "Do nothing" is still in place from a session this process did not start — after a
    /// restart, or a watcher that never ran.
    public bool HasLeftover =>
        ReadMarker() is { } m
        && LidSleepPolicy.IsLeftover(true, LidPlan.StillOurs(m.Scheme, m.Previous), IsOn || IsStarting);

    /// The active plan does nothing on a lid close and nothing says by whom.
    public bool SleepOffElsewhere =>
        LidPlan.ActiveScheme() is { } active && LidPlan.Read(active) is { } now
        && LidSleepPolicy.IsSleepOffElsewhere(File.Exists(MarkerFile), now.AnyDoNothing, IsOn || IsStarting);

    /// The lid is closed and the action that comes back when the session ends puts the PC
    /// to sleep — not a laptop whose own setting is "Do nothing".
    public bool LidClosedSleeps()
    {
        if (!IsOn) return false;
        lidSwitch ??= new LidSwitch();
        var onBattery = PowerSource.Reading() is { OnBattery: true };
        return LidSleepPolicy.ActionAfterRestore(lidSwitch.IsClosed == true, onBattery, previous)
            != LidSleepPolicy.AfterRestore.Nothing;
    }

    /// Starts it: "Do nothing" on a lid close, under the watcher. `completion` runs on the
    /// UI thread with whether it is now on. Call only from a click.
    public void Start(DateTimeOffset until, Action<bool> completion)
    {
        if (IsOn || IsStarting)
        {
            completion(IsOn);
            return;
        }
        IsStarting = true;
        LastError = "";
        Interrupted = false;
        lidSwitch ??= new LidSwitch(); // starts hearing the lid before it matters
        var now = DateTimeOffset.Now;
        var end = until < now.AddSeconds(MaxDuration) ? until : now.AddSeconds(MaxDuration);

        void Finish(bool ok, string error)
        {
            IsStarting = false;
            IsOn = ok;
            Deadline = ok ? end : null;
            LastError = ok ? "" : error;
            if (!ok) TryDelete(MarkerFile);
            // Always after the caller's own work, as an answer that arrives later would be:
            // `KeepAwake` re-evaluates from it, and must not do so from inside itself.
            dispatcher.BeginInvoke(() => completion(ok));
        }

        if (!LidSleepWatcher.Wired)
        {
            // Never unwatched: without the watcher's entry point there is no one to put
            // the lid action back after a crash, so the session does not begin.
            Finish(false, "The watcher is not set up in this build");
            return;
        }
        if (LidPlan.ActiveScheme() is not { } active || LidPlan.Read(active) is not { } before)
        {
            Finish(false, "Could not read the power plan");
            return;
        }
        scheme = active;
        previous = before;
        try { Directory.CreateDirectory(AgentBarHome.Root()); } catch (IOException) { }
        TryDelete(StopFile);

        var args = new LidSleepPolicy.LidWatchArgs(LidSleepPolicy.WatchMode.Watch, Environment.ProcessId,
            LidSleepWatcher.OwnStartTicks(), StopFile, MarkerFile, end.ToUnixTimeSeconds(), scheme, previous);
        var write = LidPlan.Write(scheme, LidSleepPolicy.DoNothing, LidSleepPolicy.DoNothing);
        if (write == AwakeNative.ERROR_SUCCESS)
        {
            elevatedSession = false;
            WriteMarker(now, end, elevated: false);
            // Never unwatched: no watcher, no session — the value goes straight back.
            if (!Launch(args, elevated: false))
            {
                LidPlan.Restore(scheme, previous);
                Finish(false, "Could not start the watcher");
                return;
            }
            Finish(true, "");
            return;
        }
        if (write != AwakeNative.ERROR_ACCESS_DENIED)
        {
            Finish(false, "Windows refused the change");
            return;
        }

        // A policy keeps the plan from a standard user: the watcher writes it, elevated.
        elevatedSession = true;
        WriteMarker(now, end, elevated: true);
        var applyArgs = args with { Mode = LidSleepPolicy.WatchMode.Apply };
        var target = scheme;
        Task.Run(() =>
        {
            string error;
            try
            {
                if (!Launch(applyArgs, elevated: true)) return (false, "Could not ask for permission");
                // The watcher writes it; wait until the plan says so.
                for (var i = 0; i < 30; i++)
                {
                    if (LidPlan.Read(target) is { BothDoNothing: true }) return (true, "");
                    System.Threading.Thread.Sleep(500);
                }
                error = "Windows refused the change";
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 1223)
            {
                // ERROR_CANCELLED: the person said no. Not an error worth a sentence.
                error = "Cancelled";
            }
            catch (Win32Exception)
            {
                error = "Windows refused the change";
            }
            return (false, error);
        }).ContinueWith(t => dispatcher.BeginInvoke(() =>
        {
            var (ok, error) = t.IsCompletedSuccessfully ? t.Result : (false, "Windows refused the change");
            if (!ok) WriteStop(); // a watcher that did start lets go
            Finish(ok, error);
        }));
    }

    /// Lets the lid sleep the PC again: the stop file for the watcher and, when the plan is
    /// ours to write, the values straight back — no prompt either way.
    public void Stop()
    {
        if (!IsOn) return;
        IsOn = false;
        Deadline = null;
        WriteStop();
        if (!elevatedSession) LidPlan.Restore(scheme, previous);
        TryDelete(MarkerFile);
    }

    /// At launch: "Do nothing" left in place by an earlier session is put back without a
    /// word when the plan is ours to write — nothing appears, so nothing opens on its own.
    /// One that needs elevation waits for **Restore…**.
    public void RestoreLeftoverQuietly()
    {
        if (IsOn || IsStarting || ReadMarker() is not { } m) return;
        if (!LidPlan.StillOurs(m.Scheme, m.Previous))
        {
            TryDelete(MarkerFile); // the watcher, or somebody, already did
            return;
        }
        if (m.Elevated) return;
        if (LidPlan.Restore(m.Scheme, m.Previous)) TryDelete(MarkerFile);
    }

    /// **Restore…**: puts back what an earlier session left. A click; when the plan needs
    /// elevation, this is where the UAC prompt appears.
    public void RestoreLeftover(Action<bool> completion)
    {
        if (ReadMarker() is not { } m)
        {
            completion(false);
            return;
        }
        if (LidPlan.Restore(m.Scheme, m.Previous) && !LidPlan.StillOurs(m.Scheme, m.Previous))
        {
            TryDelete(MarkerFile);
            completion(true);
            return;
        }
        var args = new LidSleepPolicy.LidWatchArgs(LidSleepPolicy.WatchMode.Restore, Environment.ProcessId,
            LidSleepWatcher.OwnStartTicks(), StopFile, MarkerFile, 0, m.Scheme, m.Previous);
        Task.Run(() =>
        {
            try { return Launch(args, elevated: true, wait: true) && !LidPlan.StillOurs(m.Scheme, m.Previous); }
            catch (Win32Exception) { return false; }
        }).ContinueWith(t => dispatcher.BeginInvoke(() =>
        {
            var ok = t.IsCompletedSuccessfully && t.Result;
            if (ok) TryDelete(MarkerFile);
            completion(ok);
        }));
    }

    private void WriteMarker(DateTimeOffset started, DateTimeOffset until, bool elevated)
    {
        var m = new LidSleepPolicy.Marker(started.ToUnixTimeSeconds(), until.ToUnixTimeSeconds(), scheme, previous, elevated);
        try { File.WriteAllText(MarkerFile, m.Json()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// Starts AgentBar's own exe as the watcher. Elevated goes through ShellExecute's
    /// "runas" verb — the UAC prompt — and throws Win32Exception 1223 when cancelled.
    private static bool Launch(LidSleepPolicy.LidWatchArgs args, bool elevated, bool wait = false)
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return false;
        ProcessStartInfo psi;
        if (elevated)
        {
            psi = new ProcessStartInfo(exe, args.CommandLine()) { UseShellExecute = true, Verb = "runas" };
        }
        else
        {
            psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in args.ToArgs()) psi.ArgumentList.Add(a);
        }
        try
        {
            using var p = Process.Start(psi);
            if (p is null) return false;
            if (wait) p.WaitForExit(30_000);
            return true;
        }
        catch (Win32Exception) when (!elevated)
        {
            return false;
        }
    }

    private void WriteStop()
    {
        try { File.WriteAllText(StopFile, "stop"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
