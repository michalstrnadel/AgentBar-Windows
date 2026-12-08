using AgentBar.Core.Sessions;

namespace AgentBar.Core.Surfaces;

/// Known terminal apps on Windows: display name, executable, and the TERM_PROGRAM value
/// their sessions report (the hooks write `WindowsTerminal` when only `WT_SESSION` is
/// set; see scripts/hooks/README.md), used to auto-pick a default from real usage.
public sealed record TerminalApp(string Name, string Exe, string TermProgram)
{
    public static readonly IReadOnlyList<TerminalApp> Known = new[]
    {
        new TerminalApp("Windows Terminal", "WindowsTerminal.exe", "WindowsTerminal"),
        new TerminalApp("Console", "conhost.exe", ""),
        new TerminalApp("WezTerm", "wezterm-gui.exe", "WezTerm"),
        new TerminalApp("Alacritty", "alacritty.exe", "alacritty"),
        new TerminalApp("Warp", "warp.exe", "WarpTerminal"),
        new TerminalApp("Git Bash", "mintty.exe", "mintty"),
        new TerminalApp("Hyper", "Hyper.exe", "Hyper"),
        new TerminalApp("Tabby", "Tabby.exe", "Tabby"),
    };

    /// TERM_PROGRAM values of hosts that run a terminal without being one, so they have
    /// no place in `Known` (which is also the Open ▸ Terminal picker): VS Code's
    /// integrated terminal says "vscode", and so does Cursor's, which is why a row click
    /// resolves the real host by process ancestry before it ever uses this name.
    private static readonly Dictionary<string, string> HostedTermPrograms = new()
    {
        ["vscode"] = "Visual Studio Code",
    };

    /// The app a TERM_PROGRAM value names — **the one place that mapping lives**. The
    /// app-level focus brings it forward and `KeystrokeGate` checks it is in front
    /// before it types, and those two must never disagree. An empty value (no
    /// TERM_PROGRAM and no WT_SESSION) is the classic console host, which is what a bare
    /// shell opens in when nothing else claimed it; an unknown one is used verbatim,
    /// since most terminals report their own name.
    public static string AppName(string termProgram)
    {
        if (termProgram.Length == 0) return "Console";
        if (Known.FirstOrDefault(t => t.TermProgram == termProgram) is { } hit) return hit.Name;
        return HostedTermPrograms.TryGetValue(termProgram, out var hosted) ? hosted : termProgram;
    }

    /// The known terminal a running process is, by its executable name.
    public static TerminalApp? KnownByExe(string? exe)
    {
        if (string.IsNullOrEmpty(exe)) return null;
        var name = Path.GetFileName(exe);
        return Known.FirstOrDefault(t => string.Equals(t.Exe, name, StringComparison.OrdinalIgnoreCase));
    }

    public const string PreferredKey = "preferredTerminal";

    /// The terminal Open actions use. An explicit choice (by executable) wins; otherwise
    /// the terminal hosting the most recent CLI session; otherwise the first installed one.
    public static TerminalApp Preferred(IReadOnlyList<Session> sessions, Func<TerminalApp, bool> installed,
                                        string? chosenExe = null)
    {
        var present = Known.Where(installed).ToList();
        if (chosenExe is not null && present.FirstOrDefault(t => string.Equals(t.Exe, chosenExe, StringComparison.OrdinalIgnoreCase)) is { } chosen)
            return chosen;
        if (sessions.Count > 0)
        {
            var recent = sessions.MaxBy(s => s.Ts)!.TermProgram;
            if (present.FirstOrDefault(t => t.TermProgram == recent) is { } hit) return hit;
        }
        return present.FirstOrDefault() ?? Known[0];
    }
}

/// Walking up the process tree from an agent to whatever shows it.
public static class ProcessAncestry
{
    public const int MaxDepth = 64;

    /// The nearest process at or above `pid` that `isApp` accepts (on Windows: owns a
    /// visible, unowned top-level window), or null when the walk runs out first. The
    /// agent's own pid is tested too, so an agent that is itself an app is its own host.
    /// An Electron editor's pty host is a helper process with no window of its own, so
    /// the walk passes it and stops at the editor.
    public static int? HostPid(int pid, Func<int, int?> parent, Func<int, bool> isApp)
    {
        foreach (var candidate in Chain(pid, parent))
            if (isApp(candidate)) return candidate;
        return null;
    }

    /// `pid` and its ancestors, nearest first, stopping before the System process (4)
    /// and the Idle process (0). A pid seen twice ends the walk: a parent relation read
    /// from a live table can race with pid reuse, and a loop there must not become a
    /// hang. (The app's `parent` also refuses a parent younger than its child — on
    /// Windows a dead parent's pid can be reused by an unrelated process.)
    public static IReadOnlyList<int> Chain(int pid, Func<int, int?> parent)
    {
        var output = new List<int>();
        var seen = new HashSet<int>();
        var cur = pid;
        while (cur > 4 && output.Count < MaxDepth && seen.Add(cur))
        {
            output.Add(cur);
            if (parent(cur) is not { } next) break;
            cur = next;
        }
        return output;
    }
}

/// Tab-precision jump-back, the deciding half. macOS lands on the exact tab of iTerm2,
/// Terminal.app and WezTerm by tty, and of tmux through its client. On Windows none of
/// the hosts can be asked to select a session's tab *and say it did*: Windows Terminal's
/// `wt focus-tab` takes an index and reports nothing, conhost has no tabs, and an
/// editor's integrated terminal is inside the editor's window. So the precise half is
/// the window, found by walking the process ancestry, and no host is ever a verified
/// keystroke target (`CanTargetTab` is false for every one). The keystroke paths then
/// take the app-level route, gated on the session's own window being in front.
public static class TerminalFocusRules
{
    /// Hosts whose tab select can come back as a verified hit. Empty on Windows — see
    /// the type's doc. A host earns a place here only when its select reports a landing,
    /// because "probably the right tab" is how a keystroke approves somebody else's session.
    public static readonly IReadOnlySet<string> AimableHosts = new HashSet<string>();

    public static bool CanTargetTab(string termProgram) => AimableHosts.Contains(termProgram);

    /// Editors that, handed a folder already open in one of their windows, bring that
    /// window forward — VS Code and its forks by default, Zed by design. The integrated
    /// terminal lives in the window for the workspace, so the folder is the way to the
    /// right window when the app has several. Deliberately not JetBrains, whose IDEs
    /// treat an opened folder as a project to import.
    public static readonly IReadOnlySet<string> FolderOpeningEditors = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Code.exe", "Code - Insiders.exe", "VSCodium.exe", "Cursor.exe", "Zed.exe",
    };

    public static bool OpensFolder(string? exe) =>
        !string.IsNullOrEmpty(exe) && FolderOpeningEditors.Contains(Path.GetFileName(exe));
}

/// The decisions behind a posted keystroke, with no input sent and no window asked:
/// which window has to be in front, what each key becomes on the wire, and — before
/// every key — whether to send it now, wait, or give up and leave the prompt to the
/// human. `WindowsSurfacePlatform` (macOS `KeystrokeApprover`) is the thin shell that feeds it the live foreground window
/// and modifier state and sends what it says.
///
/// The invariant everything here serves: **a key never lands in the wrong window, and
/// never as a different key.** A Return typed into whatever the user was writing, or a
/// Return that arrives as Ctrl+Return because Ctrl was down, is worse than an approval
/// that did not happen — the prompt is still on screen for the person.
public static class KeystrokeGate
{
    /// How long the target gets to come forward. A missed approval beats an early
    /// keystroke, and the foreground check is what makes waiting safe.
    public const double ActivationCeiling = 2.0;
    /// How long a held modifier gets to be let go before a key that is due. Short:
    /// somebody holding Ctrl is in the middle of something, and it isn't our prompt.
    public const double ModifierCeiling = 0.6;
    public const double PollInterval = 0.05;
    /// Between consecutive keys of one mapping ("y" then Return): a terminal can drop
    /// the second key if both arrive in the same pass of its input loop.
    public const double KeyStagger = 0.05;

    [Flags]
    public enum Modifiers
    {
        None = 0,
        Shift = 1, Control = 2, Alt = 4, Windows = 8,
        /// A latch, not a held key: nobody can be waited on to release it, and a sent
        /// key carries no modifier either way.
        CapsLock = 16,
        NumLock = 32,
    }

    /// The modifiers a person physically holds.
    public const Modifiers HeldModifierMask = Modifiers.Shift | Modifiers.Control | Modifiers.Alt | Modifiers.Windows;

    public static Modifiers HeldModifiers(Modifiers flags) => flags & HeldModifierMask;

    /// The app that has to own the keyboard before a key is posted. `landedIn` is what
    /// the focus reported bringing forward and wins; a desktop Antigravity session lives
    /// in its app; everything else is the terminal TERM_PROGRAM names.
    public static string TargetApp(string entrypoint, string termProgram, string? landedIn)
    {
        if (landedIn is not null) return landedIn;
        if (entrypoint == "antigravity-app") return "Antigravity";
        return TerminalApp.AppName(termProgram);
    }

    /// Whether the foreground app is `target`, matched against both its display name and
    /// its executable's name (without `.exe`). No foreground app is never a match, and a
    /// name that merely contains the target is not it.
    public static bool IsTarget(string target, string? displayName, string? exeName)
    {
        if (target.Length == 0) return false;
        var exe = exeName is null ? null : Path.GetFileNameWithoutExtension(exeName);
        return string.Equals(displayName, target, StringComparison.OrdinalIgnoreCase)
               || string.Equals(exe, target, StringComparison.OrdinalIgnoreCase);
    }

    public enum Phase
    {
        /// Before the first key: the target is still coming forward.
        Activating,
        /// Between keys: the target was in front a moment ago.
        MidSequence,
    }

    public enum VerdictKind { Send, Wait, GiveUp }

    public readonly record struct Verdict(VerdictKind Kind, string Reason = "")
    {
        public static readonly Verdict Send = new(VerdictKind.Send);
        public static readonly Verdict Wait = new(VerdictKind.Wait);
        public static Verdict GiveUp(string why) => new(VerdictKind.GiveUp, why);
    }

    /// One look before one key.
    ///
    /// - Activating, the target may not be in front yet: wait until it is, up to
    ///   `deadline`. Mid-sequence it already was, so it losing focus means the person
    ///   moved on — give up at once rather than wait for it to come back.
    /// - A held modifier waits for release up to `deadline` and then gives up; a key is
    ///   never sent with one down.
    public static Verdict Decide(Phase phase, bool targetFront, Modifiers held, double now, double deadline)
    {
        if (!targetFront && phase == Phase.MidSequence) return Verdict.GiveUp("target lost focus mid-sequence");
        var modifiers = HeldModifiers(held);
        if (targetFront && modifiers == Modifiers.None) return Verdict.Send;
        if (!(now < deadline))
            return Verdict.GiveUp(targetFront ? "a modifier key stayed held" : "target never came forward");
        return Verdict.Wait;
    }

    /// The deadline for the look before key `index`: the first key is waiting on
    /// activation, the others only ever on a modifier.
    public static double Deadline(int index, double start) => start + (index == 0 ? ActivationCeiling : ModifierCeiling);

    public readonly record struct KeyEvent(ushort Key, bool KeyDown, Modifiers Flags);

    /// What one key becomes on the wire: a down and an up, each carrying exactly `flags`
    /// — none for an approval key — so nothing the person is holding can ride along.
    public static IReadOnlyList<KeyEvent> Events(ushort key, Modifiers flags = Modifiers.None) => new[]
    {
        new KeyEvent(key, true, flags), new KeyEvent(key, false, flags),
    };
}
