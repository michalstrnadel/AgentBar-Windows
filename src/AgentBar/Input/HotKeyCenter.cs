using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using AgentBar.Core.Surfaces;
using AgentBar.Surfaces;

namespace AgentBar.Input;

/// One global shortcut as the app registers it: Win32 modifiers and a virtual-key code,
/// with the words the UI shows. The chords are Core's (`ShortcutCombos`): a default for
/// each, or what the person recorded in Settings ▸ Shortcuts. Read fresh on every use, so
/// a recorded chord shows everywhere at once.
public readonly record struct KeyCombo(uint Modifiers, uint Key, string Display)
{
    /// The global Allow / Deny chord (macOS ⌥⌘A / ⌥⌘D).
    public static KeyCombo Allow => Of(ShortcutCombos.Allow(SurfacePrefs.Shared));
    public static KeyCombo Deny => Of(ShortcutCombos.Deny(SurfacePrefs.Shared));
    /// The island's approval queue.
    public static KeyCombo Queue => Of(ShortcutCombos.Queue(SurfacePrefs.Shared));
    /// Open the launcher (`LauncherPanel`).
    public static KeyCombo Launch => Of(ShortcutCombos.Launch(SurfacePrefs.Shared));
    /// Keep the PC awake (macOS ⌃⌥⌘K).
    public static KeyCombo KeepAwake => Of(ShortcutCombos.Awake(SurfacePrefs.Shared));

    public static KeyCombo Of(ShortcutCombo c) => new(c.Modifiers, c.Key, c.Display);
}

/// System-wide shortcuts via Win32 RegisterHotKey, delivered to a message-only window.
/// Fires even when AgentBar isn't focused and needs no special permission.
///
/// Every shortcut is off until the person switches it on (`Shortcuts`): a key that
/// answers or changes how the PC sleeps from anywhere is not something to hand out by
/// default. A chord another app already holds simply fails to register; nothing else
/// changes.
public sealed class HotKeyCenter : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_NOREPEAT = 0x4000;
    private static readonly IntPtr HWND_MESSAGE = new(-3);

    private HwndSource? _source;
    private readonly Dictionary<int, Action> _actions = new();

    /// Registers `combo` under `id`, replacing what that id had. False when Windows
    /// refused it (another app holds the chord). Must be called on the UI thread.
    public bool Register(int id, KeyCombo combo, Action action)
    {
        Unregister(id);
        EnsureSource();
        if (!RegisterHotKey(_source!.Handle, id, combo.Modifiers | MOD_NOREPEAT, combo.Key)) return false;
        _actions[id] = action;
        return true;
    }

    /// Release every registration without forgetting the configuration — used while a
    /// Settings recorder captures keys, so pressing the current chord records it instead
    /// of firing an answer. `Shortcuts.Apply` registers them again.
    public void Suspend()
    {
        if (_source is null) return;
        foreach (var id in _actions.Keys) UnregisterHotKey(_source.Handle, id);
        _actions.Clear();
    }

    public void Unregister(int id)
    {
        if (_source is null || !_actions.Remove(id)) return;
        UnregisterHotKey(_source.Handle, id);
    }

    private void EnsureSource()
    {
        if (_source is not null) return;
        var parameters = new HwndSourceParameters("AgentBarHotKeys")
        {
            Width = 0,
            Height = 0,
            ParentWindow = HWND_MESSAGE, // message-only window: no visible surface
        };
        _source = new HwndSource(parameters);
        _source.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_HOTKEY) return IntPtr.Zero;
        if (_actions.TryGetValue(wParam.ToInt32(), out var action))
        {
            action();
            handled = true;
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_source is null) return;
        foreach (var id in _actions.Keys) UnregisterHotKey(_source.Handle, id);
        _actions.Clear();
        _source.RemoveHook(WndProc);
        _source.Dispose();
        _source = null;
    }

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
