using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Threading;
using AgentBar.Core.Awake;
using Microsoft.Win32;

namespace AgentBar.Awake;

/// Watches what the triggers need: the charger (through `PowerSource`), displays, running
/// apps and the sleep requests other apps hold. Agents come from `KeepAwake`'s own
/// sessions. Only watches while a trigger that needs it is switched on.
///
/// It is the Win32 `IAwakeInputs`: `KeepAwakeTriggerConditions.Read` asks it only for
/// what a switched-on trigger needs.
public sealed class KeepAwakeTriggerWatch : IAwakeInputs, IDisposable
{
    public event Action? Changed;
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private PowerSource.Watch? power;
    private AppSleepRequestsProbe.Watch? requests;
    private DispatcherTimer? appPoll;
    private HashSet<string> lastApps = new();
    private bool displayHooked;
    private KeepAwakeTriggerSettings watching = new();
    private bool started;

    public void Update(KeepAwakeTriggerSettings s)
    {
        if (started && s.Equals(watching)) return;
        started = true;
        watching = s;
        power?.Dispose();
        power = s.Charger ? new PowerSource.Watch(Fire) : null;
        requests?.Dispose();
        requests = s.Asking && AppSleepRequestsProbe.CanName ? new AppSleepRequestsProbe.Watch(Fire) : null;
        if (s.Display && !displayHooked)
        {
            SystemEvents.DisplaySettingsChanged += OnDisplays;
            displayHooked = true;
        }
        else if (!s.Display && displayHooked)
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplays;
            displayHooked = false;
        }
        // Windows announces no app launch to a standard user (the WMI process trace needs
        // elevation), so a light poll stands in for macOS's launch notifications, and
        // reports only a changed set.
        if (s.Apps.Count > 0 && appPoll is null)
        {
            lastApps = RunningAppKeys();
            appPoll = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(5) };
            appPoll.Tick += (_, _) =>
            {
                var now = RunningAppKeys();
                if (now.SetEquals(lastApps)) return;
                lastApps = now;
                Fire();
            };
            appPoll.Start();
        }
        else if (s.Apps.Count == 0 && appPoll is not null)
        {
            appPoll.Stop();
            appPoll = null;
        }
    }

    private void OnDisplays(object? sender, EventArgs e) => dispatcher.BeginInvoke(Fire);

    private void Fire() => Changed?.Invoke();

    /// Reads the conditions now. `agentsWorking` is the caller's.
    public KeepAwakeTriggerConditions Conditions(bool agentsWorking) =>
        KeepAwakeTriggerConditions.Read(this, watching, agentsWorking);

    // MARK: - IAwakeInputs

    /// A PC with no battery is always plugged in.
    public bool PluggedIn => PowerSource.Reading() is not { } r || !r.OnBattery;

    public bool ExternalDisplay => ExternalDisplayConnected();

    public IReadOnlySet<string> RunningApps => appPoll is not null ? lastApps : RunningAppKeys();

    public IReadOnlyList<string> AppsAsking => requests?.Last ?? (IReadOnlyList<string>)Array.Empty<string>();

    // MARK: - Reading the PC

    /// Any active display that is not the built-in panel. `QueryDisplayConfig` says what
    /// each one is; if it cannot, more than one monitor is the honest guess.
    public static bool ExternalDisplayConnected()
    {
        if (AwakeNative.GetDisplayConfigBufferSizes(AwakeNative.QDC_ONLY_ACTIVE_PATHS, out var pathCount, out var modeCount) == 0
            && pathCount > 0)
        {
            var paths = new byte[pathCount * AwakeNative.PathInfoSize];
            var modes = new byte[modeCount * AwakeNative.ModeInfoSize];
            if (AwakeNative.QueryDisplayConfig(AwakeNative.QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) == 0)
            {
                var techs = Enumerable.Range(0, (int)pathCount)
                    .Select(i => BitConverter.ToUInt32(paths, i * AwakeNative.PathInfoSize + AwakeNative.PathTargetOutputTechnologyOffset));
                return DisplayKinds.ExternalConnected(techs);
            }
        }
        return AwakeNative.GetSystemMetrics(AwakeNative.SM_CMONITORS) > 1;
    }

    /// The running processes, as app keys (`KeepAwakeTriggerPolicy.AppKey`).
    public static HashSet<string> RunningAppKeys()
    {
        var keys = new HashSet<string>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try { keys.Add(KeepAwakeTriggerPolicy.AppKey(p.ProcessName)); }
                catch (InvalidOperationException) { } // exited while we looked
            }
        }
        return keys;
    }

    /// The app's own name for an executable — its file description ("Visual Studio
    /// 2022") — or its file name.
    public static string AppName(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                if (!string.IsNullOrWhiteSpace(info.FileDescription)) return info.FileDescription.Trim();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        return AppSleepRequests.NameOfOwner(path);
    }

    public void Dispose()
    {
        power?.Dispose();
        requests?.Dispose();
        appPoll?.Stop();
        if (displayHooked) SystemEvents.DisplaySettingsChanged -= OnDisplays;
    }
}
