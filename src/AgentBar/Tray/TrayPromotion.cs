using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace AgentBar.Tray;

/// Windows 11 puts every new notification-area icon behind the ^ overflow, so picking
/// "Tray icon" in Appearance seemed to do nothing: the icon was there, out of sight.
/// Explorer keeps one key per icon under HKCU\Control Panel\NotifyIconSettings, and
/// `IsPromoted = 1` is the same switch "Taskbar settings ▸ Other system tray icons"
/// flips — OneDrive sets it for itself the same way.
///
/// It is set only when the person asked for the tray: once on the first launch that
/// shows it, and again each time they pick a mode with the tray in it. Hidden again
/// from Taskbar settings, it stays hidden until they pick the tray once more.
public static class TrayPromotion
{
    private const string Root = @"Control Panel\NotifyIconSettings";

    /// Explorer writes the key a moment after the icon first appears; look for it for a
    /// few seconds, off the UI thread, and give up quietly.
    public static void Promote(string? exePath = null)
    {
        var exe = exePath ?? Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return;
        Task.Run(async () =>
        {
            for (var i = 0; i < 20; i++)
            {
                try { if (TryPromote(exe)) return; } catch { return; }
                await Task.Delay(500);
            }
        });
    }

    /// True once our icon's key was found (and is promoted now).
    public static bool TryPromote(string exe)
    {
        using var root = Registry.CurrentUser.OpenSubKey(Root, writable: false);
        if (root is null) return false;
        foreach (var name in root.GetSubKeyNames())
        {
            using var key = root.OpenSubKey(name, writable: true);
            if (key?.GetValue("ExecutablePath") is not string path) continue;
            if (!string.Equals(path, exe, StringComparison.OrdinalIgnoreCase)) continue;
            if (key.GetValue("IsPromoted") is not int v || v != 1)
                key.SetValue("IsPromoted", 1, RegistryValueKind.DWord);
            return true;
        }
        return false;
    }
}
