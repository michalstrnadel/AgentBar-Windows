using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows.Threading;
using AgentBar.Core.Awake;

namespace AgentBar.Awake;

/// Reads which apps ask Windows not to sleep (`AppSleepRequests` holds the rules).
///
/// The per-app list exists only in `powercfg /requests`, and Windows answers it only to an
/// elevated process. AgentBar does not run elevated and will not ask to just to read a
/// list, so on a normal launch:
/// - the "an app asks to stay awake" trigger is unavailable (`CanName` is false, and the
///   Awake Triggers page hides it) — a platform gap, said rather than faked;
/// - "Sleep when the agents are done" still never cuts an export short: before sleeping it
///   reads the system-wide execution state (`CallNtPowerInformation`, no elevation),
///   which says whether anything at all holds the PC up. It cannot say who, so a driver's
///   request (an audio stream) also puts the sleep off — erring toward not sleeping.
public static class AppSleepRequestsProbe
{
    private static readonly Lazy<bool> elevated = new(() =>
    {
        try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
        catch { return false; }
    });

    /// The names can be read: AgentBar runs elevated.
    public static bool CanName => elevated.Value;

    /// The apps asking right now, by name; empty when they cannot be named.
    public static IReadOnlyList<string> Asking()
    {
        if (!CanName) return Array.Empty<string>();
        try
        {
            var psi = new ProcessStartInfo(Environment.ExpandEnvironmentVariables(@"%SystemRoot%\System32\powercfg.exe"), "/requests")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi);
            if (p is null) return Array.Empty<string>();
            var read = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(5000))
            {
                try { p.Kill(); } catch (InvalidOperationException) { }
                return Array.Empty<string>();
            }
            if (p.ExitCode != 0) return Array.Empty<string>();
            return AppSleepRequests.Asking(read.Result, Environment.ProcessPath ?? "");
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or AggregateException)
        {
            return Array.Empty<string>();
        }
    }

    /// Before a sleep: is anything asking? Named apps when they can be read; otherwise the
    /// aggregate, which is only meaningful while AgentBar itself holds nothing — and at
    /// the moment "Sleep When Done" fires, the mode's request has already been let go.
    public static bool NobodyAsking()
    {
        if (CanName) return Asking().Count == 0;
        var status = AwakeNative.CallNtPowerInformation(AwakeNative.SystemExecutionState, IntPtr.Zero, 0, out var state, sizeof(uint));
        if (status != 0) return false; // unknown: do not sleep on a guess
        return !AppSleepRequests.AnyoneAsking(state);
    }

    /// Calls `onChange` while the trigger is on. Windows announces no change to the list,
    /// so it is a slow poll, run off the UI thread, reporting only a changed list.
    public sealed class Watch : IDisposable
    {
        private readonly DispatcherTimer timer;
        private IReadOnlyList<string> last = Array.Empty<string>();
        private bool busy;

        /// The last list read, for `KeepAwakeTriggerWatch` to answer without a process run.
        public IReadOnlyList<string> Last => last;

        public Watch(Action onChange)
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(30) };
            async void Read()
            {
                if (busy || !CanName) return;
                busy = true;
                var now = await Task.Run(Asking);
                busy = false;
                if (System.Linq.Enumerable.SequenceEqual(now, last)) return;
                last = now;
                onChange();
            }
            timer.Tick += (_, _) => Read();
            timer.Start();
            Read(); // the first answer now, not in half a minute
        }

        public void Dispose() => timer.Stop();
    }
}
