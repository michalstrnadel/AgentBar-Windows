using AgentBar.Core.Home;

namespace AgentBar.Core.Wiring;

public static partial class HookInstaller
{
    /// Paths that keep naming *a* node across upgrades, in the order they are tried
    /// after PATH.
    ///
    /// Whatever `FindNode` returns is written into config files that outlive the next
    /// node upgrade, so a version-pinned path is a silent time bomb: after
    /// `nvm install 22` the interpreter named in every config is simply gone, and every
    /// hook stops firing with no error anywhere. These are the aliases that survive:
    /// - `%ProgramFiles%\nodejs\node.exe` — the nodejs.org installer, winget, Chocolatey;
    /// - `%NVM_SYMLINK%\node.exe` — nvm-windows' symlink to the active version
    ///   (`C:\nvm4w\nodejs` by default in current releases);
    /// - `%LOCALAPPDATA%\Volta\bin\node.exe` — Volta's shim;
    /// - `%FNM_DIR%\aliases\default\node.exe` (default `%APPDATA%\fnm`) — fnm's
    ///   default alias;
    /// - scoop's `current` junctions, and a per-user nodejs.org install.
    public static IReadOnlyList<string> StableNodePaths(IReadOnlyDictionary<string, string> env)
    {
        string? Var(string name) => env.TryGetValue(name, out var v) && !string.IsNullOrEmpty(v) ? v : null;
        var out_ = new List<string>();
        void Add(string? dir, params string[] rest)
        {
            if (dir is null) return;
            try { out_.Add(Path.Combine(new[] { dir }.Concat(rest).ToArray())); } catch { /* bad variable */ }
        }
        Add(Var("ProgramFiles"), "nodejs", "node.exe");
        Add(Var("NVM_SYMLINK"), "node.exe");
        Add(Var("SystemDrive") is { } drive ? drive + Path.DirectorySeparatorChar : null, "nvm4w", "nodejs", "node.exe");
        Add(Var("LOCALAPPDATA"), "Volta", "bin", "node.exe");
        Add(Var("FNM_DIR") ?? (Var("APPDATA") is { } appData ? Path.Combine(appData, "fnm") : null),
            "aliases", "default", "node.exe");
        Add(Var("USERPROFILE"), "scoop", "apps", "nodejs", "current", "node.exe");
        Add(Var("USERPROFILE"), "scoop", "apps", "nodejs-lts", "current", "node.exe");
        Add(Var("LOCALAPPDATA"), "Programs", "nodejs", "node.exe");
        Add(Var("ProgramFiles(x86)"), "nodejs", "node.exe");
        return out_.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// Find a node binary the hooks can rely on: PATH first (what the agents
    /// themselves will see — on Windows a GUI app and a terminal read the same
    /// registry PATH), then the stable install locations, then nvm-windows' newest
    /// installed version as a last, pinned resort.
    public static string? FindNode(IReadOnlyDictionary<string, string> env, Func<string, bool>? isExecutable = null)
    {
        isExecutable ??= PathText.IsExecutableFile;
        var stable = StableNodePaths(env);
        if (ProcessRunner.OnPath("node", env) is { } onPath) return StableNodeAlias(onPath, stable, isExecutable);
        if (stable.FirstOrDefault(isExecutable) is { } hit) return hit;
        // nvm-windows without its symlink (switched off, or never `nvm use`d):
        // the newest version it holds, which is pinned and Diagnostics says so.
        if (env.TryGetValue("NVM_HOME", out var nvm) && Directory.Exists(nvm))
        {
            try
            {
                var newest = Directory.EnumerateDirectories(nvm, "v*")
                    .OrderBy(d => Path.GetFileName(d), Comparer<string>.Create(ClaudeModWiring.Compare))
                    .Select(d => Path.Combine(d, "node.exe")).LastOrDefault(isExecutable);
                if (newest is not null) return newest;
            }
            catch { /* fall through */ }
        }
        WiringLog.Write("no node found on PATH or in any of " + string.Join(", ", stable));
        return null;
    }

    /// Swap a version-pinned path for a stable alias that resolves to the same binary
    /// (nvm-windows' `nodejs` symlink for `…\nvm\v20.11.0\node.exe`). The input comes
    /// back unchanged when no alias resolves to the same file: a machine with only a
    /// pinned node genuinely has none, and Diagnostics says so rather than this
    /// guessing at a path that does not exist.
    public static string StableNodeAlias(string path, IReadOnlyList<string> candidates, Func<string, bool>? isExecutable = null)
    {
        isExecutable ??= PathText.IsExecutableFile;
        if (PathText.RealPath(path) is not { } target) return path;
        var alias = candidates.FirstOrDefault(c =>
            !PathText.Same(c, path) && isExecutable(c)
            && string.Equals(PathText.RealPath(c), target, StringComparison.OrdinalIgnoreCase));
        return alias ?? path;
    }

    /// Whether `node` is one of the aliases that survive an upgrade.
    public static bool IsStableNode(string node, IReadOnlyDictionary<string, string> env) =>
        StableNodePaths(env).Any(p => PathText.Same(p, node));

    /// The Claude Code on this machine: the native install's versions folder first,
    /// then `claude --version`, which only an npm-installed Claude Code needs.
    public static string? ClaudeCodeVersion(string? home = null, IReadOnlyDictionary<string, string>? env = null)
    {
        home ??= AgentBarHome.RealHome;
        if (ClaudeModWiring.InstalledCLIVersion(home) is { } v) return v;
        if (ResolveClaude(home, env ?? WiringEnvironment.ProcessEnvironment()) is not { } claude) return null;
        var out_ = ProcessRunner.Run(claude, new[] { "--version" }, Path.GetTempPath(), TimeSpan.FromSeconds(5));
        return out_ is null ? null : ClaudeModWiring.ParseVersion(out_);
    }

    /// `claude` the way a terminal would find it: PATH (`claude.exe`, or npm's
    /// `claude.cmd`), then the native installer's `%USERPROFILE%\.local\bin`.
    public static string? ResolveClaude(string home, IReadOnlyDictionary<string, string> env)
    {
        if (ProcessRunner.OnPath("claude", env) is { } hit) return hit;
        var native = Path.Combine(home, ".local", "bin", OperatingSystem.IsWindows() ? "claude.exe" : "claude");
        return PathText.IsExecutableFile(native) ? native : null;
    }
}
