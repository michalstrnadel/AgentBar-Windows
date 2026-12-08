using AgentBar.Core.Agents;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Extras;

/// Starting a task, rather than starting an agent.
///
/// The menu's **Open** submenu has always been able to bring an agent forward; it could
/// never put it in a particular repository with a particular job. So this: pick a
/// project you have worked in, type what you want, press Return. The agent opens in a
/// console, in that directory, with the prompt already given.
///
/// Two rules shape everything here.
///
/// **The prompt is never typed as keystrokes.** `KeystrokeApprover` exists for a couple
/// of fixed approval keys under strict foreground checks; synthesising arbitrary text
/// into whatever happens to be in front is a foot-gun with somebody else's shell on the
/// other end. The prompt goes in as an argument, through one escaper, or it does not go
/// in at all.
///
/// **A half-started session is worse than an unstarted one.** On Windows the agent is
/// started with `CreateProcess` directly — no shell in between — and whichever terminal
/// Windows is set to host consoles in (Windows Terminal on Windows 11) shows it. An
/// agent installed as a real `.exe` takes any prompt as one argument, escaped exactly.
/// An npm-installed agent is a `.cmd` shim, and `cmd.exe` reads a batch file's arguments
/// itself (`%` expands even inside quotes, a `"` ends the quoting): a prompt that holds
/// one of those characters is not passed at all. The launcher says so instead — it puts
/// the exact command on the clipboard and opens a console where the work is. Refusing
/// out loud beats a window that opens on the wrong thing.
public static class Launcher
{
    public sealed record Task(Agent Agent, string Cwd, string Prompt)
    {
        public bool Equals(Task? o) => o is not null && o.Agent.Id == Agent.Id && o.Cwd == Cwd && o.Prompt == Prompt;
        public override int GetHashCode() => HashCode.Combine(Agent.Id, Cwd, Prompt);
    }

    public enum Outcome
    {
        /// Windows was asked to run it and agreed.
        Started,
        /// Nothing here could start it as it stands; the command is on the clipboard and
        /// a console is open at the right place.
        Copied,
        /// The agent has no command-line tool on this PC at all.
        NoCli,
    }

    /// How to start a task. `Direct` is false when the prompt cannot be handed over
    /// safely (a batch shim and a prompt `cmd.exe` would read), and then only `Shell`
    /// — the line for the clipboard — is offered.
    public sealed record Plan(string Tool, IReadOnlyList<string> Argv, string Arguments, string Shell, bool Direct);

    // MARK: - Building the command

    /// `["C:\…\claude.exe", "fix the auth bug"]` — the tool and, when the agent
    /// documents one, the prompt as a single argument.
    ///
    /// Only agents whose CLI actually takes a positional prompt get one. `copilot` and
    /// `opencode` document a prompt flag for their *non-interactive* modes, which is a
    /// different thing entirely, and guessing would start a session that exits
    /// immediately with the work undone.
    ///
    /// `find` is how the tool is found, injectable so the shape of the command can be
    /// tested on a machine that has none of these agents installed.
    public static IReadOnlyList<string>? Argv(Task task, Func<string, string?> find)
    {
        if (task.Agent.Cli is not { } cli || find(cli) is not { } tool) return null;
        var prompt = task.Prompt.Trim();
        if (!task.Agent.TakesPrompt || prompt.Length == 0) return new[] { tool };
        // A prompt starting with `-` is read as an option by the agent's own parser, and
        // every one of these CLIs has an option that widens what it may do. One space in
        // front keeps it a prompt to all of them; `--` is not read the same way by every
        // parser.
        return new[] { tool, prompt.StartsWith('-') ? " " + prompt : prompt };
    }

    public static Plan? PlanFor(Task task, Func<string, string?> find)
    {
        if (Argv(task, find) is not { } argv) return null;
        var tool = argv[0];
        var batch = IsBatch(tool);
        var direct = !batch || argv.Skip(1).All(BatchSafe);
        var arguments = string.Join(" ", argv.Skip(1).Select(a => batch ? BatchArg(a) : WindowsArg(a)));
        return new Plan(tool, argv, arguments, ShellCommand(task.Cwd, argv), direct);
    }

    /// One line PowerShell will run (the shell Windows Terminal opens by default): into
    /// the directory, then the agent. What goes on the clipboard when the launcher
    /// cannot start it itself.
    public static string ShellCommand(string cwd, IReadOnlyList<string> argv) =>
        "Set-Location -LiteralPath " + Quote(cwd) + "; & " + string.Join(" ", argv.Select(Quote));

    /// PowerShell single-quoting: everything between the quotes is literal, and the only
    /// characters that need care are the quotes themselves — PowerShell treats the
    /// typographic single quotes (‘ ’ ‚ ‛) as quotes too, so they are doubled the same
    /// way. This is the single place a prompt meets a shell.
    public static string Quote(string s)
    {
        var sb = new System.Text.StringBuilder("'");
        foreach (var c in s)
        {
            if (c is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B') sb.Append(c);
            sb.Append(c);
        }
        return sb.Append('\'').ToString();
    }

    /// One argument for `CreateProcess`, quoted the way `CommandLineToArgvW` and the C
    /// runtime read it back: backslashes are literal unless they precede a quote, so the
    /// ones before a quote (and before the closing quote) are doubled.
    public static string WindowsArg(string a)
    {
        if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0) return a;
        var sb = new System.Text.StringBuilder("\"");
        var slashes = 0;
        foreach (var c in a)
        {
            if (c == '\\') { slashes++; continue; }
            if (c == '"') { sb.Append('\\', slashes * 2 + 1).Append('"'); slashes = 0; continue; }
            sb.Append('\\', slashes).Append(c);
            slashes = 0;
        }
        return sb.Append('\\', slashes * 2).Append('"').ToString();
    }

    /// An argument to a batch file: always in double quotes (so `&`, `|`, `<`, `>`, `^`
    /// and spaces stay literal to `cmd.exe`), with trailing backslashes doubled for the
    /// program the shim hands it to. Only ever called on what `BatchSafe` passed.
    public static string BatchArg(string a)
    {
        var trailing = a.Length - a.TrimEnd('\\').Length;
        return "\"" + a + new string('\\', trailing) + "\"";
    }

    /// Whether `cmd.exe` would read `a` as exactly what it says when it is quoted: no
    /// quote to end the quoting, no `%` or `!` to expand, no line break or other control
    /// character to end the command.
    public static bool BatchSafe(string a) => a.All(c => c is not ('"' or '%' or '!') && !char.IsControl(c));

    public static bool IsBatch(string tool) =>
        tool.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || tool.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);

    // MARK: - Finding the tool

    /// What may start an agent: real programs and batch shims. Never a `.ps1`, `.vbs` or
    /// `.js` — each of those is a script host deciding what the arguments mean.
    public static readonly IReadOnlyList<string> Executables = new[] { ".exe", ".cmd", ".bat" };

    /// The agent's tool, if this PC has it. `PATH` as the app saw it at login is not
    /// necessarily the one a fresh shell has (npm adds to it), so the usual places are
    /// checked by hand: `%USERPROFILE%\.local\bin` (Claude Code's native installer),
    /// `%APPDATA%\npm` (npm's global shims), then `PATH`. Within a folder a real `.exe`
    /// wins over a shim.
    public static string? Resolve(string cli, IReadOnlyDictionary<string, string?> env, Func<string, bool> fileExists)
    {
        if (cli.Length == 0 || cli.IndexOfAny(new[] { '\\', '/', ':' }) >= 0) return null;
        var dirs = new List<string>();
        void Add(string? baseDir, params string[] rest)
        {
            if (string.IsNullOrEmpty(baseDir)) return;
            dirs.Add(rest.Aggregate(baseDir.TrimEnd('\\'), (a, b) => a + "\\" + b));
        }
        Add(Get(env, "USERPROFILE"), ".local", "bin");
        Add(Get(env, "APPDATA"), "npm");
        foreach (var d in (Get(env, "PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (IsFullyQualified(d.Trim('"'))) Add(d.Trim('"'));
        foreach (var dir in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
            foreach (var ext in Executables)
            {
                var path = dir + "\\" + cli + ext;
                if (fileExists(path)) return path;
            }
        return null;
    }

    private static string? Get(IReadOnlyDictionary<string, string?> env, string key) =>
        env.FirstOrDefault(kv => string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)).Value;

    /// `C:\…` — a drive-absolute Windows path, decided by spelling so it holds on any OS
    /// the tests run on. A relative `PATH` entry is the current directory's, which is
    /// whatever folder AgentBar happened to start in: never a place to run a tool from.
    public static bool IsFullyQualified(string p) =>
        p.Length >= 3 && char.IsAsciiLetter(p[0]) && p[1] == ':' && p[2] is '\\' or '/';

    /// The agents this PC can actually start, in the table's order. An agent with no tool
    /// installed is not an option, and offering it would be offering a dead end.
    public static List<Agent> LaunchableAgents(Func<string, string?> find) =>
        Agent.All.Where(a => a.Cli is { } c && find(c) is not null).ToList();

    // MARK: - Where you have been working

    /// One finished session, as the history remembers it (`HistoryStore.Record`).
    public sealed record HistoryRecord(string Project, string Cwd, double EndedAt);

    /// Projects worth offering, newest first: whatever is running now, then what the
    /// history remembers. Deduped by directory, and only directories that are still
    /// there — a launcher offering a folder somebody deleted last week is offering a
    /// failure.
    public static List<(string Project, string Cwd)> RecentProjects(IReadOnlyList<Session> sessions,
        IEnumerable<HistoryRecord> history, Func<string, bool> directoryExists, int limit = 6)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var outp = new List<(string, string)>();
        void Add(string project, string cwd)
        {
            if (cwd.Length == 0 || outp.Count >= limit || !directoryExists(cwd) || !seen.Add(cwd)) return;
            outp.Add((project.Length == 0 ? LastComponent(cwd) : project, cwd));
        }
        foreach (var s in sessions) Add(s.Project, s.Cwd);
        foreach (var r in history.OrderByDescending(r => r.EndedAt)) Add(r.Project, r.Cwd);
        return outp;
    }

    /// The last component of a path in either spelling.
    public static string LastComponent(string path)
    {
        var p = path.TrimEnd('\\', '/');
        var i = p.LastIndexOfAny(new[] { '\\', '/' });
        return i < 0 ? p : p[(i + 1)..];
    }
}
