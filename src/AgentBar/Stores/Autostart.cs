using System;
using Microsoft.Win32;
using Windows.ApplicationModel;

namespace AgentBar.Stores;

/// Start-at-login. The installer and the zip use the per-user Run key: no admin rights,
/// no scheduled task. The Store build cannot (its HKCU writes land in a private hive
/// Windows never reads at sign-in), so it switches the `StartupTask` its manifest
/// declares, which Settings ▸ Apps ▸ Startup also shows and can turn off.
public static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "AgentBar";
    /// `installer/msix/AppxManifest.xml`, `desktop:StartupTask TaskId`.
    private const string TaskId = "AgentBarStartup";

    public static bool Enabled
    {
        get
        {
            if (StorePackage.IsPackaged)
            {
                var state = StoreTask()?.State;
                return state is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;
            }
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue(ValueName) is not null;
            }
            catch { return false; }
        }
    }

    public static void SetEnabled(bool on)
    {
        if (StorePackage.IsPackaged)
        {
            // Off in Settings ▸ Apps ▸ Startup (DisabledByUser) stays off: only the person
            // can turn it back on there, and the switch then reads off again.
            var task = StoreTask();
            if (task is null) return;
            try
            {
                if (on) System.Threading.Tasks.Task.Run(async () => await task.RequestEnableAsync()).Wait(TimeSpan.FromSeconds(5));
                else task.Disable();
            }
            catch (Exception) { /* best effort, like the Run key */ }
            return;
        }
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (key is null) return;
            if (on)
            {
                var exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe)) key.SetValue(ValueName, $"\"{exe}\"");
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
        }
        catch { /* best effort */ }
    }

    /// Off the UI thread: a WinRT async awaited there would wait on itself.
    private static StartupTask? StoreTask()
    {
        try
        {
            return System.Threading.Tasks.Task.Run(async () => await StartupTask.GetAsync(TaskId)).Result;
        }
        catch (Exception) { return null; }
    }
}
