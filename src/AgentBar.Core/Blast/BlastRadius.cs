using AgentBar.Core.Ledger;
using AgentBar.Core.Requests;
using AgentBar.Core.Rules;

namespace AgentBar.Core.Blast;

/// What a permission request can reach, said in a few words above the buttons:
/// `deletes`, `outside repo`, `network`, `secrets`. The person reads the command
/// either way; these say where to look first, and how much a yes can cost.
///
/// Display only. Nothing here answers anything or feeds a rule — `RuleEngine`
/// decides what a rule may approve, from its own tables, and stops at the first
/// reason. This reads the same tables and keeps going, because a card should name
/// every reach a command has, not the first one that disqualifies it. Where the two
/// could disagree, this one errs toward saying more: a chip too many costs a
/// glance, a chip too few is a yes nobody weighed.
///
/// The severity sets how deliberate Allow has to be on the island (the hold
/// button): `Low` is a click, `Medium` and `High` are held.
///
/// Windows: command names are looked up the way `RuleEngine.CommandName` folds them
/// (no case, no `.exe`), PowerShell and cmd spellings sit beside the POSIX ones, and
/// paths are compared without case wherever Windows paths are.
public static class BlastRadius
{
    public enum Severity { Low = 0, Medium = 1, High = 2 }

    /// How long Allow is held before it answers. Zero is a plain click.
    public static TimeSpan Hold(this Severity s) => s switch
    {
        Severity.Low => TimeSpan.Zero,
        Severity.Medium => TimeSpan.FromSeconds(0.6),
        _ => TimeSpan.FromSeconds(1.2),
    };

    public enum Kind
    {
        Privileged, Deletes, Discards, Publishes, PipesToShell, Network,
        AgentConfig, Secrets, System, OutsideRepo, InlineCode,
        Processes, MachineSettings, Permissions, Substitution,
        Truncated, Invisible,
    }

    public sealed record Chip(Kind Kind, string Label, Severity Severity);

    /// The highest severity among `chips`, `Low` when there are none.
    public static Severity SeverityOf(IEnumerable<Chip> chips) =>
        chips.Select(c => c.Severity).DefaultIfEmpty(Severity.Low).Max();

    /// Every reach this request has, most severe first, each kind once.
    /// `cwd` is the session's directory; when it is empty nothing can be called
    /// outside it, and that check is skipped rather than guessed.
    public static IReadOnlyList<Chip> Chips(ApprovalRequest request, string cwd)
    {
        var found = new List<Chip>();
        if (request.DroppedInvisible) found.Add(Make(Kind.Invisible));
        switch (request.Context)
        {
            case ApprovalContext.Bash b:
                if (b.Command.Length >= RuleEngine.MaxCommandLength) found.Add(Make(Kind.Truncated));
                found.AddRange(CommandChips(b.Command, cwd));
                break;
            case ApprovalContext.Question or ApprovalContext.Plan:
                break;
            default:
                if (DecisionLedger.FilePath(request) is { } path) found.AddRange(PathChips(path, cwd));
                if (NetworkTools.Contains(request.ToolName)) found.Add(Make(Kind.Network));
                break;
        }
        return Ordered(found);
    }

    /// Tools whose whole job is to reach off the machine.
    public static readonly IReadOnlySet<string> NetworkTools = new HashSet<string> { "WebFetch", "WebSearch" };

    // MARK: - Commands

    public static List<Chip> CommandChips(string command, string cwd)
    {
        var found = new List<Chip>();
        if (RuleEngine.Carries(command, "$(") || RuleEngine.Carries(command, "`"))
            found.Add(Make(Kind.Substitution));
        var segments = Split(command);
        for (var i = 0; i < segments.Count; i++)
        {
            var afterPipe = i > 0 && segments[i - 1].Joiner == "|";
            found.AddRange(SegmentChips(segments[i].Words, afterPipe, cwd));
        }
        return found;
    }

    /// One command of a line: its head word decides most of it, its paths the rest.
    private static List<Chip> SegmentChips(List<string> words, bool afterPipe, string cwd)
    {
        var found = new List<Chip>();
        var at = 0;
        // Assignments and wrappers sit in front of the command the line is about.
        while (at < words.Count)
        {
            var w = words[at];
            if (w.IndexOf('=') > 0 && !w.StartsWith('-') && !w.StartsWith('/')) { at++; continue; }
            var wrapper = RuleEngine.CommandName(w);
            if (Privileged.Contains(wrapper))
            {
                found.Add(Make(Kind.Privileged, wrapper));
                at++;
                while (at < words.Count && words[at].StartsWith('-')) at++;
                continue;
            }
            if (PassThrough.Contains(wrapper))
            {
                at++;
                while (at < words.Count && words[at].StartsWith('-')) at++;
                continue;
            }
            break;
        }
        if (at >= words.Count) return found;
        var name = RuleEngine.CommandName(words[at]);
        var args = words.Skip(at + 1).ToList();
        var sub = Subcommand(args);
        var flags = new HashSet<string>(args.Where(a => a.StartsWith('-')), StringComparer.Ordinal);
        var refusedFlag = RuleEngine.RefusedSpelling(name, args) is not null
            || (RuleEngine.RefusedArguments.TryGetValue(name, out var bad) && args.Any(bad.Contains));

        if (Shells.Contains(name) && afterPipe) found.Add(Make(Kind.PipesToShell));
        switch (name)
        {
            case "rm" or "rmdir" or "unlink" or "shred" or "srm"
                or "del" or "erase" or "rd" or "remove-item" or "ri":
                found.Add(refusedFlag || name == "shred" ? Make(Kind.Deletes, "deletes", Severity.High) : Make(Kind.Deletes));
                break;
            case "dd" or "mkfs" or "truncate" or "format" or "format-volume" or "clear-disk" or "cipher":
                found.Add(Make(Kind.Deletes, "overwrites", Severity.High));
                break;
            case "find" when flags.Contains("-delete"):
                found.Add(Make(Kind.Deletes, "deletes", Severity.High));
                break;
            case "find" when flags.Overlaps(new[] { "-exec", "-execdir", "-ok", "-okdir" }):
                found.Add(Make(Kind.InlineCode, "find -exec"));
                break;
            case "git":
                if (sub == "push")
                {
                    var forced = flags.Overlaps(new[] { "--force", "-f", "--force-with-lease", "--mirror", "--delete", "-d" });
                    found.Add(forced ? Make(Kind.Discards, "force push", Severity.High) : Make(Kind.Publishes, "git push"));
                }
                else if (DiscardingGit.Contains(sub) || flags.Contains("--hard"))
                    found.Add(Make(Kind.Discards, "discards changes", Severity.High));
                else if (HistoryGit.Contains(sub))
                    found.Add(Make(Kind.Discards, "rewrites history"));
                else if (sub is "clone" or "fetch" or "pull")
                    found.Add(Make(Kind.Network));
                break;
            case "gh" when sub is "release" or "repo" or "secret" or "auth" or "ssh-key" or "api":
                found.Add(Make(Kind.Publishes, $"gh {sub}", sub is "secret" or "auth" ? Severity.High : Severity.Medium));
                break;
            case var tool when Publishers.Contains(tool) && sub is "publish" or "unpublish" or "push":
                found.Add(Make(Kind.Publishes, $"{tool} {sub}", Severity.High));
                break;
            case "docker" when sub == "push":
                found.Add(Make(Kind.Publishes, "docker push", Severity.High));
                break;
            case "kubectl" when sub is "delete" or "apply" or "drain" or "exec":
                found.Add(Make(Kind.Publishes, $"kubectl {sub}", Severity.High));
                break;
            case "chmod" when args.Any(RuleEngine.RefusedMode) || flags.Contains("-R"):
                found.Add(Make(Kind.Permissions));
                break;
            case "chown" or "chgrp" or "icacls" or "cacls" or "takeown" or "set-acl":
                found.Add(Make(Kind.Permissions));
                break;
        }
        if (NetworkCommands.Contains(name)) found.Add(Make(Kind.Network));
        if (ProcessCommands.Contains(name)) found.Add(Make(Kind.Processes));
        if (SettingsCommands.Contains(name)) found.Add(Make(Kind.MachineSettings));
        var inline = InlineFlags.TryGetValue(name, out var fl)
            ? args.Where(fl.Contains).OrderBy(a => a, StringComparer.Ordinal).FirstOrDefault()
            : null;
        if (inline is not null) found.Add(Make(Kind.InlineCode, $"{name} {inline}"));
        else if (InlineCommands.Contains(name)) found.Add(Make(Kind.InlineCode, name));
        foreach (var word in args)
        {
            if (word.StartsWith('-')) continue;
            if (RuleEngine.LooksLikePath(word) && !(SlashSwitches.Contains(name) && IsCmdSwitch(word)))
                found.AddRange(PathChips(word, cwd));
            // `type .env` names a credential in the working folder without a separator;
            // it is no less a secret for that (macOS 1.68.2).
            else if (IsSecretName(word))
                found.Add(Make(Kind.Secrets));
        }
        return found;
    }

    /// A bare file name that names a credential: `.env`, `.env.local`, `id_rsa`,
    /// `server.pem`, `credentials.json`. A word with no dot (`credentials`) is more
    /// often a subcommand or prose than a file, so it needs one.
    public static bool IsSecretName(string word)
    {
        if (string.IsNullOrEmpty(word) || word.Contains('=') || !(word.Contains('.') || word.StartsWith("id_", StringComparison.Ordinal)))
            return false;
        var probe = "/" + word;
        return SecretPaths.Any(p => probe.Contains(p, StringComparison.OrdinalIgnoreCase));
    }

    /// Windows' own commands, whose options are written `/c`, `/q`, `/s:x`. Only for
    /// these is such a word an option rather than a path at the root: anywhere else
    /// `/x` is judged as a path, because a chip too few is the costly mistake.
    public static readonly IReadOnlySet<string> SlashSwitches = Set("cmd", "del", "erase", "rd", "rmdir", "copy",
        "xcopy", "robocopy", "move", "dir", "attrib", "icacls", "cacls", "takeown", "schtasks", "reg", "taskkill",
        "format", "start", "sc", "netsh", "bcdedit", "powercfg", "shutdown", "setx", "wmic", "dism", "findstr",
        "where", "type", "cipher", "runas");

    /// `/c`, `/q`, `/s:x`: a cmd switch, not a path at the root of the drive.
    private static bool IsCmdSwitch(string word) =>
        word.Length >= 2 && word[0] == '/' && char.IsAsciiLetter(word[1])
        && (word.Length == 2 || word[2] == ':');

    // MARK: - Paths

    public static List<Chip> PathChips(string path, string cwd)
    {
        var @base = cwd.Length == 0 ? "/" : cwd;
        var full = RuleEngine.Absolute(path, @base);
        var cmp = RulePath.IgnoresCase(full) || RulePath.IgnoresCase(@base)
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var found = new List<Chip>();
        if (AgentConfigPaths.FirstOrDefault(p => full.Contains(p, cmp)) is { } hit)
            found.Add(Make(Kind.AgentConfig, hit is "/.git/hooks" or "/.git/config" ? "git config" : "agent config"));
        if (SecretPaths.Any(p => full.Contains(p, cmp))) found.Add(Make(Kind.Secrets));
        if (SystemPaths.Any(p => full.StartsWith(p, cmp))
            || WindowsSystemPaths.Any(p => full.Contains(p, cmp))
            || full.Contains("/Library/LaunchAgents", cmp) || full.Contains("/Library/LaunchDaemons", cmp))
            found.Add(Make(Kind.System));
        if (cwd.Length > 0 && !RuleEngine.IsInside(full, cwd)
            && !ScratchPaths.Any(p => full.StartsWith(p, cmp))
            && !WindowsScratchPaths.Any(p => full.Contains(p, cmp)))
            found.Add(Make(Kind.OutsideRepo));
        return found;
    }

    // MARK: - Tables

    public static readonly IReadOnlySet<string> Privileged = Set("sudo", "doas", "su", "pkexec", "run0", "runas", "gsudo");
    /// Words that run the command after them: stepped over, not judged.
    public static readonly IReadOnlySet<string> PassThrough = Set("command", "env", "time", "nice", "nohup",
        "timeout", "stdbuf", "caffeinate", "exec", "start", "start-process", "call");
    public static readonly IReadOnlySet<string> Shells = Set("sh", "bash", "zsh", "fish", "dash", "ksh", "csh", "tcsh",
        "cmd", "powershell", "pwsh", "iex", "invoke-expression");
    public static readonly IReadOnlySet<string> NetworkCommands = Set("curl", "wget", "nc", "ncat", "netcat", "ngrok",
        "ssh", "scp", "rsync", "sftp", "ftp", "telnet",
        "invoke-webrequest", "iwr", "invoke-restmethod", "irm", "bitsadmin", "certutil", "start-bitstransfer");
    public static readonly IReadOnlySet<string> ProcessCommands = Set("kill", "killall", "pkill", "shutdown", "reboot", "halt",
        "taskkill", "stop-process", "spps", "stop-computer", "restart-computer", "logoff");
    public static readonly IReadOnlySet<string> SettingsCommands = Set("launchctl", "defaults", "crontab", "systemsetup",
        "diskutil", "csrutil", "security", "codesign", "spctl", "xattr", "pmset", "networksetup",
        "reg", "regedit", "schtasks", "sc", "netsh", "bcdedit", "powercfg", "set-executionpolicy",
        "set-itemproperty", "new-itemproperty", "register-scheduledtask", "set-service", "new-service",
        "setx", "wmic", "dism", "manage-bde", "set-mppreference", "add-mppreference");
    /// Commands whose whole job is to run text as code.
    public static readonly IReadOnlySet<string> InlineCommands = Set("eval", "osascript", "iex", "invoke-expression",
        "mshta", "wscript", "cscript", "rundll32", "regsvr32");
    public static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> InlineFlags =
        new Dictionary<string, IReadOnlySet<string>>
        {
            ["sh"] = Set("-c"), ["bash"] = Set("-c"), ["zsh"] = Set("-c"),
            ["python"] = Set("-c"), ["python3"] = Set("-c"), ["py"] = Set("-c"),
            ["node"] = Set("-e", "--eval", "-p", "--print"),
            ["perl"] = Set("-e", "-E"), ["ruby"] = Set("-e"), ["php"] = Set("-r"),
            ["cmd"] = SetIgnoringCase("/c", "/k", "/r"),
            ["powershell"] = SetIgnoringCase("-c", "-command", "-e", "-ec", "-encodedcommand", "-enc"),
            ["pwsh"] = SetIgnoringCase("-c", "-command", "-e", "-ec", "-encodedcommand", "-enc"),
        };
    public static readonly IReadOnlySet<string> DiscardingGit = Set("clean", "reset", "checkout", "restore", "stash", "rm");
    public static readonly IReadOnlySet<string> HistoryGit = Set("rebase", "filter-branch", "update-ref", "reflog", "gc", "prune");

    /// How permission itself is configured: an agent editing these edits its own leash.
    public static readonly IReadOnlyList<string> AgentConfigPaths =
        RuleEngine.RefusedPaths.TakeWhile(p => p != "/.ssh/").ToArray();
    public static readonly IReadOnlyList<string> SecretPaths = new[]
    {
        "/.ssh/", "/.aws/", "/.gnupg/", "/.netrc", "/.npmrc", "/.pypirc",
        "authorized_keys", "id_rsa", "id_ed25519", ".pem", ".p12",
        ".keychain", "credentials", "/.env", ".env.", ".pfx", ".ppk",
        "/Microsoft/Credentials/", "/Microsoft/Protect/",
    };
    public static readonly IReadOnlyList<string> SystemPaths = new[] { "/etc/", "/private/etc/", "/System/", "/Library/" };
    /// Windows' own folders, matched anywhere after the drive (`C:/Windows/…`).
    public static readonly IReadOnlyList<string> WindowsSystemPaths = new[]
    {
        ":/Windows/", ":/Program Files", ":/ProgramData/", "/Start Menu/Programs/Startup",
    };
    public static readonly IReadOnlySet<string> Publishers = Set("npm", "pnpm", "yarn", "cargo", "twine", "gem", "pod", "dotnet", "nuget");
    /// Where reaching outside the project is routine: temp space and device sinks.
    public static readonly IReadOnlyList<string> ScratchPaths = new[]
    {
        "/tmp/", "/private/tmp/", "/var/folders/", "/dev/null", "/dev/stdout", "/dev/stderr",
    };
    /// The Windows temp folders (`%TEMP%` lives under the profile's AppData).
    public static readonly IReadOnlyList<string> WindowsScratchPaths = new[] { "/AppData/Local/Temp/", ":/Windows/Temp/" };

    // MARK: - Small helpers

    /// The first word that is not an option — for git, after stepping over the
    /// options that take a value (`-C dir`, `-c key=value`).
    public static string Subcommand(IReadOnlyList<string> args)
    {
        var i = 0;
        while (i < args.Count)
        {
            var a = args[i];
            if (a is "-C" or "-c") { i += 2; continue; }
            if (!a.StartsWith('-')) return a;
            i++;
        }
        return "";
    }

    public static Chip Make(Kind kind, string? label = null, Severity? severity = null) =>
        new(kind, label ?? DefaultLabel[kind], severity ?? DefaultSeverity[kind]);

    public static readonly IReadOnlyDictionary<Kind, string> DefaultLabel = new Dictionary<Kind, string>
    {
        [Kind.Privileged] = "sudo", [Kind.Deletes] = "deletes", [Kind.Discards] = "discards changes",
        [Kind.Publishes] = "publishes", [Kind.PipesToShell] = "pipes into a shell", [Kind.Network] = "network",
        [Kind.AgentConfig] = "agent config", [Kind.Secrets] = "secrets", [Kind.System] = "system files",
        [Kind.OutsideRepo] = "outside repo", [Kind.InlineCode] = "inline code", [Kind.Processes] = "kills processes",
        [Kind.MachineSettings] = "system settings", [Kind.Permissions] = "permissions",
        [Kind.Substitution] = "substitution", [Kind.Truncated] = "cut off", [Kind.Invisible] = "hidden characters",
    };

    public static readonly IReadOnlyDictionary<Kind, Severity> DefaultSeverity = new Dictionary<Kind, Severity>
    {
        [Kind.Privileged] = Severity.High, [Kind.Deletes] = Severity.Medium, [Kind.Discards] = Severity.High,
        [Kind.Publishes] = Severity.Medium, [Kind.PipesToShell] = Severity.High, [Kind.Network] = Severity.Medium,
        [Kind.AgentConfig] = Severity.High, [Kind.Secrets] = Severity.High, [Kind.System] = Severity.Medium,
        [Kind.OutsideRepo] = Severity.Medium, [Kind.InlineCode] = Severity.Medium, [Kind.Processes] = Severity.Medium,
        [Kind.MachineSettings] = Severity.Medium, [Kind.Permissions] = Severity.Medium,
        [Kind.Substitution] = Severity.Medium, [Kind.Truncated] = Severity.High, [Kind.Invisible] = Severity.High,
    };

    /// One chip per kind, keeping the most severe; most severe first, then the
    /// order the kinds are declared in, so a card reads the same every time.
    public static IReadOnlyList<Chip> Ordered(IEnumerable<Chip> chips)
    {
        var best = new Dictionary<Kind, Chip>();
        foreach (var c in chips)
            if (!best.TryGetValue(c.Kind, out var have) || have.Severity < c.Severity) best[c.Kind] = c;
        return best.Values.OrderByDescending(c => c.Severity).ThenBy(c => (int)c.Kind).ToList();
    }

    public sealed record Segment(List<string> Words, string Joiner);

    /// The line cut into commands at `|`, `||`, `&&`, `;`, `&` and line breaks
    /// outside quotes, each command cut into unquoted words. A redirect's target
    /// becomes a word of its own, so it is judged as a path like any other.
    public static List<Segment> Split(string line)
    {
        var segments = new List<Segment>();
        var words = new List<string>();
        var word = new System.Text.StringBuilder();
        var inWord = false;
        char? open = null;
        void EndWord()
        {
            if (!inWord) return;
            words.Add(word.ToString()); word.Clear(); inWord = false;
        }
        void EndSegment(string joiner)
        {
            EndWord();
            if (words.Count > 0) segments.Add(new Segment(words, joiner));
            words = new List<string>();
        }
        var i = 0;
        while (i < line.Length)
        {
            var ch = line[i];
            if (open is { } q)
            {
                if (ch == q) open = null; else word.Append(ch);
            }
            else if (ch is '\'' or '"') { open = ch; inWord = true; }
            else if (ch is ' ' or '\t') EndWord();
            else if (ch is '\n' or '\r' or ';') EndSegment(";");
            else if (ch is '|' or '&')
            {
                var doubled = i + 1 < line.Length && line[i + 1] == ch;
                if (ch == '&' && ((i > 0 && line[i - 1] == '>') || (i + 1 < line.Length && line[i + 1] == '>')))
                {
                    // `2>&1`, `&>file`: a redirect, not a joiner.
                    word.Append(ch); inWord = true;
                }
                else
                {
                    EndSegment(doubled ? new string(ch, 2) : ch.ToString());
                    if (doubled) i++;
                }
            }
            else if (ch is '>' or '<')
            {
                // `2>err.log`, `>>out`, `> file`: the descriptor stays behind, the
                // target starts a word of its own.
                if (inWord && word.ToString().All(char.IsDigit)) { word.Clear(); inWord = false; }
                EndWord();
                while (i + 1 < line.Length && line[i + 1] is '>' or '&') i++;
            }
            else { word.Append(ch); inWord = true; }
            i++;
        }
        EndSegment("");
        return segments.Where(s => s.Words.Count > 0).ToList();
    }

    private static IReadOnlySet<string> Set(params string[] items) => new HashSet<string>(items, StringComparer.Ordinal);
    private static IReadOnlySet<string> SetIgnoringCase(params string[] items) =>
        new HashSet<string>(items, StringComparer.OrdinalIgnoreCase);
}
