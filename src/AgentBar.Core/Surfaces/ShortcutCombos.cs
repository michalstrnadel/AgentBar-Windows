using System.Text.Json;
using System.Text.Json.Nodes;
using AgentBar.Core.Games;

namespace AgentBar.Core.Surfaces;

/// One global shortcut: Win32 modifiers (MOD_ALT 1, MOD_CONTROL 2, MOD_SHIFT 4, MOD_WIN 8)
/// and a virtual-key code, with the words the UI shows for it ("Ctrl+Alt+A").
public readonly record struct ShortcutCombo(uint Modifiers, uint Key, string Display)
{
    public const uint Alt = 0x0001, Control = 0x0002, Shift = 0x0004, Win = 0x0008;

    /// Same chord, whatever its words say: the recorder compares these, so a combo
    /// stored by an older build with other words still counts as taken.
    public bool SameKeys(ShortcutCombo other) => Modifiers == other.Modifiers && Key == other.Key;
}

/// The chords behind the global shortcuts (macOS `KeyCombo` in `HotKeyCenter.swift`): a
/// default for each, replaced by whatever the person recorded in Settings ▸ Shortcuts.
/// Stored as a small JSON object (`{"keyCode":65,"modifiers":3,"display":"Ctrl+Alt+A"}`)
/// under the same keys the macOS app uses; a value that does not parse, or that names a
/// chord no recorder would accept, falls back to the default.
///
/// Whether each shortcut is on at all is `ShortcutPrefs` (and `KeepAwakePrefs.Shortcut`);
/// recording a chord never switches one on.
public static class ShortcutCombos
{
    public const string AllowKey = "allowHotKey";
    public const string DenyKey = "denyHotKey";
    public const string LaunchKey = "launchHotKey";
    public const string AwakeKey = "awakeHotKey";
    public const string QueueKey = "queueHotKey";

    // Ctrl+Alt is the Windows reading of macOS ⌥⌘: Win+letter belongs to the shell.
    public static readonly ShortcutCombo DefaultAllow = new(ShortcutCombo.Control | ShortcutCombo.Alt, 0x41, "Ctrl+Alt+A");
    public static readonly ShortcutCombo DefaultDeny = new(ShortcutCombo.Control | ShortcutCombo.Alt, 0x44, "Ctrl+Alt+D");
    public static readonly ShortcutCombo DefaultQueue = new(ShortcutCombo.Control | ShortcutCombo.Alt, 0x51, "Ctrl+Alt+Q");
    public static readonly ShortcutCombo DefaultLaunch = new(ShortcutCombo.Control | ShortcutCombo.Alt, 0x20, "Ctrl+Alt+Space");
    public static readonly ShortcutCombo DefaultAwake = new(ShortcutCombo.Control | ShortcutCombo.Alt, 0x4B, "Ctrl+Alt+K");

    /// Every recordable shortcut's key and default, in the order Settings shows them.
    public static readonly IReadOnlyList<(string Key, ShortcutCombo Fallback)> All = new[]
    {
        (AllowKey, DefaultAllow), (DenyKey, DefaultDeny), (QueueKey, DefaultQueue),
        (LaunchKey, DefaultLaunch), (AwakeKey, DefaultAwake),
    };

    public static ShortcutCombo Allow(IPrefsStore d) => Stored(d, AllowKey, DefaultAllow);
    public static ShortcutCombo Deny(IPrefsStore d) => Stored(d, DenyKey, DefaultDeny);
    public static ShortcutCombo Queue(IPrefsStore d) => Stored(d, QueueKey, DefaultQueue);
    public static ShortcutCombo Launch(IPrefsStore d) => Stored(d, LaunchKey, DefaultLaunch);
    public static ShortcutCombo Awake(IPrefsStore d) => Stored(d, AwakeKey, DefaultAwake);

    public static ShortcutCombo Fallback(string key) =>
        All.FirstOrDefault(e => e.Key == key) is { Key: not null } e ? e.Fallback : DefaultAllow;

    public static ShortcutCombo Stored(IPrefsStore d, string key, ShortcutCombo fallback)
    {
        if (d.GetString(key) is not { } text) return fallback;
        try
        {
            if (JsonNode.Parse(text) is not JsonObject o) return fallback;
            if (o["keyCode"] is not JsonValue k || !k.TryGetValue(out long code)) return fallback;
            if (o["modifiers"] is not JsonValue m || !m.TryGetValue(out long mods)) return fallback;
            if (code is <= 0 or > 0xFE || mods is < 0 or > 0xF) return fallback;
            if (!Accepts((uint)mods, (uint)code)) return fallback;
            // The words are rebuilt from the keys, never trusted from the file: what the
            // menu says must be what the chord is.
            return new ShortcutCombo((uint)mods, (uint)code, Describe((uint)mods, (uint)code));
        }
        catch (JsonException) { return fallback; }
    }

    public static void Store(IPrefsStore d, string key, ShortcutCombo combo)
    {
        var o = new JsonObject
        {
            ["keyCode"] = combo.Key,
            ["modifiers"] = combo.Modifiers,
            ["display"] = combo.Display,
        };
        d.SetString(key, o.ToJsonString());
    }

    /// What a recorder does with a key pressed while it listens.
    public enum Verdict { Record, Cancel, KeepListening, Taken }

    /// macOS `ShortcutRecorder.handle`: Esc cancels; a key with no Ctrl, Alt or Win
    /// keeps the recorder listening (a bare letter or Shift+letter would fire while
    /// typing anywhere); a modifier on its own keeps listening; a chord another
    /// shortcut already uses is refused. Anything else is recorded.
    public static Verdict Judge(uint modifiers, uint vk, IEnumerable<ShortcutCombo> others)
    {
        if (vk == VkEscape && modifiers == 0) return Verdict.Cancel;
        if (IsModifierKey(vk)) return Verdict.KeepListening;
        if (!Accepts(modifiers, vk)) return Verdict.KeepListening;
        var recorded = new ShortcutCombo(modifiers, vk, "");
        return others.Any(o => o.SameKeys(recorded)) ? Verdict.Taken : Verdict.Record;
    }

    /// A chord worth registering: at least one of Ctrl, Alt or Win, and a key that is
    /// not itself a modifier.
    public static bool Accepts(uint modifiers, uint vk) =>
        (modifiers & (ShortcutCombo.Control | ShortcutCombo.Alt | ShortcutCombo.Win)) != 0 && !IsModifierKey(vk);

    public static ShortcutCombo Record(uint modifiers, uint vk) => new(modifiers, vk, Describe(modifiers, vk));

    public const uint VkEscape = 0x1B;

    public static bool IsModifierKey(uint vk) => vk is
        0x10 or 0x11 or 0x12          // Shift, Control, Menu (Alt)
        or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5 // left/right of each
        or 0x5B or 0x5C               // the Windows keys
        or 0x14 or 0x90 or 0x91;      // Caps, Num and Scroll Lock

    /// "Ctrl+Alt+Shift+Win+K", in the order Windows itself writes them.
    public static string Describe(uint modifiers, uint vk)
    {
        var parts = new List<string>();
        if ((modifiers & ShortcutCombo.Control) != 0) parts.Add("Ctrl");
        if ((modifiers & ShortcutCombo.Alt) != 0) parts.Add("Alt");
        if ((modifiers & ShortcutCombo.Shift) != 0) parts.Add("Shift");
        if ((modifiers & ShortcutCombo.Win) != 0) parts.Add("Win");
        parts.Add(KeyName(vk));
        return string.Join("+", parts);
    }

    public static string KeyName(uint vk) => vk switch
    {
        >= 0x30 and <= 0x39 => ((char)vk).ToString(),
        >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        >= 0x70 and <= 0x87 => $"F{vk - 0x6F}",
        >= 0x60 and <= 0x69 => $"Num {vk - 0x60}",
        0x08 => "Backspace",
        0x09 => "Tab",
        0x0D => "Enter",
        0x1B => "Esc",
        0x20 => "Space",
        0x21 => "Page Up",
        0x22 => "Page Down",
        0x23 => "End",
        0x24 => "Home",
        0x25 => "Left",
        0x26 => "Up",
        0x27 => "Right",
        0x28 => "Down",
        0x2D => "Insert",
        0x2E => "Delete",
        0x6A => "Num *",
        0x6B => "Num +",
        0x6D => "Num -",
        0x6E => "Num .",
        0x6F => "Num /",
        0xBA => ";",
        0xBB => "=",
        0xBC => ",",
        0xBD => "-",
        0xBE => ".",
        0xBF => "/",
        0xC0 => "`",
        0xDB => "[",
        0xDC => "\\",
        0xDD => "]",
        0xDE => "'",
        _ => $"Key {vk:X2}",
    };
}
