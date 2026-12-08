using System;
using System.Windows.Threading;
using AgentBar.Core.Awake;

namespace AgentBar.Awake;

/// The keyboard's backlight while Keep Awake holds the PC up — a platform gap.
///
/// macOS darkens the built-in keyboard through CoreBrightness's keyboard client (the one
/// Control Center's slider uses). Windows has no general keyboard-backlight API: each
/// laptop maker ships its own driver and tool (Lenovo Vantage, Dell's, ASUS Armoury
/// Crate…), and Windows' own Dynamic Lighting covers RGB peripherals, not the white
/// backlight of a laptop keyboard. Driving one vendor's private interface would be a
/// guess on every other machine, so AgentBar does not pretend: `IsAvailable` is false,
/// the Settings row hides (as it does on a Mac mini), and `SetActive` does nothing. The
/// rule itself is ported and tested (`KeyboardLightPolicy`) for the day there is a
/// backlight to apply it to.
public sealed class KeyboardLight
{
    private static readonly Lazy<KeyboardLight> shared = new(() => new KeyboardLight());
    public static KeyboardLight Shared => shared.Value;

    /// A backlit keyboard to look after, for Settings to decide whether to show it.
    public static bool IsAvailable => false;

    /// Gives back a level an earlier run darkened and never restored. Nothing is ever
    /// darkened here, so nothing is left over.
    public void RestoreLeftover() { }

    public void SetActive(bool on) { }
}
