using System.Collections;
using AgentBar.Core.Text;

namespace AgentBar.Core.Home;

/// Where AgentBar's own state lives: `%USERPROFILE%\.agentbar`, unless `AGENTBAR_HOME`
/// names another directory. Every store asks here, so one variable moves all of it —
/// sessions, requests, answers, rules, the ledger, history, the change record.
///
/// The variable exists for one job: running a second copy next to the installed one
/// (a dev build, a test of the island with made-up sessions) without either copy
/// seeing the other's files. Before it, the app resolved its home from the account,
/// so `HOME=` isolated nothing and every live test wrote into the person's real
/// ledger. The hooks and the CLI read the same variable (`docs/protocol.md`).
///
/// It replaces `.agentbar` itself, not the home directory: the agents' own config
/// files are still where the agents keep them. That is why a copy running under it
/// is a **sandbox** and wires nothing (`HookInstaller`): pointing a real agent's
/// config at a throwaway directory is exactly the leak the variable is here to stop.
public static class AgentBarHome
{
    public const string Variable = "AGENTBAR_HOME";

    /// The override in `environment`, if it is usable. Only a fully qualified path
    /// counts (`C:\…`, `\\server\share\…`; `/…` off Windows): a relative one would
    /// resolve against whatever directory the app happened to be launched from, which
    /// is not a place anybody chose. No `~` expansion; `.`/`..` resolved and trailing
    /// separators dropped.
    public static string? Override(IReadOnlyDictionary<string, string> environment)
    {
        if (!environment.TryGetValue(Variable, out var raw) || string.IsNullOrEmpty(raw)) return null;
        if (!PathText.IsAbsolute(raw)) return null;
        return PathText.Standardize(raw);
    }

    /// Read once: the environment of a running process does not change, and a store
    /// that moved mid-session would leave its watcher on the old folder.
    public static string? Overridden { get; } = Override(CurrentEnvironment());

    /// True when this copy runs on a state directory of its own.
    public static bool IsSandbox => Overridden is not null;

    /// The account's home directory (`%USERPROFILE%`).
    public static string RealHome { get; } =
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// The state root for `home` (the real home when null). The override applies to the
    /// real home only: a test that hands a function a temporary home means that home,
    /// whatever the environment of the process running the test says.
    public static string Root(string? home = null)
    {
        home ??= RealHome;
        if (Overridden is { } o && SameDirectory(home, RealHome)) return o;
        return Path.Combine(home, ".agentbar");
    }

    /// `Root(home)/relative`.
    public static string PathOf(string relative, string? home = null) => Path.Combine(Root(home), relative);

    // The folders and files of the protocol, under the one root.
    public static string StateDir(string? home = null) => PathOf("state.d", home);
    public static string RequestsDir(string? home = null) => PathOf("requests.d", home);
    public static string AnswersDir(string? home = null) => PathOf("answers.d", home);
    public static string ModsDir(string? home = null) => PathOf("mods.d", home);
    public static string WatcherFile(string? home = null) => PathOf("watcher.json", home);
    public static string AppPathFile(string? home = null) => PathOf("app-path", home);

    private static bool SameDirectory(string a, string b) =>
        string.Equals(PathText.Standardize(a), PathText.Standardize(b),
                      OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static IReadOnlyDictionary<string, string> CurrentEnvironment()
    {
        var env = new Dictionary<string, string>(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (DictionaryEntry e in Environment.GetEnvironmentVariables())
            if (e.Key is string k && e.Value is string v) env[k] = v;
        return env;
    }
}
