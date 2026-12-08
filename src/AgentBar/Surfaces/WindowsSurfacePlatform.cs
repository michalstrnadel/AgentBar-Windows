using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using AgentBar.Core.Agents;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;
using AgentBar.Input;

namespace AgentBar.Surfaces;

/// The Win32 half of `AgentActions` (macOS `TerminalFocus` + `KeystrokeApprover` +
/// `NSWorkspace`): finding the window a session runs in, bringing it forward, and typing
/// an approval into it under `KeystrokeGate`'s discipline.
///
/// Where a session lives is found by walking its process ancestry (`ProcessAncestry`) to
/// the first process that owns a visible top-level window — Windows Terminal, conhost,
/// VS Code, Cursor. No Windows host lets another process select one of its tabs, so
/// `CanTargetTab` is false everywhere and every keystroke takes the window-level path.
public sealed class WindowsSurfacePlatform : ISurfacePlatform
{
    public static WindowsSurfacePlatform Shared { get; } = new();

    public void OpenAgent(Agent agent, IReadOnlyList<Session> sessions)
    {
        switch (agent.Open.Kind)
        {
            case AgentOpenKind.Url:
                OpenUrl(agent.Open.Target);
                break;
            case AgentOpenKind.App:
                if (FocusRunning(agent.Open.Exe)) return;
                TryStart(agent.Open.Exe);
                break;
            default:
                // A terminal agent: the newest local session's window, else the preferred
                // terminal itself.
                var s = sessions.FirstOrDefault(x => x.AgentId == agent.Id && x.Entrypoint != "cloud");
                if (s is not null) { FocusSession(s); return; }
                var preferred = TerminalApp.Preferred(sessions, t => true, SurfacePrefs.Shared.GetString(TerminalApp.PreferredKey));
                if (!FocusRunning(preferred.Exe)) TryStart(preferred.Exe);
                break;
        }
    }

    public void OpenUrl(string url)
    {
        // Only web links: a protocol handler named by a state file would be anyone's to
        // pick (`AgentActions.OpenableCloudUrl` decides; this is the second fence).
        if (!AgentActions.OpenableCloudUrl(url)) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    /// The window the session's process tree draws in, brought forward. `done` gets null:
    /// no host reports which tab is in front, and a guess would let a keystroke land in
    /// the wrong one.
    public void FocusSession(Session session, Action<string?>? done = null)
    {
        var hwnd = WindowFor(session);
        if (hwnd != IntPtr.Zero) TerminalWindow.BringToForeground(hwnd);
        else if (!string.IsNullOrEmpty(session.Cwd) && Directory.Exists(session.Cwd))
        {
            // No window to find (the session ended, or its host is elevated): the folder
            // in the preferred editor or Explorer is the nearest place it lived.
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{session.Cwd}\"") { UseShellExecute = true }); }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        }
        done?.Invoke(null);
    }

    public bool CanTargetTab(string termProgram) => TerminalFocusRules.CanTargetTab(termProgram);

    /// Windows asks no permission to send input. What it does refuse — SendInput into an
    /// elevated window from a normal one (UIPI) — is not something a prompt could grant.
    public bool KeystrokeTrusted => true;

    public void RequestKeystrokeAccess() { }

    /// Brings the session's window forward, then types `keys` one at a time, looking
    /// before each (`KeystrokeGate`): the first waits for the window to come forward, the
    /// rest give up the moment it loses focus; a held modifier is waited out, never typed
    /// through. Nothing is sent to any window but the session's own.
    public void SendKeystrokes(Session session, IReadOnlyList<ushort> keys, string? landedIn = null)
    {
        var hwnd = WindowFor(session);
        if (hwnd == IntPtr.Zero)
        {
            Log("AgentBar: no window found for the session; approval keystroke not sent");
            return;
        }
        TerminalWindow.BringToForeground(hwnd);
        var start = Uptime();
        var index = 0;
        var deadline = KeystrokeGate.Deadline(0, start);
        var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(KeystrokeGate.PollInterval) };
        timer.Tick += (_, _) =>
        {
            var now = Uptime();
            var phase = index == 0 ? KeystrokeGate.Phase.Activating : KeystrokeGate.Phase.MidSequence;
            var verdict = KeystrokeGate.Decide(phase, TerminalWindow.IsForeground(hwnd), HeldModifiers(), now, deadline);
            switch (verdict.Kind)
            {
                case KeystrokeGate.VerdictKind.Wait:
                    return;
                case KeystrokeGate.VerdictKind.GiveUp:
                    timer.Stop();
                    Log("AgentBar: approval keystroke not sent — " + verdict.Reason);
                    return;
            }
            Keyboard.Tap(keys[index]);
            index++;
            if (index >= keys.Count) { timer.Stop(); return; }
            deadline = KeystrokeGate.Deadline(index, now);
            timer.Interval = TimeSpan.FromSeconds(KeystrokeGate.KeyStagger);
        };
        timer.Start();
    }

    public void Log(string message) => Debug.WriteLine(message);

    /// The window a session lives in: its own process's, or the first ancestor's that
    /// has one (the agent runs under a shell under the terminal).
    public static IntPtr WindowFor(Session session)
    {
        if (session.Pid <= 0) return IntPtr.Zero;
        var direct = TerminalWindow.FindForProcess(session.Pid);
        if (direct != IntPtr.Zero) return direct;
        var parents = TerminalWindow.BuildParentMap();
        foreach (var pid in ProcessAncestry.Chain(session.Pid, p => parents.TryGetValue(p, out var parent) ? (int?)parent : null))
        {
            var hwnd = TerminalWindow.FindForProcess(pid);
            if (hwnd != IntPtr.Zero) return hwnd;
        }
        return IntPtr.Zero;
    }

    private static bool FocusRunning(string exe)
    {
        if (string.IsNullOrEmpty(exe)) return false;
        var name = Path.GetFileNameWithoutExtension(exe);
        foreach (var p in Process.GetProcessesByName(name))
        {
            using (p)
            {
                var hwnd = TerminalWindow.FindForProcess(p.Id);
                if (hwnd == IntPtr.Zero) continue;
                TerminalWindow.BringToForeground(hwnd);
                return true;
            }
        }
        return false;
    }

    private static void TryStart(string exe)
    {
        if (string.IsNullOrEmpty(exe)) return;
        try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException) { }
    }

    private static double Uptime() => Environment.TickCount64 / 1000.0;

    private static KeystrokeGate.Modifiers HeldModifiers()
    {
        var m = KeystrokeGate.Modifiers.None;
        if (Down(0x10)) m |= KeystrokeGate.Modifiers.Shift;
        if (Down(0x11)) m |= KeystrokeGate.Modifiers.Control;
        if (Down(0x12)) m |= KeystrokeGate.Modifiers.Alt;
        if (Down(0x5B) || Down(0x5C)) m |= KeystrokeGate.Modifiers.Windows;
        return m;
    }

    private static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);
}
