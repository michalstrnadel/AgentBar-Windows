using AgentBar.Core.Ledger;
using AgentBar.Core.Requests;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Rules;

/// Answers a permission request from a rule the human wrote, and records that it did.
/// The only code path in AgentBar that writes an answer nobody clicked.
///
/// The posture, in one line: **a rule is the person deciding in advance, so the
/// product's job is to make sure the thing it answers is the thing they pictured.** A
/// rule is keyed by the ledger's `shape` — `bash:git push` — which is coarse on purpose,
/// because arguments never repeat and are where a secret would be. Coarse is fine for a
/// denial: refusing more than you meant costs a prompt. It is not fine for an approval,
/// so every approval is checked a second time against the **live command**, and
/// `Refusal(for:)` is what stands between a shape and a silent yes.
///
/// Everything here degrades to the ordinary prompt. A rule that does not match, a rules
/// file that will not parse, a command that will not tokenise, a request with no
/// session, a path this code cannot read: all of them mean nobody answers, and nobody
/// answering is exactly the product without rules.
///
/// Windows: the table is the macOS one, grown — never shrunk — by what Windows adds:
/// `powershell`, `cmd`, `reg` and their kind among the commands; `AppData`, the Windows
/// folder and the Startup folder among the places; and the second spellings an NTFS
/// name has (`.SSH~1`, `.env.`, `.env::$DATA`, `NUL`) as refusals of their own
/// (`RulePath.WindowsTrick`). Directories compare by component and, on Windows, without
/// case, so `C:\work` is never inside `C:\workshop` (`RulePath`).
public sealed class RuleEngine
{
    public static RuleEngine Shared { get; } = new();

    public sealed record Verdict(string Behavior, RulesStore.Rule Rule);

    /// One firing, kept in memory for this launch so a surface can say what just
    /// happened without re-reading the ledger. The ledger is the record; this is the
    /// glance.
    public sealed record Firing(double At, string RuleId, string Decision, string Would, string Display);

    private readonly object _lock = new();
    /// Requests already answered, by `ApprovalRequest.Identity`. The store refreshes on
    /// every directory event and every two seconds, and the hook needs up to 100 ms to
    /// collect its answer — without this the same rule would write the same answer
    /// repeatedly and the ledger would count one decision many times.
    private readonly HashSet<string> _answered = new(StringComparer.Ordinal);
    /// Requests a **watching** rule has already written a note about. Without this the
    /// two-second poll would file one "would have allowed" per tick for the whole ten
    /// minutes a request can be pending.
    private readonly HashSet<string> _noted = new(StringComparer.Ordinal);
    private readonly List<Firing> _firings = new();

    /// Newest first, capped: a glance, not a log.
    public IReadOnlyList<Firing> Recent
    {
        get { lock (_lock) return _firings.ToList(); }
    }

    /// True when this request was answered from a rule and must not be shown as pending.
    /// False for everything else, including every failure.
    ///
    /// `RequestStore.AnsweredElsewhere` is the seam: `r => RuleEngine.Shared.Handle(r, …)`.
    public bool Handle(ApprovalRequest request, Session? session, RulesStore.Load? load = null, double? now = null,
                       DecisionLedger? ledger = null, bool? rulesEnabled = null, string? answersDir = null)
    {
        if (!(rulesEnabled ?? RulesStore.Enabled)) return false;
        bool seen;
        lock (_lock) seen = _answered.Contains(request.Identity);
        if (seen) return true;

        var t = now ?? Session.UnixNow();
        ledger ??= DecisionLedger.Shared;
        var rules = (load ?? RulesStore.Cached()).RuleList;
        var cwd = request.Cwd.Length == 0 ? session?.Cwd ?? "" : request.Cwd;
        if (VerdictFor(request, cwd, rules) is not { } verdict) return false;

        // Watching: work out the answer, write it down, and do not give it. The card
        // appears, the human decides, and a week of these is how somebody learns whether
        // the rule matches what they pictured — before it has approved anything.
        if (!verdict.Rule.Answers)
        {
            bool alreadyNoted;
            lock (_lock)
            {
                alreadyNoted = !_noted.Add(request.Identity);
                if (!alreadyNoted) Remember(new Firing(t, verdict.Rule.Id, "watch", verdict.Behavior, request.Display));
            }
            if (!alreadyNoted)
                ledger.RecordDecision("watch", request, session, via: "rule", rule: verdict.Rule.Id,
                                      would: verdict.Behavior, now: t);
            return false;
        }

        // A denying rule may say why, in the person's words — the refusal then steers the
        // agent instead of leaving it to guess and try the next thing.
        var tell = verdict.Behavior == "deny" ? verdict.Rule.Tell : "";
        // The row first. If it cannot be written the rule does not answer: an answer with
        // no row naming its rule is the one thing rule 3 forbids, and the human deciding
        // instead costs a click. (F22)
        if (!ledger.RecordNow(verdict.Behavior, request, session, via: "rule", rule: verdict.Rule.Id, now: t))
            return false;
        if (!AnswerWriter.Write(verdict.Behavior, request, message: tell.Length == 0 ? null : tell, answersDir: answersDir))
            return false;

        lock (_lock)
        {
            _answered.Add(request.Identity);
            Remember(new Firing(t, verdict.Rule.Id, verdict.Behavior, "", request.Display));
        }
        return true;
    }

    private void Remember(Firing f)
    {
        _firings.Insert(0, f);
        if (_firings.Count > 20) _firings.RemoveRange(20, _firings.Count - 20);
    }

    /// Drops the memory of requests that no longer exist, so a long-running app does not
    /// accumulate identities for ever. `RequestStore.LiveIdentities` is the seam.
    public void Forget(IReadOnlySet<string> live)
    {
        lock (_lock)
        {
            _answered.IntersectWith(live);
            _noted.IntersectWith(live);
        }
    }

    // MARK: - Matching

    /// Which rule, if any, speaks for this request. Pure: every input is a parameter,
    /// which is what makes the table below testable.
    public static Verdict? VerdictFor(ApprovalRequest request, string cwd, IReadOnlyList<RulesStore.Rule> rules)
    {
        // A question is not a permission, and a denial is not an answer to one: the hook
        // drops a deny on a question as stale and keeps waiting, while the card was
        // hidden as answered and the ledger said "deny" for nothing denied.
        if (request.Questions is not null) return null;
        var shape = DecisionLedger.Shape(request);
        var matching = rules.Where(r => Matches(r, shape, request.AgentId, cwd)).ToList();
        if (matching.Count == 0) return null;
        // Deny wins. A person who wrote both meant the stricter one, and this is how every
        // access list on earth resolves the same collision.
        if (matching.FirstOrDefault(r => r.Decision == "deny") is { } deny) return new Verdict("deny", deny);
        if (matching.FirstOrDefault(r => r.IsAllow) is not { } allow) return null;
        // The second look, at the live command rather than its shape.
        if (Refusal(request, cwd) is not null) return null;
        return new Verdict("allow", allow);
    }

    public static bool Matches(RulesStore.Rule rule, string shape, string agent, string cwd)
    {
        // A watching rule matches — being matched is the whole of what it does. An `off`
        // rule does not, which is what makes "off" different from "watch".
        if (rule.Mode == RulesStore.Mode.Off || !(rule.Shape == shape || ServerWide(rule.Shape, shape))) return false;
        if (rule.Agent.Length != 0 && rule.Agent != agent) return false;
        if (rule.Cwd.Length == 0) return true;          // denials only; enforced at load
        // A directory inside the one that was named is still inside it — that is what
        // "in this repository" means to the person who picked it. By component, so
        // `C:\work` never covers `C:\workshop`; without case on Windows.
        return RulePath.DirectoryIsWithin(cwd, rule.Cwd);
    }

    /// `tool:mcp__github__*` — every tool of one MCP server. The one wildcard a rule may
    /// hold, and only a denial may hold it (`RulesStore.Validate`).
    public static bool ServerWide(string ruleShape, string shape) =>
        ServerPrefix(ruleShape) is { } prefix && shape.StartsWith(prefix, StringComparison.Ordinal) && shape.Length > prefix.Length;

    /// `tool:mcp__github__` for `tool:mcp__github__*`; null for any other shape.
    public static string? ServerPrefix(string ruleShape)
    {
        if (!ruleShape.StartsWith("tool:mcp__", StringComparison.Ordinal) || !ruleShape.EndsWith("__*", StringComparison.Ordinal)
            || ruleShape.Length < "tool:mcp__".Length + 3)
            return null;
        var server = ruleShape["tool:mcp__".Length..^3];
        if (server.Length == 0 || server.Contains('*')) return null;
        return ruleShape[..^1];
    }

    // MARK: - What an approval will never do

    /// Why this request may not be approved by a rule, or null when it may.
    ///
    /// Every clause here is a case where the shape is a true description of the request
    /// and still not enough to say yes. Denials never come through here: refusing more
    /// than you meant is safe, approving more than you meant is the failure this whole
    /// feature has to not have.
    public static string? Refusal(ApprovalRequest request, string cwd)
    {
        // A plan approval is a keystroke at a dialog, not a hook decision. A question is
        // not a permission at all.
        if (request.IsPlanRequest) return "a plan review is approved in the terminal, not by a rule";
        if (request.Questions is not null) return "a question is not a permission";
        if (cwd.Length == 0) return NoDirectory;
        if (request.DroppedInvisible) return "a request carrying a character the reader drops";

        switch (request.Context)
        {
            case ApprovalContext.Bash bash:
                // The hook cuts a command at 2,000 UTF-16 units and adds `…`, so a line
                // this long may be the head of one whose tail nobody here can see — and
                // the tail is exactly where a second command would sit. (F21)
                if (bash.Command.Length >= MaxCommandLength) return "a command too long to have been read whole";
                return RefusalInCommand(bash.Command, cwd);
            case null or ApprovalContext.Diff or ApprovalContext.Write:
                // Every other tool is judged by the file it names. A tool that names
                // nothing this code understands is not understood, and a rule does not
                // get to approve what it cannot read.
                if (DecisionLedger.FilePath(request) is not { } path) return "this tool names nothing a rule can check";
                return RefusalInPath(path, cwd);
            default:
                return "not an ordinary permission";
        }
    }

    private const string NoDirectory = "nobody knows which directory this ran in";

    /// Where the permission hook cuts a command (`cap(i.command, 2000)`).
    public const int MaxCommandLength = 2_000;

    /// Commands that end the matter as the command itself, or under a wrapper. Some are
    /// destructive, some reach off the machine, some can run anything at all — the
    /// common property is that no argument makes them routine. Compared after
    /// `CommandName` folds case and drops `.exe`, so `CURL.EXE` is `curl`.
    public static readonly IReadOnlySet<string> RefusedCommands = new HashSet<string>(StringComparer.Ordinal)
    {
        "sudo", "doas", "su", "pkexec", "run0",
        "shred", "mkfs", "dd", "truncate", "chown", "chgrp",
        "curl", "wget", "nc", "ncat", "netcat", "ngrok", "ssh", "scp", "rsync", "sftp",
        "codesign", "spctl", "xattr", "csrutil", "diskutil", "launchctl", "systemsetup",
        "security", "op", "gpg", "keychain", "defaults", "crontab", "at",
        "osascript", "open", "eval", "exec", "source",
        "kill", "killall", "pkill", "shutdown", "reboot", "halt",
        // A shell, and the small family of tools whose entire job is to run some other
        // command, are the same case as `sudo`: the word says one thing and the
        // arguments do another. `sh -c` carries a whole command line that never meets
        // the clause above it.
        "sh", "bash", "zsh", "fish", "dash", "ksh", "csh", "tcsh",
        "xargs", "nohup", "timeout", "nice", "stdbuf", "watch", "script",
        // Windows. The shells and script hosts (each runs whatever it is handed), the
        // ways to run as somebody else, the registry, services, scheduled tasks, ACLs,
        // the network fetchers Windows ships, and the tools that alias or link a path —
        // `subst` and `mklink` make a name inside the directory mean a place outside it.
        "powershell", "pwsh", "cmd", "wsl", "wscript", "cscript", "mshta", "rundll32", "regsvr32",
        "runas", "gsudo", "psexec", "start", "explorer", "msiexec",
        "reg", "regedit", "sc", "schtasks", "icacls", "cacls", "takeown", "attrib",
        "certutil", "bitsadmin", "ftp", "tftp", "winrm", "netsh", "net", "net1",
        "taskkill", "logoff", "format", "diskpart", "bcdedit", "fsutil", "vssadmin", "wmic",
        "setx", "cmdkey", "robocopy", "subst", "mklink", "cipher",
        // PowerShell's own verbs for the same acts: run a string, run elsewhere, fetch,
        // change policy, services and the registry, switch Defender off for a folder.
        "invoke-expression", "iex", "invoke-command", "icm", "start-process", "saps",
        "invoke-webrequest", "iwr", "invoke-restmethod", "irm", "start-bitstransfer", "start-job",
        "set-executionpolicy", "new-service", "set-service", "stop-process", "spps",
        "new-itemproperty", "set-itemproperty", "remove-itemproperty", "set-acl",
        "add-mppreference", "set-mppreference", "new-psdrive", "invoke-item", "ii",
    };

    /// Words `DecisionLedger.Verb` steps over on its way to the command the shape is named
    /// after. This table has to step over the same ones, or the two disagree about which
    /// word is the command — and the half that disagrees here is the half that says yes.
    public static readonly IReadOnlySet<string> Wrappers = new HashSet<string>(StringComparer.Ordinal) { "command", "env" };

    /// Where a tool may legitimately live outside the rule's directory. `/usr/bin/git` is
    /// outside every repository on the machine and is still just git (Git Bash maps it to
    /// its own). Deliberately POSIX only: a Windows path to a binary (`C:/Program Files/…`)
    /// is not on this list, so a command written that way must live inside the directory
    /// or comes back to the person.
    public static readonly IReadOnlyList<string> ToolDirectories = new[]
    {
        "/usr/bin/", "/bin/", "/usr/sbin/", "/sbin/", "/usr/libexec/",
        "/usr/local/bin/", "/opt/homebrew/bin/", "/opt/local/bin/",
    };

    /// Flags and words that turn one of these tools into a different kind of act. Per
    /// command, not global: `-r` is a catastrophe for the remover and routine for `grep`.
    public static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> RefusedArguments =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            ["rm"] = Set("-r", "-rf", "-fr", "-R", "-f", "--recursive", "--force", "-drf"),
            // …and the options that hand git a program to run: grep's pager, a diff or
            // text-conversion driver, another git's helpers.
            ["git"] = Set("--force", "-f", "--force-with-lease", "--hard",
                          "-O", "--open-files-in-pager", "--ext-diff", "--textconv",
                          "--upload-pack", "--receive-pack", "--exec", "--exec-path", "--config-env"),
            ["chmod"] = Set("777", "666", "+s", "-R", "--recursive", "a+w"),
            ["mv"] = Set("-f", "--force"),
            ["cp"] = Set("-f", "--force"),
            ["npm"] = Set("--force", "-f"),
            ["brew"] = Set("--force", "-f"),
            // A search that deletes what it finds, or runs something on it, is not a
            // search. `find . -delete` reads like the most harmless line in this file.
            ["find"] = Set("-delete", "-exec", "-execdir", "-ok", "-okdir", "-fprintf", "-fls"),
            // An interpreter handed a snippet on the command line is a shell by another
            // name; the same interpreter handed a file in the repository is ordinary work.
            ["python"] = Set("-c"), ["python3"] = Set("-c"), ["py"] = Set("-c"),
            ["node"] = Set("-e", "--eval", "-p", "--print"),
            ["perl"] = Set("-e", "-E"), ["ruby"] = Set("-e"), ["php"] = Set("-r"), ["deno"] = Set("eval"),
            // PowerShell's removers and their aliases take `-Recurse` and `-Force` in any
            // case and any unambiguous prefix; the letter clusters below catch those.
            ["remove-item"] = Set("-r", "-R", "-f", "-F", "--recurse", "--force"),
            ["ri"] = Set("-r", "-R", "-f", "-F"), ["del"] = Set("-r", "-R", "-f", "-F"),
            ["erase"] = Set("-r", "-R", "-f", "-F"), ["rd"] = Set("-r", "-R", "-f", "-F"),
            ["rmdir"] = Set("-r", "-R", "-f", "-F"),
        };

    /// Subcommands that discard work, rewrite history, or hand out rights. A rule may
    /// still be written for `git status`; it may not cover these by accident.
    public static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> RefusedSubcommands =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            ["git"] = Set("clean", "reset", "checkout", "restore", "rm", "stash", "filter-branch",
                          "update-ref", "reflog", "gc", "prune", "push", "remote", "config",
                          "submodule", "worktree", "apply", "am", "rebase", "cherry-pick", "revert"),
            ["gh"] = Set("auth", "secret", "ssh-key", "repo", "release", "api"),
            ["npm"] = Set("publish", "login", "adduser", "token", "unpublish"),
            ["docker"] = Set("run", "exec", "rm", "rmi", "system", "login"),
            ["kubectl"] = Set("delete", "apply", "exec", "drain", "cordon"),
            ["brew"] = Set("uninstall", "remove", "services"),
            ["winget"] = Set("uninstall", "remove", "configure", "settings", "source"),
        };

    /// Places a rule may never reach, whatever the command. The first group is how
    /// permission itself is configured — a rule that could approve an edit to the rules,
    /// the hooks or an agent's settings would be a rule that can widen itself. The second
    /// is where credentials live. The last is Windows' own: the per-user application
    /// data (where agents and editors keep settings), the system folders, and the
    /// Startup folder, which is how something runs at the next sign-in. Matched on the
    /// path with `/` separators; without case wherever paths are (`RulePath.IgnoresCase`).
    public static readonly IReadOnlyList<string> RefusedPaths = new[]
    {
        "/.agentbar/", "/.claude/", "/.claude-", "/.codex/", "/.copilot/", "/.cursor/",
        "/.gemini/", "/.qwen/", "/.config/opencode/", "/.git/hooks", "/.git/config",
        "/.ssh/", "/.aws/", "/.gnupg/", "/.netrc", "/.npmrc", "/.pypirc",
        "/etc/", "/dev/", "/System/", "/Library/LaunchAgents", "/Library/LaunchDaemons",
        "authorized_keys", "id_rsa", "id_ed25519", ".pem", ".p12", ".keychain",
        "credentials", ".env",
        "/.vscode/", "/AppData/", ":/Windows/", ":/Program Files", ":/ProgramData/",
        "/Start Menu/Programs/Startup", "NTUSER.DAT", ".pfx", ".ppk",
    };

    private static IReadOnlySet<string> Set(params string[] items) => new HashSet<string>(items, StringComparer.Ordinal);

    /// The name a command word is looked up under: its last component, without case,
    /// without the extension Windows runs it by. `/usr/bin/CURL.exe` is `curl`. Folding
    /// only ever finds more of the table, never less.
    public static string CommandName(string word)
    {
        var name = DecisionLedger.LastPathComponent(word.Replace('\\', '/')).ToLowerInvariant();
        foreach (var ext in new[] { ".exe", ".cmd", ".bat", ".com", ".ps1", ".vbs", ".js", ".msc" })
            if (name.Length > ext.Length && name.EndsWith(ext, StringComparison.Ordinal))
                return name[..^ext.Length];
        return name;
    }

    /// The reason a bash command may not be approved from a rule, or null.
    public static string? RefusalInCommand(string command, string cwd)
    {
        var line = command.Trim();
        if (line.Length == 0) return "an empty command";
        if (RulePath.Directory(cwd) is not { } dir) return NoDirectory;
        cwd = dir;
        var windows = RulePath.IgnoresCase(cwd);

        // FIRST, and the reason the rest is safe to reason about as one command:
        // `DecisionLedger.Verb` takes the shape from the FIRST command on the line, so a
        // chained line carries the shape of its head. A rule must never answer for the
        // tail it never saw. Searched by code unit; a lone `\r` is a line break to
        // everything that is not bash.
        foreach (var marker in new[] { "|", ";", "&", "\n", "\r", "$(", "`", ">", "<" })
            if (Carries(line, marker)) return "more than one command, a redirect or a substitution on one line";
        // SECOND: every word below is judged as the literal text it is, and the shell
        // does not run the literal text. A parameter, a backslash escape, a brace or a
        // glob is rewritten before the command sees it, so the path and flag clauses
        // would be checking a word that never arrives. On Windows the backslash is also
        // the path separator, and a path written with it is read one way by bash and
        // another by the program — so it is refused here either way.
        foreach (var marker in new[] { "$", "\\", "{", "*", "?", "[" })
            if (Carries(line, marker)) return "a word the shell rewrites before the command sees it";
        // The agents on Windows do not all run bash: PowerShell evaluates `(…)` inside an
        // argument and splats `@name`, cmd expands `%VAR%` and reads `^` as an escape. A
        // rule does not approve what one of the shells it may land in would rewrite. The
        // reason is given after the command's own table entries below, so a line the
        // Swift table already names keeps the reason it names (the shared fixtures say
        // which); it is given before anything could approve.
        var windowsRewrite = new[] { "%", "^", "(", ")" }.Any(m => Carries(line, m));
        // A quote that never closes is a line the shell refuses to run as written.
        if (HasUnterminatedQuote(line)) return "a command that will not tokenise";

        var words = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(Unquote).Where(w => w.Length > 0).ToList();
        windowsRewrite |= words.Any(w => w.StartsWith('@'));
        // A leading environment assignment is how the same command arrives wearing a
        // different hat.
        if (words.Count > 0 && words[0].Contains('=') && !words[0].StartsWith('-'))
            return "an environment assignment in front of the command";
        // The wrappers, for the reason `Wrappers` gives.
        while (words.Count > 0 && Wrappers.Contains(CommandName(words[0])))
        {
            words.RemoveAt(0);
            if (words.Count > 0 && words[0].Contains('=') && !words[0].StartsWith('-'))
                return "an environment assignment in front of the command";
        }
        if (words.Count == 0 || words[0].StartsWith('-')) return "a command that will not tokenise";
        var head = words[0];
        var name = CommandName(head);
        if (RefusedCommands.Contains(name)) return $"`{name}` is never approved by a rule";
        // The command is itself a path whenever it is written as one, and "a path outside
        // the directory the rule names" is a published clause — the one path nobody was
        // checking it against was the command's own. `/tmp/evil/npm test` matches a rule
        // somebody wrote for `npm test` while being a different program entirely.
        if (LooksLikePath(head))
        {
            if (RulePath.Absolute(head, cwd) is not { } full) return Unreadable;
            if (RefusedFragment(full, windows) is { } fragment) return $"`{fragment}` is never approved by a rule";
            if (windows && RulePath.WindowsTrick(full) is { } trick) return trick;
            if (!ToolDirectories.Any(d => full.StartsWith(d, StringComparison.Ordinal)) && !RulePath.IsInside(full, cwd))
                return "a command run from outside the directory the rule names";
        }

        words.RemoveAt(0);
        if (RefusedArguments.TryGetValue(name, out var refusedArgs)
            && refusedArgs.Intersect(words).OrderBy(s => s, StringComparer.Ordinal).FirstOrDefault() is { } bad)
            return $"`{name} {bad}` is never approved by a rule";
        if (RefusedSpelling(name, words) is { } spelled) return $"`{name} {spelled}` is never approved by a rule";
        if (windowsRewrite) return "a word the shell rewrites before the command sees it";
        // Where git will run when the line says `git -C <dir>`: every later relative path
        // is git's to read from there, not from `cwd`.
        (string Dir, string Base)? gitDir = null;
        if (RefusedSubcommands.TryGetValue(name, out var subs))
        {
            var sub = words.Count > 0 ? words[0] : null;
            if (name == "git" && sub == "-C")
            {
                switch (GitDirectory(line, cwd))
                {
                    case GitDir.Refused r: return r.Reason;
                    case GitDir.RunsIn ri:
                        gitDir = (ri.Dir, ri.Base);
                        sub = ri.Subcommand;
                        break;
                }
                // The rule was matched on the shape, and the shape was cut from the line
                // by `DecisionLedger.Verb`, which splits on blanks and knows no quotes. A
                // subcommand the shell reads differently from the shape is a rule
                // answering for a command it was not written for.
                if (sub is null || DecisionLedger.Verb(line) != $"git {sub}")
                    return "a `git -C` line the shape reads differently from the shell";
            }
            else if (sub is not null && sub.StartsWith('-'))
            {
                // An option in front of the subcommand is the tool's own, not the
                // subcommand's: `git -c core.pager=… log` sets what runs, and the shape
                // — named after the subcommand — never says so.
                return $"an option in front of `{name}`'s subcommand";
            }
            if (sub is not null && subs.Contains(sub)) return $"`{name} {sub}` is never approved by a rule";
        }
        foreach (var word in words)
        {
            // Under `git -C`, a relative path is read from the directory git moved to.
            // It is checked from there as well as from `cwd`: the two only ever add
            // refusals to each other.
            if (gitDir is { } g)
            {
                var eqAt = word.IndexOf('=');
                var value = eqAt >= 0 ? word[(eqAt + 1)..] : null;
                // `Dir` came out of the disk and `cwd` is as the agent wrote it, so the
                // path is read from `cwd` plus the part of `Dir` below `Base`.
                var below = (RulePath.Split(g.Dir)?.Parts ?? new List<string>())
                    .Skip(RulePath.Split(g.Base)?.Parts.Count ?? 0);
                var from = string.Join("/", new[] { cwd.TrimEnd('/') }.Concat(below));
                foreach (var candidate in new[] { word, value }.OfType<string>().Where(LooksLikePath))
                {
                    if (RulePath.Absolute(candidate, from) is not { } there) return Unreadable;
                    if (RefusalInPath(there, cwd) is { } reason) return reason;
                }
            }
            // `--output=/tmp/x` and `PREFIX=/usr/local` carry their path after the `=`;
            // read whole, they are a relative name that lands inside the directory on
            // paper. An option with a path glued on and no `=` (`-o/tmp/x`) has no edge
            // this code can find, so it is not understood.
            if (word.StartsWith('-') && !word.Contains('=') && LooksLikePath(word))
                return "an option with a path glued to it";
            var eq = word.IndexOf('=');
            if (eq >= 0)
            {
                var value = word[(eq + 1)..];
                if (LooksLikePath(value) && RefusalInPath(value, cwd) is { } reason) return reason;
            }
            if (LooksLikePath(word))
            {
                if (RefusalInPath(word, cwd) is { } reason) return reason;
            }
            else if (RefusedFragment("/" + word, windows) is { } fragment)
            {
                // A bare name is still the file it names. `cat .env` and `cat ./.env` are
                // one act; only one of them has a separator in it.
                return $"`{fragment}` is never approved by a rule";
            }
            else if (windows && RulePath.WindowsTrick("/" + word) is { } trick && !word.StartsWith('-'))
            {
                // `cat NUL`, `cat .env.` — a bare name Windows reads as another.
                return trick;
            }
        }
        return null;
    }

    private const string Unreadable = "a path written a way this code cannot read";

    // MARK: - git -C <dir>

    public abstract record GitDir
    {
        public sealed record Refused(string Reason) : GitDir;
        /// `Dir` is where git will run and `Base` is `cwd`, both through the disk;
        /// `Subcommand` is the first word after the last `-C <dir>`.
        public sealed record RunsIn(string Dir, string Base, string Subcommand) : GitDir;
    }

    /// Where `git -C <dir> … <subcommand>` runs, or why a rule may not say yes to it.
    ///
    /// `-C` is the one option in front of git's subcommand a rule may approve: it changes
    /// where git runs, not what it runs, so it is safe exactly when the place is one the
    /// rule already covers. Every other option there stays refused.
    ///
    /// git applies each `-C` as a `chdir`, in order, each relative to the last. That is
    /// resolved the same way here — through the disk, each step on top of the one before
    /// — because that is what `chdir` does: it follows a link before it reads the `..`
    /// after it. Every step must exist, be a directory and stay inside `cwd`; one that
    /// does not is refused, not reasoned about. The containment test is by path
    /// component, so `/a/bc` is not inside `/a/b`, nor `C:\workshop` inside `C:\work`.
    ///
    /// The words are the shell's — quotes grouping, blanks splitting — because a
    /// directory with a space in it is one argument to git.
    public static GitDir GitDirectory(string line, string cwd)
    {
        var words = ShellWords(line);
        while (words.Count > 0 && Wrappers.Contains(CommandName(words[0].Text))) words.RemoveAt(0);
        if (words.Count == 0 || CommandName(words[0].Text) != "git")
            return new GitDir.Refused("a `git -C` line that will not tokenise");
        words.RemoveAt(0);

        // The structure first, the disk second: an option that is refused anyway says so
        // whatever the directories are.
        var steps = new List<(string Text, string Raw)>();
        while (words.Count > 0 && words[0].Text.StartsWith('-'))
        {
            if (words[0].Text != "-C") return new GitDir.Refused("an option in front of `git`'s subcommand");
            words.RemoveAt(0);
            if (words.Count == 0) return new GitDir.Refused("a `git -C` with no directory after it");
            steps.Add(words[0]);
            words.RemoveAt(0);
        }
        if (words.Count == 0 || words[0].Text.Length == 0)
            return new GitDir.Refused("a `git -C` with no subcommand after it");
        var sub = words[0].Text;

        if (RealDirectory(cwd) is not { } @base) return new GitDir.Refused("a `git -C` from a directory that is not on disk");
        var windows = RulePath.IgnoresCase(@base);
        var dir = @base;
        foreach (var step in steps)
        {
            var value = step.Text;
            // git skips an empty `-C ''`; a value that looks like an option is a directory
            // to git and a flag to everybody reading the line.
            if (value.Length == 0 || value.StartsWith('-'))
                return new GitDir.Refused("a `git -C` directory nobody would read the same way");
            // The shell expands a leading `~` only unquoted, and only as `~` or `~/…` here
            // — `~user` is somebody else's home.
            if (value.StartsWith('~'))
            {
                if (step.Raw != value || !(value == "~" || value.StartsWith("~/", StringComparison.Ordinal)))
                    return new GitDir.Refused("a `git -C` directory nobody would read the same way");
            }
            if (RulePath.Joined(value, dir) is not { } joined || RealDirectory(joined) is not { } next)
                return new GitDir.Refused("a `git -C` directory that is not on disk");
            if (RefusedFragment(next + "/", windows) is { } fragment)
                return new GitDir.Refused($"`{fragment}` is never approved by a rule");
            if (!RulePath.IsInside(next, @base))
                return new GitDir.Refused("a `git -C` directory outside the directory the rule names");
            dir = next;
        }
        return new GitDir.RunsIn(dir, @base, sub);
    }

    /// `path` through the disk when it names a directory that exists, else null.
    public static string? RealDirectory(string path) => RulePath.RealDirectory(path);

    /// Whether `path` is `base` or below it, compared component by component.
    public static bool IsInside(string path, string @base) => RulePath.IsInside(path, @base);

    /// A line cut into words the way a POSIX shell cuts it, for a line with no backslash,
    /// no `$` and no unterminated quote (the caller refused those): blanks split, `'…'`
    /// and `"…"` group and are removed. `Raw` is the word as written.
    public static List<(string Text, string Raw)> ShellWords(string line)
    {
        var output = new List<(string, string)>();
        var text = new System.Text.StringBuilder();
        var raw = new System.Text.StringBuilder();
        var inWord = false;
        char? open = null;
        foreach (var ch in line)
        {
            if (open is { } q)
            {
                raw.Append(ch);
                if (ch == q) open = null; else text.Append(ch);
            }
            else if (ch is ' ' or '\t')
            {
                if (inWord)
                {
                    output.Add((text.ToString(), raw.ToString()));
                    text.Clear();
                    raw.Clear();
                    inWord = false;
                }
            }
            else
            {
                inWord = true;
                raw.Append(ch);
                if (ch is '\'' or '"') open = ch; else text.Append(ch);
            }
        }
        if (inWord) output.Add((text.ToString(), raw.ToString()));
        return output;
    }

    /// A refused flag in a spelling the table does not list, or null. The table holds the
    /// flags; the shell accepts more ways of writing each. `-Rf`, `-rfv` and `-rv` are
    /// `-r` to the remover, `perl -le` is `perl -e`, and getopt takes any unambiguous
    /// prefix of a long option, so `--rec` is `--recursive`. A mode is the other half:
    /// `chmod 4755` sets setuid exactly as `+s` does.
    public static string? RefusedSpelling(string name, IReadOnlyList<string> words)
    {
        var refused = RefusedArguments.TryGetValue(name, out var r) ? r : new HashSet<string>();
        // Only single-letter entries can hide in a cluster; `find -delete` is one long
        // option written with one dash, not seven letters.
        var letters = refused.Where(f => f.Length == 2 && f.StartsWith('-') && f != "--").Select(f => f[1]).ToHashSet();
        var longFlags = refused.Where(f => f.StartsWith("--", StringComparison.Ordinal)).ToList();
        foreach (var word in words)
        {
            if (word.StartsWith("--", StringComparison.Ordinal))
            {
                var eq = word.IndexOf('=');
                var flag = eq >= 0 ? word[..eq] : word;
                if (flag.Length > 2 && longFlags.Any(l => l.StartsWith(flag, StringComparison.Ordinal))) return word;
            }
            else if (word.StartsWith('-') && word.Length > 2 && word[1..].Any(letters.Contains))
            {
                return word;
            }
        }
        if (name != "chmod") return null;
        return words.FirstOrDefault(w => !w.StartsWith('-') && RefusedMode(w));
    }

    /// A chmod mode that hands out rights: setuid, setgid or sticky, or write for
    /// everybody. Numeric or symbolic; a clause that names nobody (`+w`) is read as naming
    /// everybody, because which bits the umask spares is not on the line.
    public static bool RefusedMode(string mode)
    {
        if (mode.Length > 0 && mode.Length <= 4 && mode.All(c => c is >= '0' and <= '7'))
        {
            var digits = mode.Select(c => c - '0').ToList();
            if (digits.Count == 4 && digits[0] != 0) return true;   // setuid / setgid / sticky
            return (digits[^1] & 2) != 0;                           // world-writable
        }
        foreach (var clause in mode.Split(','))
        {
            var who = new string(clause.TakeWhile(c => "ugoa".Contains(c)).ToArray());
            var rest = clause[who.Length..];
            if (rest.Length == 0 || !"+=".Contains(rest[0])) continue;
            var perms = rest[1..];
            if (perms.Contains('s') || perms.Contains('t')) return true;
            if (perms.Contains('w') && (who.Length == 0 || who.Contains('o') || who.Contains('a'))) return true;
        }
        return false;
    }

    /// The reason a file this request names puts it out of a rule's reach, or null.
    public static string? RefusalInPath(string path, string cwd)
    {
        if (RulePath.Directory(cwd) is not { } dir) return NoDirectory;
        cwd = dir;
        var windows = RulePath.IgnoresCase(cwd);
        if (RulePath.Joined(path, cwd) is not { } joined || RulePath.Lexical(joined) is not { } full) return Unreadable;
        if (RefusedFragment(full, windows) is { } fragment) return $"`{fragment}` is never approved by a rule";
        if ((windows || RulePath.IgnoresCase(full)) && RulePath.WindowsTrick(joined) is { } trick) return trick;
        if (!RulePath.IsInside(full, cwd)) return "a path outside the directory the rule names";
        // Inside on paper is not inside on disk: a link (or a junction) in the repository
        // can point anywhere, and the tool follows it. Both ends are read as the disk has
        // them — `..` after a link included, which the text above cannot see.
        if (RulePath.Resolve(joined) is not { } real || RulePath.Resolve(cwd) is not { } @base)
            return "a path the disk will not resolve";
        if (RefusedFragment(real, windows || RulePath.IgnoresCase(real)) is { } realFragment)
            return $"`{realFragment}` is never approved by a rule";
        if (!RulePath.IsInside(real, @base)) return "a link that leads outside the directory the rule names";
        return null;
    }

    /// `path` with every link in it followed — through the deepest part that exists, so a
    /// file an edit is about to create resolves by its folder. The path itself when it
    /// cannot be resolved.
    public static string Resolved(string path) => RulePath.Resolve(path) ?? path;

    /// Which forbidden fragment this text carries, if any. Asked of a path an edit names,
    /// a path inside a command, and the command's own path. Separators are read as `/`;
    /// case is ignored where paths ignore it.
    public static string? RefusedFragment(string text, bool ignoreCase = false)
    {
        var t = RulePath.Slashes(text);
        var cmp = ignoreCase || OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return RefusedPaths.FirstOrDefault(f => t.Contains(f, cmp));
    }

    // MARK: - Small, dull helpers the table leans on

    /// Whether `marker` occurs in `line`, compared code unit by code unit.
    public static bool Carries(string line, string marker) => line.Contains(marker, StringComparison.Ordinal);

    /// A `'` or `"` the line opens and never closes, read the way a POSIX shell reads
    /// them: inside single quotes nothing is special but the closing `'`, inside double
    /// quotes a `'` is just a letter.
    public static bool HasUnterminatedQuote(string line)
    {
        char? open = null;
        foreach (var c in line)
        {
            if (open is { } q) { if (c == q) open = null; }
            else if (c is '\'' or '"') open = c;
        }
        return open is not null;
    }

    /// A token worth checking as a path: anything with a separator in it, a home-relative
    /// name, `.` and `..` (places with no separator in them: `ls ..` lists the parent),
    /// and — on any machine — a word that starts with a drive letter, `C:` or `C:x`,
    /// which names a place on drive C whether or not a separator follows.
    public static bool LooksLikePath(string word) =>
        word.StartsWith('/') || word.StartsWith('~') || word.Contains('/') || word.Contains('\\')
        || word is "." or ".."
        || (word.Length >= 2 && char.IsAsciiLetter(word[0]) && word[1] == ':');

    /// `path` read from `cwd`, `..` applied to the text; the path as written when it
    /// cannot be read (callers that judge it use `RulePath.Absolute`, which says so).
    public static string Absolute(string path, string cwd) => RulePath.Absolute(path, cwd) ?? RulePath.Slashes(path);

    /// Quotes are how a dangerous flag arrives looking like a word. Strip them before
    /// anything is compared; a quoted flag is still that flag. Curly ones too — a shell
    /// does not treat them as quotes, but a person who pasted a command out of a document
    /// may well have them, and the comparison must see the flag underneath either way.
    public static readonly IReadOnlySet<char> Quotes = new HashSet<char> { '"', '\'', '\u2018', '\u2019', '\u201C', '\u201D', '`' };

    public static string Unquote(string s) => new(s.Where(c => !Quotes.Contains(c)).ToArray());
}
