using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AgentBar.Core.Json;
using AgentBar.Core.Sessions;
using AgentBar.Core.Wiring;

namespace AgentBar.Core.Recap;

/// How much the repository moved while a session was open.
///
/// Read the name carefully, because the wording is the feature: this is **what
/// changed in the repo**, not what the agent did. You edit in the same working tree,
/// two sessions can share one checkout, and a build can drop files in. Nothing here
/// can separate those, and pretending otherwise would be the kind of number people
/// quote in a standup. So every string AgentBar shows says "changed", and the
/// measurement is bounded honestly: no baseline, no answer.
public record struct RepoChange
{
    public int Files { get; set; }
    public int Added { get; set; }
    public int Removed { get; set; }
    private string? _base;
    /// Short sha the span was measured from, so a surprising row can be checked.
    public string Base { readonly get => _base ?? ""; set => _base = value; }

    public RepoChange(int files = 0, int added = 0, int removed = 0, string @base = "")
    {
        Files = files; Added = added; Removed = removed; _base = @base;
    }

    public readonly bool IsEmpty => Files == 0;

    /// The `change` object of a history record.
    public readonly Dictionary<string, object> Json() => new()
    {
        ["files"] = Files, ["added"] = Added, ["removed"] = Removed, ["base"] = Base,
    };

    /// Null unless `json` is an object; missing or non-numeric fields read as zero.
    public static RepoChange? FromJson(JsonElement? json)
    {
        if (json is not { ValueKind: JsonValueKind.Object } o) return null;
        return new RepoChange(
            ToInt(JsonRead.NSNumberIntValue(JsonRead.Get(o, "files"))),
            ToInt(JsonRead.NSNumberIntValue(JsonRead.Get(o, "added"))),
            ToInt(JsonRead.NSNumberIntValue(JsonRead.Get(o, "removed"))),
            JsonRead.AsString(JsonRead.Get(o, "base")) ?? "");
    }

    private static int ToInt(long? v) => (int)Math.Clamp(v ?? 0, int.MinValue, int.MaxValue);
}

public sealed class WorkDiff
{
    public static readonly WorkDiff Shared = new();

    /// One file's line counts. `Binary` because `--numstat` prints `-` for a binary
    /// file rather than a number, and counting that as zero lines changed would make
    /// a replaced image look like no change at all.
    public readonly record struct Stat(int Added = 0, int Removed = 0, bool Binary = false);

    /// What the tree looked like when the session was first seen.
    public sealed record Baseline(string Head, IReadOnlyDictionary<string, Stat> Dirt)
    {
        // `Dirt`: work already uncommitted at that moment. Subtracted at the end, so a
        // session that opened on top of half-finished work is not credited with it.
    }

    private readonly object _lock = new();
    /// sessionId → baseline, or `null` recorded deliberately: the cwd is not a
    /// repository (or has no commits), and asking again every tick is wasted work.
    /// A key present with a null value is "claimed / no baseline"; an absent key is
    /// "never seen" (Swift's `Baseline??`).
    private readonly Dictionary<string, Baseline?> _baselines = new(StringComparer.Ordinal);
    /// When each id was last in the live set, so baselines for sessions that are long
    /// gone do not accumulate for as long as the app runs. Pruned generously late:
    /// the record that consumes a baseline is written asynchronously, *after* the
    /// session disappeared, and dropping it early would silently cost the numbers.
    private readonly Dictionary<string, double> _lastSeen = new(StringComparer.Ordinal);
    private const double ForgetAfter = 600;

    // MARK: - Wiring

    /// Called from the session fan-out. Takes a baseline the first time a session is
    /// seen and never again — the span is "since AgentBar first noticed you", which
    /// is why a session already running when the app launched gets no numbers at all.
    ///
    /// Returns the background task taking the baselines (or a completed one), so a
    /// caller that must know when they landed — a test — can wait; nothing on screen does.
    public Task Observe(IEnumerable<Session> sessions, double? now = null)
    {
        var list = sessions.ToList();
        var t = now ?? Session.UnixNow();
        var fresh = new List<Session>();
        lock (_lock)
        {
            foreach (var s in list) _lastSeen[s.Id] = t;
            foreach (var (id, at) in _lastSeen.ToList())
            {
                if (t - at <= ForgetAfter) continue;
                _lastSeen.Remove(id);
                _baselines.Remove(id);
            }
            // Claimed here, under the lock, before git runs: the store changes several
            // times a second while a session starts, and every change used to spawn
            // another baseline for the same id — the last to finish won, possibly one
            // taken after the agent's first edits. A claimed slot reads as "no
            // baseline" until git answers, which is the honest answer meanwhile.
            foreach (var s in list)
            {
                if (!s.Started || s.Cwd.Length == 0) continue;
                if (_baselines.ContainsKey(s.Id)) continue;
                _baselines[s.Id] = null;
                fresh.Add(s);
            }
        }
        if (fresh.Count == 0) return Task.CompletedTask;
        // Off the UI thread: this shells out to git, and nothing on screen is
        // waiting for the answer.
        return Task.Run(() =>
        {
            foreach (var s in fresh)
            {
                var baseline = BaselineAt(s.Cwd);
                lock (_lock)
                {
                    // Forgotten meanwhile means gone; do not bring it back.
                    if (_baselines.ContainsKey(s.Id)) _baselines[s.Id] = baseline;
                }
            }
        });
    }

    /// The span's change, or null when it cannot be measured honestly. Blocking —
    /// `HistoryStore` calls it from its own serial writer.
    public RepoChange? Change(string sessionId, string cwd)
    {
        Baseline? known;
        lock (_lock) _baselines.TryGetValue(sessionId, out known);
        if (known is null || cwd.Length == 0) return null;
        return ChangeAt(cwd, known);
    }

    // MARK: - git

    /// Swift `baseline(at:)`.
    public static Baseline? BaselineAt(string cwd)
    {
        var head = Git(new[] { "rev-parse", "HEAD" }, cwd)?.Trim();
        if (string.IsNullOrEmpty(head)) return null;
        var dirt = Git(new[] { "diff", "--numstat", "HEAD" }, cwd) is { } text
            ? Numstat(text) : new Dictionary<string, Stat>(StringComparer.Ordinal);
        return new Baseline(head, dirt);
    }

    /// Swift `change(at:since:)`.
    public static RepoChange? ChangeAt(string cwd, Baseline baseline)
    {
        // A reset, or a jump to an unrelated branch, makes the span meaningless: the
        // diff would describe the distance between two histories rather than a day's
        // work. Refuse rather than report it.
        if (Git(new[] { "merge-base", "--is-ancestor", baseline.Head, "HEAD" }, cwd) is null) return null;
        if (Git(new[] { "diff", "--numstat", baseline.Head }, cwd) is not { } text) return null;
        var outp = Delta(baseline.Dirt, Numstat(text));
        outp.Base = baseline.Head.Length > 7 ? baseline.Head[..7] : baseline.Head;
        return outp.IsEmpty ? null : outp;
    }

    /// `git diff --numstat` output → per-file counts. Format is
    /// `<added>\t<removed>\t<path>`, with `-` in both numeric columns for binaries.
    public static Dictionary<string, Stat> Numstat(string text)
    {
        var outp = new Dictionary<string, Stat>(StringComparer.Ordinal);
        foreach (var raw in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            // git for Windows prints LF, but a wrapper (a .cmd shim) may hand back CRLF.
            var line = raw.EndsWith('\r') ? raw[..^1] : raw;
            var parts = line.Split('\t', 3);
            if (parts.Length != 3) continue;
            var path = parts[2];
            if (parts[0] == "-" || parts[1] == "-")
                outp[path] = new Stat(Binary: true);
            else
                outp[path] = new Stat(ParseInt(parts[0]), ParseInt(parts[1]));
        }
        return outp;
    }

    private static int ParseInt(string s) =>
        int.TryParse(s, System.Globalization.NumberStyles.AllowLeadingSign,
                     System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0;

    /// What the span added on top of what was already uncommitted when it began.
    ///
    /// Per file, and floored at zero: a session that *reverted* pre-existing edits
    /// produces a smaller diff than the baseline, and a negative line count is not a
    /// thing anyone can read. A file whose net is nothing is dropped entirely, so
    /// "7 files" means seven files that actually differ.
    ///
    /// It compares counts, not content, and that biases it **downwards**: rewriting
    /// eight already-uncommitted lines into eight different ones leaves the file's
    /// `+8/-0` unchanged and reports nothing. Exact when the tree was clean at the
    /// baseline, which is the ordinary case; never an overstatement otherwise, which
    /// is the side to err on for a number someone repeats.
    public static RepoChange Delta(IReadOnlyDictionary<string, Stat> baseline, IReadOnlyDictionary<string, Stat> now)
    {
        var outp = new RepoChange();
        foreach (var (path, stat) in now)
        {
            Stat? was = baseline.TryGetValue(path, out var w) ? w : null;
            if (stat.Binary)
            {
                // No line counts to compare, so the only honest question is whether
                // it was already dirty before the session started.
                if (was is null) outp.Files += 1;
                continue;
            }
            var added = Math.Max(0, stat.Added - (was?.Added ?? 0));
            var removed = Math.Max(0, stat.Removed - (was?.Removed ?? 0));
            if (added + removed <= 0) continue;
            outp.Files += 1;
            outp.Added += added;
            outp.Removed += removed;
        }
        return outp;
    }

    /// "7 files +210 −80" — the tail a history row carries. A true minus sign, not a
    /// hyphen, because it sits next to a plus.
    public static string Describe(RepoChange c)
    {
        var s = $"{c.Files} file{(c.Files == 1 ? "" : "s")}";
        if (c.Added > 0) s += $" +{c.Added}";
        if (c.Removed > 0) s += $" −{c.Removed}";
        return s;
    }

    // MARK: - Finding git without summoning a dialog

    /// Running `/usr/bin/git` on a Mac with no developer tools does not fail — it pops
    /// the "install the command line tools" dialog, which is exactly the kind of thing
    /// rule 2 says must never unfold over someone's screen because a background task
    /// felt like it. Windows has no such shim: `git.exe` is either on PATH (Git for
    /// Windows, scoop, winget) or it is not, and a missing one is no diff, never a
    /// prompt. The macOS branch is kept only because Core's tests run there.
    public static readonly string? Tool = FindTool();

    private static string? FindTool()
    {
        if (OperatingSystem.IsMacOS())
        {
            foreach (var path in new[] { "/opt/homebrew/bin/git", "/usr/local/bin/git" })
                if (PathText.IsExecutableFile(path)) return path;
            var installed = new[] { "/Library/Developer/CommandLineTools/usr/bin/git",
                                    "/Applications/Xcode.app/Contents/Developer/usr/bin/git" };
            return installed.Any(PathText.IsExecutableFile) ? "/usr/bin/git" : null;
        }
        var env = new Dictionary<string, string>(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
            if (e.Key is string k && e.Value is string v) env[k] = v;
        if (ProcessRunner.OnPath("git", env) is { } hit) return hit;
        if (OperatingSystem.IsWindows())
        {
            // Git for Windows' installer can leave PATH alone ("use Git from Git Bash
            // only"); its own copy is still where it always is.
            foreach (var root in new[] { env.GetValueOrDefault("ProgramFiles"), env.GetValueOrDefault("LOCALAPPDATA") is { } la ? Path.Combine(la, "Programs") : null })
            {
                if (string.IsNullOrEmpty(root)) continue;
                var p = Path.Combine(root, "Git", "cmd", "git.exe");
                if (PathText.IsExecutableFile(p)) return p;
            }
        }
        return null;
    }

    /// null on any failure — a non-zero exit, a missing git, a directory that is not a
    /// repository. Callers turn that into "no numbers", never into zero.
    ///
    /// `Session.GitBranch` reads `.git/HEAD` by hand precisely so it never does this;
    /// it is evaluated for every row on every render, about once a second. This runs
    /// twice in a session's whole life, off the UI thread. The two are not in
    /// conflict, and neither should be "fixed" to match the other.
    ///
    /// Always `git -C <cwd>` as well as the working directory, so a path git resolves
    /// differently from the process (a junction, a subst drive) still means the same
    /// repository.
    public static string? Git(IReadOnlyList<string> args, string cwd, double timeout = 8)
    {
        if (Tool is not { } tool) return null;
        var full = new List<string>(args.Count + 2) { "-C", cwd };
        full.AddRange(args);
        return Run(tool, full, cwd, timeout);
    }

    /// The runner itself, separate from git so the deadline can be tested with a
    /// child that is guaranteed to hang — which no git invocation reliably is.
    /// `anyExit` keeps the output of a tool that prints what it found and exits
    /// non-zero over what it could not read.
    public static string? Run(string tool, IReadOnlyList<string> args, string cwd,
                              double timeout = 8, bool anyExit = false)
    {
        if (!Directory.Exists(cwd)) return null;
        var psi = new ProcessStartInfo
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = cwd,
            StandardOutputEncoding = Encoding.UTF8,
        };
        var ext = Path.GetExtension(tool).ToLowerInvariant();
        if (OperatingSystem.IsWindows() && ext is ".cmd" or ".bat")
        {
            // A shim git (some package managers ship `git.cmd`) starts only through cmd.
            psi.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
            psi.ArgumentList.Add("/d");
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(tool);
        }
        else
        {
            psi.FileName = tool;
        }
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["GIT_OPTIONAL_LOCKS"] = "0";     // never take index.lock for a read
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";

        Process p;
        try
        {
            if (Process.Start(psi) is not { } started) return null;
            p = started;
        }
        catch { return null; }

        using (p)
        {
            // Drained on threads of their own, and killed at the deadline. The macOS
            // comment here used to say a slow mount must not pin a queue forever, and
            // then the code did exactly that: a wait with nothing to end it. A
            // repository on a stalled network share, or a `git` waiting on a lock
            // somebody else holds, took the queue with it — and a full pipe would
            // deadlock the pair before the wait even began.
            //
            // Dedicated threads rather than the thread pool: the pool hands a reader a
            // worker only when one is free, and when every worker is blocked — the
            // caller's own among them — the reader never starts, and a child that
            // answered at once comes back as a timeout. macOS CI caught that.
            string? data = null;
            using var done = new ManualResetEventSlim(false);
            var reader = new Thread(() =>
            {
                try { data = p.StandardOutput.ReadToEnd(); } catch { data = null; }
                done.Set();
            }) { IsBackground = true, Name = "agentbar.run.out" };
            var drain = new Thread(() =>
            {
                try { p.StandardError.ReadToEnd(); } catch { /* nothing to keep */ }
            }) { IsBackground = true, Name = "agentbar.run.err" };
            reader.Start();
            drain.Start();
            if (!done.Wait(TimeSpan.FromSeconds(timeout)))
            {
                try { p.Kill(entireProcessTree: true); } catch { /* gone */ }
                done.Wait(TimeSpan.FromSeconds(1));   // let the reader finish on the EOF
                return null;
            }
            if (!p.WaitForExit(TimeSpan.FromSeconds(Math.Max(1, timeout))))
            {
                try { p.Kill(entireProcessTree: true); } catch { /* gone */ }
                return null;
            }
            int code;
            try { code = p.ExitCode; } catch { return null; }
            if (!anyExit && code != 0) return null;
            return data;
        }
    }
}
