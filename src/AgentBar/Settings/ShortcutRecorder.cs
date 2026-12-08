using System;
using System.Collections.Generic;
using System.Linq;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AgentBar.Core.Surfaces;
using AgentBar.Surfaces;

namespace AgentBar.Settings;

/// A button that shows a global shortcut's chord and, clicked, records a new one (macOS
/// `ShortcutRecorder` in `SettingsWindow.swift`). While it listens every global chord is
/// released (`Shortcuts.Suspend`), so pressing the current one records it instead of
/// answering a request; Esc, a click elsewhere or the window losing focus ends it, and
/// the chords come back. A key without Ctrl, Alt or Win, or a chord another shortcut
/// already has, beeps and keeps listening.
///
/// Recording writes the chord and nothing else: whether the shortcut is on stays its
/// switch's business.
public sealed class ShortcutRecorder : Button
{
    private readonly string _key;
    private readonly ShortcutCombo _fallback;
    private bool _capturing;

    /// Fired after a chord was recorded and stored.
    public event Action? Recorded;
    /// Fired when listening starts (true) or ends (false).
    public event Action<ShortcutRecorder, bool>? CaptureChanged;
    /// The chords the other recorders hold, so a duplicate can be refused.
    public Func<IEnumerable<ShortcutCombo>>? Others { get; set; }

    public ShortcutCombo Combo { get; private set; }

    public ShortcutRecorder(string prefsKey, ShortcutCombo fallback)
    {
        _key = prefsKey;
        _fallback = fallback;
        // A chord is a value, not a text field: the width the longest one needs.
        MinWidth = 120;
        Padding = new Thickness(10, 2, 10, 2);
        FontSize = 12;
        Focusable = true;
        Click += (_, _) => Begin();
        LostKeyboardFocus += (_, _) => Cancel();
        Reload();
    }

    public void Reload()
    {
        Combo = ShortcutCombos.Stored(SurfacePrefs.Shared, _key, _fallback);
        if (!_capturing) Content = Combo.Display;
        System.Windows.Automation.AutomationProperties.SetHelpText(this, $"Shortcut {Combo.Display}. Click to record another.");
    }

    private void Begin()
    {
        if (_capturing) return;
        _capturing = true;
        Content = "Type shortcut… (Esc cancels)";
        Focus();
        CaptureChanged?.Invoke(this, true);
    }

    /// Ends a live capture; a plain call does nothing (it must not re-apply the chords).
    public void Cancel()
    {
        if (_capturing) End();
    }

    private void End()
    {
        _capturing = false;
        Content = Combo.Display;
        CaptureChanged?.Invoke(this, false);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (!_capturing) { base.OnPreviewKeyDown(e); return; }
        e.Handled = true; // every key goes to the recorder while it listens
        // Alt chords arrive as SystemKey; F10 too.
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        var mods = Modifiers();
        switch (ShortcutCombos.Judge(mods, vk, Others?.Invoke() ?? Enumerable.Empty<ShortcutCombo>()))
        {
            case ShortcutCombos.Verdict.Cancel:
                End();
                return;
            case ShortcutCombos.Verdict.KeepListening:
                // A lone modifier is the start of a chord, not a mistake: no beep for it.
                if (!ShortcutCombos.IsModifierKey(vk)) SystemSounds.Beep.Play();
                return;
            case ShortcutCombos.Verdict.Taken:
                SystemSounds.Beep.Play();
                return;
            case ShortcutCombos.Verdict.Record:
                Combo = ShortcutCombos.Record(mods, vk);
                ShortcutCombos.Store(SurfacePrefs.Shared, _key, Combo);
                End();
                Recorded?.Invoke();
                return;
        }
    }

    private static uint Modifiers()
    {
        uint m = 0;
        var k = Keyboard.Modifiers;
        if (k.HasFlag(ModifierKeys.Control)) m |= ShortcutCombo.Control;
        if (k.HasFlag(ModifierKeys.Alt)) m |= ShortcutCombo.Alt;
        if (k.HasFlag(ModifierKeys.Shift)) m |= ShortcutCombo.Shift;
        if (k.HasFlag(ModifierKeys.Windows)) m |= ShortcutCombo.Win;
        return m;
    }
}
