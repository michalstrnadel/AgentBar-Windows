using System;
using System.Runtime.InteropServices;
using System.Text;

namespace AgentBar.Extras;

/// The few Win32 calls the extras make that no other unit already wraps.
internal static class ExtrasNative
{
    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    public static string ClassName(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return "";
        var sb = new StringBuilder(256);
        return GetClassName(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : "";
    }

    /// The classic console window: one console, one process tree, no tabs. Every other
    /// host (Windows Terminal's `CASCADIA_HOSTING_WINDOW_CLASS`, an editor, mintty) can
    /// show more than one session in a window and does not say which is in front.
    public const string ConsoleWindowClass = "ConsoleWindowClass";

    // MARK: - Known folders

    /// `FOLDERID_Screenshots`: where Win+PrtScn and the Snipping Tool's auto-save write.
    public static readonly Guid FolderIdScreenshots = new("b7bede81-df94-4682-a7d8-57a52620b86f");

    [DllImport("shell32.dll", PreserveSig = true)]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint dwFlags,
                                                   IntPtr hToken, out IntPtr ppszPath);

    /// Where a known folder points (it follows a redirection to OneDrive or another drive),
    /// or null when it does not exist on this PC. `KF_FLAG_DONT_VERIFY`: never create it.
    public static string? KnownFolder(Guid id)
    {
        const uint KF_FLAG_DONT_VERIFY = 0x00004000;
        if (SHGetKnownFolderPath(id, KF_FLAG_DONT_VERIFY, IntPtr.Zero, out var p) != 0 || p == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUni(p); }
        finally { Marshal.FreeCoTaskMem(p); }
    }

    // MARK: - Ctrl+V, for the one verified paste

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint type; public InputUnion u; }

    /// Sized by its largest member (MOUSEINPUT), as `SendInput` checks `cbSize`.
    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    /// Ctrl+V, and nothing after it — never a Return.
    public static bool PasteChord()
    {
        const uint KEYBOARD = 1, KEYUP = 2;
        const ushort CTRL = 0x11, V = 0x56;
        var inputs = new[]
        {
            Key(CTRL, 0),
            Key(V, 0),
            Key(V, KEYUP),
            Key(CTRL, KEYUP),
        };
        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) == inputs.Length;

        static INPUT Key(ushort vk, uint flags) =>
            new() { type = KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = flags } } };
    }
}
