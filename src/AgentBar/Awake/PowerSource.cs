using System;
using System.Windows.Threading;
using AgentBar.Core.Awake;
using Microsoft.Win32;

namespace AgentBar.Awake;

/// The battery, read from `GetSystemPowerStatus`. A PC without one reads null, so a
/// battery guard never trips on a desktop.
public static class PowerSource
{
    public static BatteryReading? Reading()
    {
        if (!AwakeNative.GetSystemPowerStatus(out var s)) return null;
        return PowerSourceReading.From(s.ACLineStatus, s.BatteryFlag, s.BatteryLifePercent);
    }

    /// Battery Saver (Energy Saver on Windows 11) is on — Windows' Low Power Mode.
    public static bool BatterySaverOn() =>
        AwakeNative.GetSystemPowerStatus(out var s) && PowerSourceReading.BatterySaverOn(s.SystemStatusFlag);

    /// Calls `handler` on the UI thread whenever the power situation changes — plugged
    /// in, unplugged, a percent gone, Battery Saver switched. Windows announces the
    /// first through `PowerModeChanged`; the percent it announces only on some
    /// machines, so a slow poll stands behind it and reports only what changed. Only
    /// installed while a mode or a trigger needs it: nobody needs the battery watched for
    /// a feature that is off.
    public sealed class Watch : IDisposable
    {
        private readonly Action handler;
        private readonly Dispatcher dispatcher;
        private readonly DispatcherTimer poll;
        private (BatteryReading?, bool) last;

        public Watch(Action handler)
        {
            this.handler = handler;
            dispatcher = Dispatcher.CurrentDispatcher;
            last = (Reading(), BatterySaverOn());
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            poll = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(60) };
            poll.Tick += (_, _) => CheckChanged();
            poll.Start();
        }

        private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.StatusChange) dispatcher.BeginInvoke(CheckChanged);
        }

        private void CheckChanged()
        {
            var now = (Reading(), BatterySaverOn());
            if (now == last) return;
            last = now;
            handler();
        }

        public void Dispose()
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            poll.Stop();
        }
    }
}
