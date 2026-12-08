using System.Diagnostics;

namespace AgentBar.Core.Watching;

/// "Is the process with this id still there?" — the liveness test both stores prune by
/// (`kill(pid, 0)` and `ESRCH` on macOS). Behind an interface so the app can swap in a
/// Win32 probe (`OpenProcess` + `GetExitCodeProcess`) and tests can hand in a fixed answer.
public interface IProcessProbe
{
    /// True unless the process is known to be gone. A process that exists but cannot be
    /// inspected (another user's, an elevated one) is alive: the question is only
    /// whether it is gone, and a wrong "gone" deletes a live session's file.
    bool IsAlive(int pid);
}

/// The default probe: `Process.GetProcessById`, which throws `ArgumentException` only
/// when no process has that id.
///
/// Windows reuses process ids sooner than macOS does, so a row whose agent died can
/// survive on a recycled pid until the 24 h stale rule takes it. The same was true on
/// macOS, rarely; it is accepted the same way.
public sealed class ProcessProbe : IProcessProbe
{
    public static readonly ProcessProbe Instance = new();

    /// The probe the stores use when they are not handed one. The app may replace it
    /// once, at startup, before any store starts.
    public static IProcessProbe Current { get; set; } = Instance;

    public bool IsAlive(int pid)
    {
        if (pid <= 0) return false;
        try
        {
            using var p = Process.GetProcessById(pid);
            try { return !p.HasExited; }
            catch (InvalidOperationException) { return true; }
            catch (System.ComponentModel.Win32Exception) { return true; }   // access denied: it exists
            catch (NotSupportedException) { return true; }
        }
        catch (ArgumentException) { return false; }          // no process with that id
        catch (InvalidOperationException) { return true; }
    }
}
