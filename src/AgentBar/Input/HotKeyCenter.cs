using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace AgentBar.Input;

/// One global shortcut: Win32 modifiers (MOD_ALT 1, MOD_CONTROL 2, MOD_SHIFT 4, MOD_WIN 8)
/// and a virtual-key code, with the words the UI shows for it.
public readonly record struct KeyCombo(uint Modifiers, uint Key, string Display)
{
    public const uint Alt = 0x0001, Control = 0x0002, Shift = 0x0004, Win = 0x0008;

    /// The global Allow / Deny chord (macOS ⌃⌥⌘A / ⌃⌥⌘D).
    public static readonly KeyCombo Allow = new(Control | Alt, 0x41, "Ctrl+Alt+A");
    public static readonly KeyCombo Deny = new(Control | Alt, 0x44, "Ctrl+Alt+D");
    /// The island's approval queue.
    public static readonly KeyCombo Queue = new(Control | Alt, 0x51, "Ctrl+Alt+Q");
    /// The launcher (later wave).
    public static readonly KeyCombo Launch = new(Control | Alt, 0x20, "Ctrl+Alt+Space");
    /// Keep the PC awake (macOS ⌃⌥⌘K).
    public static readonly KeyCombo KeepAwake = new(Control | Alt, 0x4B, "Ctrl+Alt+K");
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

    public void Unregister(int id)
    {
        if (_source is null || !_actions.Remove(id)) return;
        UnregisterHotKey(_source.Handle, id);
    }

    /// The old two-key switch, kept for callers that only know Allow / Deny.
    public void SetEnabled(bool enabled, Action allow, Action deny)
    {
        Unregister(1);
        Unregister(2);
        if (!enabled) return;
        Register(1, KeyCombo.Allow, allow);
        Register(2, KeyCombo.Deny, deny);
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
