using AgentBar.Core.Awake;

namespace AgentBar.Awake;

/// How long the human has kept their hands off this PC (`InputIdle` holds the
/// arithmetic and the nudge bookkeeping). The system clock is `GetLastInputInfo`: needs
/// no permission, one cheap call, cheap enough for the island's pointer poll to ask on
/// every tick. It is session-wide, the same as macOS's combined session state.
public static class InputIdleClock
{
    /// Seconds since the human last touched a keyboard, mouse or touchpad.
    public static double Seconds() => InputIdle.Seconds(SystemSeconds());

    /// Seconds since the last input event of any kind, ours included. Tick counts are
    /// 32-bit and wrap every 49.7 days; unsigned subtraction is right across the wrap.
    public static double SystemSeconds()
    {
        var info = new AwakeNative.LASTINPUTINFO { cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<AwakeNative.LASTINPUTINFO>() };
        if (!AwakeNative.GetLastInputInfo(ref info)) return 0;
        var elapsed = unchecked(AwakeNative.GetTickCount() - info.dwTime);
        return elapsed / 1000.0;
    }
}
