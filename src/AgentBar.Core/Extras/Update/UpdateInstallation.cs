namespace AgentBar.Core.Extras;

/// The part of the update that outlives the process performing it.
///
/// A running exe cannot overwrite itself, so the swap runs in a detached `cmd.exe` once
/// this process has exited. Keeping the script here, away from the `Process` that
/// launches it, keeps it reviewable as one string and lets its shape be tested.
public static class UpdateInstallation
{
    /// Wait for AgentBar to exit, back the install up, copy the new files over it, start
    /// the new exe, and put the old files back if it does not stay up.
    ///
    /// Arguments, all passed as arguments and never interpolated — this script runs
    /// `rmdir /S /Q`, and a path is not something to hand to cmd's parser:
    /// `%1` the pid to wait for, `%2` the staged app directory, `%3` the install
    /// directory, `%4` the exe to start, `%5` the staging (work) directory, `%6` the
    /// backup directory. The new copy starts with `--background`: nobody clicked it, so
    /// it opens no window.
    ///
    /// The backup is deleted only after the new exe is still running five seconds
    /// later. If the copy fails, or the new exe does not stay up, the backup is copied
    /// back and the old exe started instead, and the staging dir is left behind so a
    /// failed update can still be looked at. The next launch sees the attempt record
    /// name a version it is not, and counts a failure (`UpdateEngine.ResumeAtLaunch`).
    /// A robocopy exit code of 8 or more is a failure; below that is success.
    public const string SwapScript =
        "@echo off\r\n" +
        "setlocal DisableDelayedExpansion\r\n" +
        ":wait\r\n" +
        "tasklist /FI \"PID eq %~1\" /NH 2>nul | find \"%~1\" >nul && (\r\n" +
        "  timeout /t 1 /nobreak >nul\r\n" +
        "  goto wait\r\n" +
        ")\r\n" +
        "robocopy \"%~3\" \"%~6\" /E /NFL /NDL /NJH /NJS /NC /NS /NP >nul\r\n" +
        "if errorlevel 8 goto keepold\r\n" +
        "robocopy \"%~2\" \"%~3\" /E /IS /IT /NFL /NDL /NJH /NJS /NC /NS /NP >nul\r\n" +
        "if errorlevel 8 goto restore\r\n" +
        "start \"\" \"%~4\" --background\r\n" +
        "timeout /t 5 /nobreak >nul\r\n" +
        "tasklist /FI \"IMAGENAME eq %~nx4\" /NH 2>nul | find /I \"%~nx4\" >nul || goto restore\r\n" +
        "rmdir /S /Q \"%~5\" >nul 2>&1\r\n" +
        "rmdir /S /Q \"%~6\" >nul 2>&1\r\n" +
        "goto done\r\n" +
        ":restore\r\n" +
        "robocopy \"%~6\" \"%~3\" /E /IS /IT /NFL /NDL /NJH /NJS /NC /NS /NP >nul\r\n" +
        "if errorlevel 8 goto done\r\n" +
        "rmdir /S /Q \"%~6\" >nul 2>&1\r\n" +
        ":keepold\r\n" +
        "start \"\" \"%~4\" --background\r\n" +
        ":done\r\n" +
        "del \"%~f0\" >nul 2>&1\r\n";

    /// The script's arguments, in order.
    public static IReadOnlyList<string> Arguments(int pid, string stagedApp, string installDir,
                                                  string exe, string work, string backup) =>
        new[] { pid.ToString(System.Globalization.CultureInfo.InvariantCulture), stagedApp, installDir, exe, work, backup };

    /// `cmd.exe`'s argument string for running `script` with `args`: `/d /s /c ""a" "b""`.
    /// `/s` makes cmd strip exactly the outer pair of quotes and keep the rest as
    /// written, the one quoting rule of `cmd /c` that does not depend on how many quotes
    /// follow. Null when any path is not `SafeForScript`.
    public static string? CommandLine(string script, IReadOnlyList<string> args)
    {
        if (!SafeForScript(script) || args.Any(a => !SafeForScript(a))) return null;
        return "/d /s /c \"" + string.Join(" ", new[] { script }.Concat(args).Select(a => "\"" + a + "\"")) + "\"";
    }

    /// Paths cmd cannot carry safely even quoted: a quote ends the argument, and
    /// `%NAME%` in a `/c` command line is expanded before the script ever runs. Windows
    /// paths cannot contain `"`; a `%` in a profile or install path is rare and is
    /// refused rather than risked — the update then fails and says so.
    public static bool SafeForScript(string path) =>
        path.Length > 0 && path.IndexOfAny(new[] { '"', '%', '\r', '\n' }) < 0;
}
