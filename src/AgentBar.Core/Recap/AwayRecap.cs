using AgentBar.Core.Games;
using AgentBar.Core.Requests;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Recap;

/// What happened while the person was away, said once when they come back: the
/// pill reads "away · 3 done · 1 waiting" for a minute and a half, and the open
/// island leads with the whole sentence until it closes. Never opens anything:
/// the pill is already there, and only its words change.
///
/// Away is the threshold the banners use (`Notifier.quietSettle`): two minutes
/// with no input. The span starts where the input stopped, not where the
/// threshold was crossed, so "while you were away" means all of it.
public sealed record AwayRecap
{
    public double Since { get; init; }
    public int Done { get; init; }
    public int Failed { get; init; }
    public int Waiting { get; init; }
    /// How long the longest of those has waited, in seconds.
    public double LongestWait { get; init; }
    public int ByRules { get; init; }
    /// One clause naming what failed while away ("tests failed in agentbar"),
    /// null when nothing measured did. See `AwayFailure`.
    public string? Failure { get; init; }

    public bool IsEmpty => Done == 0 && Failed == 0 && Waiting == 0 && ByRules == 0 && Failure is null;

    /// `ledger` is the decision ledger's rows (mapped by the host); `requests` the
    /// approval requests waiting now.
    public static AwayRecap Make(double since, double until, IEnumerable<HistoryStore.Record> history,
                                 IEnumerable<LedgerEntry> ledger, IReadOnlyList<ApprovalRequest> requests,
                                 IReadOnlyList<AwayFailure>? failures = null)
    {
        var (summary, _) = HistoryDigest.Digest(history, since, until);
        var waitingSince = requests.Select(r => r.Ts).Where(t => t > 0).ToList();
        return new AwayRecap
        {
            Since = since,
            Done = summary.Sessions - summary.Failed,
            Failed = summary.Failed,
            Waiting = requests.Count,
            LongestWait = waitingSince.Count > 0 ? Math.Max(0, until - waitingSince.Min()) : 0,
            ByRules = LedgerEntry.ByRules(ledger, since, until),
            Failure = AwayFailure.Clause(failures ?? Array.Empty<AwayFailure>(), since, until),
        };
    }

    /// For the pill, which is narrower than the notch: "away · 3 done · 1 waiting".
    public string Pill
    {
        get
        {
            var parts = new List<string> { "away" };
            if (Waiting > 0) parts.Add($"{Waiting} waiting");
            if (Done > 0) parts.Add($"{Done} done");
            if (Failed > 0) parts.Add($"{Failed} failed");
            if (parts.Count == 1 && ByRules > 0) parts.Add($"rules: {ByRules}");
            if (Failure is { } f) parts.Add(f);
            return string.Join(" · ", parts);
        }
    }

    /// For the open island: the whole of it, in a sentence.
    public string Sentence(double until)
    {
        var parts = new List<string>();
        if (Done > 0) parts.Add($"{Done} finished");
        if (Failed > 0) parts.Add($"{Failed} failed");
        if (Waiting > 0)
        {
            var w = (int)(LongestWait / 60);
            parts.Add($"{Waiting} waiting on you" + (w >= 1 ? $", the longest {w} min" : ""));
        }
        if (ByRules > 0) parts.Add($"your rules answered {ByRules}");
        if (Failure is { } f) parts.Add(f);
        var minutes = Math.Max(1, (int)((until - Since) / 60));
        return $"While you were away ({minutes} min): " + string.Join(", ", parts) + ".";
    }
}

/// A failure a session showed while the person was away, from what the session
/// itself carries: its state went to `error`, or the newest finished shell command
/// in its transcript's current turn came back `is_error` (`LiveFeed`). "While
/// away" is the session's own `ts` — its last state write — falling inside the
/// span; the command's own time is not read, so a failed command only counts on a
/// session that has stopped working and last wrote while away.
public sealed record AwayFailure(string Project, string? Command, double At)
{
    /// What the sessions say, read once on coming back. A working session's
    /// failed command is not counted: the agent is likely still dealing with it.
    public static List<AwayFailure> From(IEnumerable<Session> sessions, double since, double until,
                                         Func<Session, LiveFeed.Feed>? feed = null)
    {
        var read = feed ?? (s => LiveFeed.Read(s));
        var out_ = new List<AwayFailure>();
        foreach (var s in sessions)
        {
            if (!(s.Ts >= since && s.Ts <= until)) continue;
            string? command = null;
            if (s.AgentId == "claude" && !s.State.IsWorking())
            {
                var f = read(s);
                if (f.Output is { IsError: true } o && o.After >= 0 && o.After < f.Items.Count
                    && f.Items[o.After] is LiveFeed.Item.Tool { Name: "Bash" } t)
                    command = t.Arg;
            }
            if (command is null && s.State != SessionState.Error) continue;
            out_.Add(new AwayFailure(s.Project, command, s.Ts));
        }
        return out_;
    }

    /// One clause for the newest failure in the span, "+N more" for the rest;
    /// null when none. Only a command with `test`, `tests` or `pytest` as a word
    /// is called a test run.
    public static string? Clause(IReadOnlyList<AwayFailure> all, double since, double until)
    {
        var inSpan = all.Where(f => f.At >= since && f.At <= until).ToList();
        if (inSpan.Count == 0) return null;
        var f = inSpan[0];
        foreach (var x in inSpan) if (f.At < x.At) f = x;
        var what = f.Command is { } c ? (IsTestRun(c) ? "tests failed" : "a command failed") : "an error";
        var project = Text.Chars.TrimSpaces(f.Project);
        var out_ = project.Length == 0 ? what : $"{what} in {project}";
        if (inSpan.Count > 1) out_ += $" +{inSpan.Count - 1} more";
        return out_;
    }

    public static bool IsTestRun(string command)
    {
        var words = new List<string>();
        var cur = new System.Text.StringBuilder();
        foreach (var r in command.ToLowerInvariant().EnumerateRunes())
        {
            if (System.Text.Rune.IsLetter(r)) { cur.Append(r.ToString()); continue; }
            if (cur.Length > 0) { words.Add(cur.ToString()); cur.Clear(); }
        }
        if (cur.Length > 0) words.Add(cur.ToString());
        return words.Any(w => w is "test" or "tests" or "pytest");
    }
}

/// Watches for the person leaving and coming back, and holds the recap between.
/// No clock of its own: the host calls `Tick` with the idle time (`InputIdle`) every
/// couple of seconds, from whatever timer it already runs. Not thread-safe; call it
/// from one thread (the UI's).
public sealed class AwayWatch
{
    /// `Notifier.quietSettle`: two minutes with no input.
    public const double AwayAfter = 120;
    public const double ShowFor = 90;

    public double? LeftAt { get; private set; }
    public AwayRecap? Current { get; private set; }
    private double shownAt;

    /// One look at the idle clock. Returns true when what the pill says changed.
    public bool Tick(double idle, double now, Func<double, AwayRecap> make)
    {
        var changed = false;
        if (Current is not null && now - shownAt > ShowFor)
        {
            Current = null; changed = true;
        }
        if (idle >= AwayAfter)
        {
            LeftAt ??= now - idle;
            if (Current is not null) { Current = null; changed = true; }
        }
        else if (LeftAt is { } left && idle < 5)
        {
            LeftAt = null;
            var recap = make(left);
            if (!recap.IsEmpty)
            {
                Current = recap;
                shownAt = now;
                changed = true;
            }
        }
        return changed;
    }

    /// The person looked: the pill can stop repeating it.
    public void Seen() => Current = null;

    /// The preference key: the same name the Mac keeps in UserDefaults.
    public const string PrefKey = "awayRecap";

    /// On unless switched off.
    public static bool Enabled(IPrefsStore prefs) => prefs.GetBool(PrefKey) ?? true;

    public static void SetEnabled(IPrefsStore prefs, bool on) => prefs.SetBool(PrefKey, on);
}
