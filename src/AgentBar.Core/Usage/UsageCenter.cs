using System.Globalization;
using System.Text;
using System.Text.Json;
using AgentBar.Core.Home;
using AgentBar.Core.Json;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Usage;

/// One quota window that has a known ceiling: a percentage spent, and when it
/// starts over. Only windows a provider actually publishes get one — a meter drawn
/// against a ceiling nobody stated would be a picture of a number that does not
/// exist.
public sealed record UsageWindow(string Name, double UsedPercent, DateTimeOffset? ResetsAt)
{
    /// The question people actually ask. The meter shows what is spent; the
    /// number beside it says what is left, because that is the half you act on.
    public double RemainingPercent => Math.Max(0, 100 - UsedPercent);

    public bool Expired(DateTimeOffset? now = null)
    {
        if (ResetsAt is not { } r) return false;
        return r <= (now ?? DateTimeOffset.UtcNow);
    }
}

/// What each provider says you have spent, and what is left of it.
///
/// Almost all of it is read off this machine: Codex writes the exact
/// `used_percent` of its 5-hour and weekly windows into every rollout file,
/// Copilot keeps its own priced ledger in a SQLite database, Claude's transcripts
/// carry tokens. The one exception is Claude's *windows*, which exist nowhere
/// local and are asked for over the network only when someone switches that on —
/// see `ClaudeQuota`.
///
/// Stale data is worse than none (a March window shown in August), so every
/// reading carries a freshness guard and quietly disappears when its source stops
/// updating. A provider that publishes no ceiling gets no meter rather than a
/// meter against a guess.
///
/// Windows: the refresh runs on the thread pool, one pass at a time (the Swift serial
/// queue); `Changed` is raised through `post`, which the WPF app sets to its
/// dispatcher so observers run on the UI thread, as `onChange` ran on the main queue.
public sealed partial class UsageCenter : IDisposable
{
    private static readonly Lazy<UsageCenter> shared = new(() => new UsageCenter());
    public static UsageCenter Shared => shared.Value;

    public sealed record Reading
    {
        /// "Codex", "Claude", "Copilot"
        public string Provider { get; init; }
        /// "3% left · resets 14:00" — the one-line form
        public string Text { get; init; }
        /// Longer companion line for tooltips.
        public string? Detail { get; init; }
        /// Zero, one or two meters. Empty means this provider publishes no
        /// ceiling and `Text` is the whole truth it has.
        public IReadOnlyList<UsageWindow> Windows { get; init; }
        /// Something true that isn't a window — a credit balance. Kept apart from
        /// `Text` so a surface that draws meters can place it without having to
        /// take a sentence back apart.
        public string? Note { get; init; }

        public Reading(string provider, string text, string? detail = null,
                       IReadOnlyList<UsageWindow>? windows = null, string? note = null)
        {
            Provider = provider;
            Text = text;
            Detail = detail;
            Windows = windows ?? Array.Empty<UsageWindow>();
            Note = note;
        }

        public bool Equals(Reading? other) =>
            other is not null && Provider == other.Provider && Text == other.Text && Detail == other.Detail
            && Note == other.Note && Windows.SequenceEqual(other.Windows);

        public override int GetHashCode() => HashCode.Combine(Provider, Text, Detail, Note, Windows.Count);
    }

    private readonly object stateLock = new();
    private IReadOnlyList<Reading> readings = Array.Empty<Reading>();

    public IReadOnlyList<Reading> Readings
    {
        get { lock (stateLock) return readings; }
    }

    /// Raised (through `post`) whenever a refresh changed what should be shown.
    public event Action? Changed;

    private readonly Action<Action> post;
    private readonly string? home;
    private Timer? timer;
    /// The serial queue: one refresh at a time, in order.
    private readonly SemaphoreSlim queue = new(1, 1);

    /// `post` runs the change notification where observers want it (the app's
    /// dispatcher); by default it runs on the refreshing thread. `home` is the account
    /// home the Claude transcripts are found under (the real one when null).
    public UsageCenter(Action<Action>? post = null, string? home = null)
    {
        this.post = post ?? (a => a());
        this.home = home;
    }

    /// How old a data point may be and still speak for the present. Codex only
    /// writes while a session runs; beyond this the window has long rolled over.
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(24);

    public void Start()
    {
        Refresh();
        // A minute, like the Swift timer (whose 10 s tolerance has no equivalent here
        // and needs none).
        timer?.Dispose();
        timer = new Timer(_ => Refresh(), null, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(60));
    }

    public void Stop()
    {
        timer?.Dispose();
        timer = null;
    }

    public void Dispose()
    {
        Stop();
        queue.Dispose();
    }

    /// Parsed token entries per transcript, plus how far into the file they
    /// account for. Transcripts are append-only, so a tick reads only the bytes
    /// added since the last one — a tail cut would miss the start of a long
    /// block (one machine keeps 120 MB of transcripts inside the window, one
    /// of them 23 MB), and re-reading all of it every minute is not an option
    /// either. Only the serial queue touches this.
    private Dictionary<string, (long Offset, List<(DateTimeOffset At, long Tokens)> Entries)> transcriptCache =
        new(StringComparer.Ordinal);

    /// Queues a refresh. Returns the task so a caller (a test) can wait for it.
    public Task Refresh() => Task.Run(async () =>
    {
        await queue.WaitAsync().ConfigureAwait(false);
        try { RefreshNow(); }
        catch (Exception) { /* A refresh that fails leaves the last readings standing. */ }
        finally { queue.Release(); }
    });

    private void RefreshNow()
    {
        var fresh = new List<Reading>();
        if (CodexReading() is { } codex) fresh.Add(codex);
        if (ClaudeReading() is { } claude) fresh.Add(claude);
        if (CopilotReading() is { } copilot) fresh.Add(copilot);
        // Off by default and rate-limited from the inside; when it lands it
        // asks for another pass rather than editing anything from under us.
        _ = ClaudeQuota.Shared.RefreshIfDue(changed: () => _ = Refresh());
        _ = ClaudeWebQuota.Shared.RefreshIfDue(changed: () => _ = Refresh());
        UsagePace.Shared.Record(fresh);
        post(() =>
        {
            bool changed;
            lock (stateLock)
            {
                changed = !fresh.Select(Signature).SequenceEqual(readings.Select(Signature));
                readings = fresh;
            }
            if (changed) Changed?.Invoke();
        });
    }

    // MARK: - Codex (exact percentages from rollout files)

    /// Newest `%CODEX_HOME%\sessions\YYYY\MM\DD\rollout-*.jsonl`. Directory and file
    /// names are zero-padded timestamps, so the maximum name at each level is the
    /// newest — no tree walk.
    public static string? NewestRollout(string? codexHome = null)
    {
        var dir = Path.Combine(codexHome ?? WeightReader.CodexHome(), "sessions");
        try
        {
            for (var i = 0; i < 3; i++) // year / month / day
            {
                if (!Directory.Exists(dir)) return null;
                var newest = Directory.GetFileSystemEntries(dir).Select(Path.GetFileName).OfType<string>()
                    .Where(n => !n.StartsWith('.')).OrderBy(n => n, StringComparer.Ordinal).LastOrDefault();
                if (newest is null) return null;
                dir = Path.Combine(dir, newest);
            }
            if (!Directory.Exists(dir)) return null;
            // Within the day, pick by mtime rather than name: a RESUMED session
            // appends fresh data to an old-named file.
            return Directory.GetFiles(dir)
                .Where(f => Path.GetFileName(f).StartsWith("rollout-", StringComparison.Ordinal)
                            && Path.GetExtension(f) == ".jsonl")
                .OrderBy(f => File.GetLastWriteTimeUtc(f))
                .LastOrDefault();
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static Reading? CodexReading()
    {
        if (NewestRollout() is not { } file || Tail(file, 64 * 1024) is not { } tail
            || CodexUsageOf(tail) is not { } usage) return null;
        return ReadingOf("Codex", usage.Windows, note: usage.CreditsNote);
    }

    public sealed record CodexUsage
    {
        public List<UsageWindow> Windows { get; init; } = new();
        /// Only for an account that actually has credits — for that account the
        /// balance *is* "what is left", and for every other one it is a zero that
        /// would read as bad news.
        public string? CreditsNote { get; set; }

        public bool Equals(CodexUsage? other) =>
            other is not null && CreditsNote == other.CreditsNote && Windows.SequenceEqual(other.Windows);

        public override int GetHashCode() => HashCode.Combine(CreditsNote, Windows.Count);
    }

    /// What a rollout's tail says about the account, as a pure function.
    ///
    /// A rollout carries **more than one bucket**: the account-wide `codex` one
    /// with the 5-hour and weekly windows, and a `premium` one that is mostly
    /// nulls but holds the credit balance. Which lands *last* is arbitrary — on
    /// the machine this was written the final `token_count` line was `premium`,
    /// with both windows null. Taking the newest matching line was enough when
    /// there was one bucket; with two it is how a 97 % window can read as nothing
    /// at all. So walk back once, keep the newest entry per `limit_id`, merge.
    public static CodexUsage? CodexUsageOf(string tail, DateTimeOffset? now = null, TimeSpan? maxAge = null)
    {
        var at0 = now ?? DateTimeOffset.UtcNow;
        var age = maxAge ?? MaxAge;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var outp = new CodexUsage();
        var found = false;
        var lines = tail.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        for (var i = lines.Length - 1; i >= 0; i--)
        {
            var line = lines[i];
            if (!line.Contains("\"token_count\"", StringComparison.Ordinal)
                || !line.Contains("\"rate_limits\"", StringComparison.Ordinal)) continue;
            using var doc = JsonRead.Parse(Encoding.UTF8.GetBytes(line));
            if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object) continue;
            var o = doc.RootElement;
            if (JsonRead.Get(o, "payload") is not { ValueKind: JsonValueKind.Object } payload) continue;
            if (JsonRead.AsString(JsonRead.Get(payload, "type")) != "token_count") continue;
            if (JsonRead.Get(payload, "rate_limits") is not { ValueKind: JsonValueKind.Object } limits) continue;
            // Stale is worse than absent — a March window shown in August. Lines
            // run newest-first here, so the first old one ends the walk.
            if (JsonRead.AsString(JsonRead.Get(o, "timestamp")) is { } stamp
                && WeightReader.ParseISO(stamp) is { } at && at0 - at >= age) break;
            // Model-specific buckets ("codex_<model>") answer a different
            // question; a missing id predates the field and is the account one.
            var id = JsonRead.AsString(JsonRead.Get(limits, "limit_id")) ?? "codex";
            if (!seen.Add(id)) continue;
            found = true;
            if (id == "codex")
            {
                if (CodexWindow(JsonRead.Get(limits, "primary"), "5h") is { } w1) outp.Windows.Add(w1);
                if (CodexWindow(JsonRead.Get(limits, "secondary"), "weekly") is { } w2) outp.Windows.Add(w2);
            }
            if (JsonRead.Get(limits, "credits") is { ValueKind: JsonValueKind.Object } credits
                && JsonRead.AsBool(JsonRead.Get(credits, "has_credits")) == true
                && JsonRead.AsString(JsonRead.Get(credits, "balance")) is { Length: > 0 } balance)
            {
                outp.CreditsNote = balance + " credits left";
            }
        }
        if (!found || (outp.Windows.Count == 0 && outp.CreditsNote is null)) return null;
        return outp;
    }

    private static UsageWindow? CodexWindow(JsonElement? any, string fallback)
    {
        // A window the account doesn't have comes back as null, and that is an
        // answer: no window, no meter, never a confident zero.
        if (any is not { ValueKind: JsonValueKind.Object } o) return null;
        if (JsonRead.AsNSNumber(JsonRead.Get(o, "used_percent")) is not { } percent || !double.IsFinite(percent)) return null;
        var resets = JsonRead.AsNSNumber(JsonRead.Get(o, "resets_at")) is { } r ? ResetTime(r) : null;
        return new UsageWindow(WindowName(o, fallback), Math.Min(Math.Max(percent, 0), 100), resets);
    }

    /// A reset time out of somebody else's file, or null when the number is not one.
    ///
    /// `1e19` is an ordinary JSON number — finite, parseable, and past `long.MaxValue`,
    /// so a conversion on it is not a wrong answer but an overflow. This is the one
    /// number in a rollout that travels from the file into a time and back out through
    /// an integer in the redraw signature, which runs on every refresh, so on macOS a
    /// single silly timestamp took the whole app down rather than the one row.
    /// The ceiling is the year 2100: a window that resets after that is not a
    /// window resetting, and no reset time is the honest reading of it.
    public static DateTimeOffset? ResetTime(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0 || seconds >= 4_102_444_800) return null;
        return DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(seconds * 1000));
    }

    private static string WindowName(JsonElement window, string fallback)
    {
        if (JsonRead.AsInt(JsonRead.Get(window, "window_minutes")) is not { } m) return fallback;
        if (m == 10080) return "weekly";
        if (m % 60 == 0) return (m / 60).ToString(CultureInfo.InvariantCulture) + "h";
        return m.ToString(CultureInfo.InvariantCulture) + "m";
    }

    // MARK: - Copilot (what it charged itself, in its own unit)

    /// Copilot keeps an exact ledger of its own spend, priced in its own AIU, and
    /// no entitlement at all — the ceiling lives on github.com, not on this
    /// machine. So this reading carries **no meter**: a number sitting plainly
    /// beside two bars reads, correctly, as "this one has no known limit", where
    /// a bar drawn against a ceiling nobody stated would be a picture of a number
    /// that does not exist.
    private static Reading? CopilotReading()
    {
        if (WeightReader.CopilotSpendOn() is not { } spend || spend.Events <= 0) return null;
        return new Reading("Copilot", Aiu(spend.NanoAIU) + " AIU today",
                           Compact(spend.Tokens) + " tokens across "
                           + spend.Events.ToString(CultureInfo.InvariantCulture) + " requests");
    }

    /// Nano-AIU as the unit people are billed in. Two decimals under 1, because a
    /// morning of small edits is 0.03 and "0" would be a lie by rounding.
    public static string Aiu(long nano)
    {
        var v = nano / 1e9;
        if (v >= 10) return v.ToString("F0", CultureInfo.InvariantCulture);
        if (v >= 1) return v.ToString("F1", CultureInfo.InvariantCulture);
        return v.ToString("F2", CultureInfo.InvariantCulture);
    }

    // MARK: - Shaping a reading

    /// The one-line form, for the island footer and any surface too narrow for
    /// meters. The short window leads, because it is the one about to run out —
    /// **unless it has just rolled over**, in which case it has nothing to say and
    /// the weekly one leads instead. "Codex window reset" on its own is a whole
    /// line spent on the absence of news while "74 % of the week left" sits in a
    /// tooltip nobody opens. (`reading(provider:windows:…)` on macOS.)
    public static Reading? ReadingOf(string provider, IReadOnlyList<UsageWindow> windows,
                                     DateTimeOffset? now = null, string? note = null,
                                     string? account = null, string? source = null,
                                     TimeZoneInfo? zone = null)
    {
        var t = now ?? DateTimeOffset.UtcNow;
        var lead = windows.FirstOrDefault(w => !w.Expired(t)) ?? windows.FirstOrDefault();
        var parts = new List<string>();
        if (lead is not null) parts.Add(Short(lead, t, zone));
        if (note is not null) parts.Add(note);
        if (parts.Count == 0) return null;
        var extras = windows.Where(w => w.Name != lead?.Name)
            .Select(w => w.Name + ": " + Short(w, t, zone)).ToList();
        if (account is not null) extras.Add("account: " + account);
        // Where the number came from, when that is worth knowing.
        if (source is not null) extras.Add(source);
        return new Reading(provider, string.Join(" · ", parts),
                           extras.Count == 0 ? null : string.Join("\n", extras),
                           windows, note);
    }

    /// What is left, and when it starts over.
    public static string Short(UsageWindow w, DateTimeOffset? now = null, TimeZoneInfo? zone = null)
    {
        var t = now ?? DateTimeOffset.UtcNow;
        if (w.Expired(t)) return "window reset";
        var outp = ((long)Math.Round(w.RemainingPercent, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture) + "% left";
        if (w.ResetsAt is { } r) outp += " · resets " + When(r, t, zone);
        return outp;
    }

    /// A clock for something happening today, a weekday for anything further out
    /// — "resets 14:31" and "resets Thu" are both answers; "resets 14:31" for next
    /// Thursday is not.
    public static string When(DateTimeOffset d, DateTimeOffset? now = null, TimeZoneInfo? zone = null)
    {
        var t = now ?? DateTimeOffset.UtcNow;
        if (d - t < TimeSpan.FromHours(18)) return Clock(d, zone);
        // A weekday is a word, and every other word in this app is English — a
        // Czech "po" sitting inside an English sentence reads as a truncation.
        // Clock times stay with the system, because those are numbers.
        var local = TimeZoneInfo.ConvertTime(d, zone ?? TimeZoneInfo.Local);
        return local.ToString("ddd", CultureInfo.GetCultureInfo("en-US"));
    }

    // MARK: - Which of them the island's one line is for

    /// The usage provider an agent's sessions spend from. Several ids can share
    /// one — Claude Code and Cowork are the same account and the same window —
    /// and most agents have no provider here at all, which is its own answer.
    ///
    /// Exact ids, not prefixes: any tool may write a row under an id it picks, and
    /// a `codex-fork` claiming Codex's quota would put somebody else's spending on
    /// your meter. Cowork's rows already say `claude`; `cowork` stays for a writer
    /// that names it.
    public static string? Provider(string forAgent) => forAgent switch
    {
        "claude" or "cowork" => "Claude",
        "codex" => "Codex",
        "copilot" => "Copilot",
        _ => null,
    };

    /// At or past this, a window stays on the island whatever else is happening.
    /// The same number the meter turns amber at: running low is the one quota
    /// fact worth showing unasked, and it should look and behave like one thing.
    public const double LowWaterMark = 80;

    /// What the island's single line shows, given what is running.
    ///
    /// The line is a status surface, not a dashboard. Codex's window is no less
    /// true while Codex is asleep, but it is not *news* — and the line is one
    /// line, shared with the ⋯ button. So: the providers you are actually
    /// running, in the order they are running, and the rest one click away in
    /// the menu, which is where the full block has always lived.
    ///
    /// Two things keep that from lying:
    ///
    /// - A provider at `LowWaterMark` or more stays whether or not it is
    ///   running. The moment worth hearing about is the one where you are about
    ///   to start something you have no room for.
    /// - When nothing is running, the last thing that did stays. Otherwise the
    ///   line blinks out the instant a session ends and back in when the next
    ///   begins, and a status surface that flickers is worse than a busy one.
    public static IReadOnlyList<Reading> Relevant(IReadOnlyList<Reading> readings, IReadOnlySet<string> active,
                                                  string? lastUsed = null)
    {
        // A stable sort: running first, the rest of the order left alone.
        var ordered = readings.Select((r, i) => (r, i))
            .OrderBy(x => active.Contains(x.r.Provider) ? 0 : 1).ThenBy(x => x.i)
            .Select(x => x.r).ToList();
        var keep = ordered.Where(r => active.Contains(r.Provider)
                                      || r.Windows.Any(w => !w.Expired() && w.UsedPercent >= LowWaterMark)).ToList();
        if (keep.Count > 0) return keep;
        if (lastUsed is not null && readings.FirstOrDefault(r => r.Provider == lastUsed) is { } last) return new[] { last };
        return readings.Take(1).ToList();
    }

    /// Everything a redraw would depend on. `Text` alone missed a meter moving
    /// while its sentence stayed the same.
    public static string Signature(Reading r) =>
        r.Provider + "|" + r.Text + "|" + string.Join(",", r.Windows.Select(w =>
            w.Name + ":" + ((long)Math.Round(w.UsedPercent, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture)
            + ":" + (w.ResetsAt?.ToUnixTimeSeconds() ?? 0).ToString(CultureInfo.InvariantCulture)));

    // MARK: - Claude (tokens in the current 5h block, from local transcripts)

    /// Claude Code doesn't write its quota percentages anywhere local, so this is
    /// the honest half-measure: sum the tokens its transcripts record for the
    /// current 5-hour block (anchored, like the provider's own windows, at the
    /// full hour of the first activity after a ≥5h gap) and say when it rolls
    /// over. Token counts are real; the ceiling is the provider's secret, and
    /// the "~" owns the two approximations left in here (the scan window and
    /// the per-file tail).
    private static readonly TimeSpan BlockLength = TimeSpan.FromHours(5);
    /// How far back to look for the block chain. Bounded on purpose — a fully
    /// exact anchor needs unbounded history — but wide enough to find the real
    /// gap that started today's chain, even after a long unbroken session.
    /// Same 24h stance as the Codex staleness guard.
    private static readonly TimeSpan ScanWindow = MaxAge;

    /// The Claude reading, from the best door that answers. `live` is overridable so
    /// the order of the doors is testable without a running mod; the refresh passes
    /// `ClaudeLiveQuota.Shared.Latest()`.
    public Reading? ClaudeReading() => ClaudeReading(ClaudeLiveQuota.Shared.Latest());

    public Reading? ClaudeReading(ClaudeQuota.Snapshot? live)
    {
        // The real windows when the switch is on and the answer arrived; the
        // local half-measure otherwise. Never both — two Claude rows saying
        // different things is worse than either of them alone.
        // First Claude Code's own figures, through the AgentBar mod: no network,
        // no credential, and as fresh as its last request.
        if (live is not null)
            return ReadingOf("Claude", live.Windows, source: ClaudeLiveQuota.SourceLine);
        // Two doors to the same numbers: the login you signed into here, and
        // Claude Code's own stored token. Either is a real answer; whichever
        // answered is the one shown, and never both.
        if ((ClaudeWebQuota.Shared.Latest() ?? ClaudeQuota.Shared.Latest()) is { } snap)
            return ReadingOf("Claude", snap.Windows, account: snap.Account);

        // Split-config layouts (.claude-work and friends) coexist with the
        // default; whichever exist contribute. Merged into one line — this is
        // "what this machine spent", not per-account bookkeeping. Discovery,
        // resolution and deduping live in WeightReader.ClaudeRoots, so the live
        // quota and the per-session weight read the same set of transcripts.
        var roots = WeightReader.ClaudeRoots(home);
        if (roots.Count == 0) return null;

        // Only files touched inside the scan window can contribute; everything
        // older is settled history.
        var nowT = DateTimeOffset.UtcNow;
        var horizon = nowT - ScanWindow;
        var files = new List<(string Path, long Size)>();
        var seenFiles = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var root in roots)
        {
            string[] dirs;
            try { dirs = Directory.GetDirectories(root); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            foreach (var dir in dirs)
            {
                if (Path.GetFileName(dir).StartsWith('.')) continue;   // skipsHiddenFiles
                string[] items;
                try { items = Directory.GetFiles(dir, "*.jsonl"); }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
                foreach (var f in items)
                {
                    if (Path.GetFileName(f).StartsWith('.') || Path.GetExtension(f) != ".jsonl") continue;
                    FileInfo info;
                    try { info = new FileInfo(f); if (!info.Exists) continue; }
                    catch (IOException) { continue; }
                    catch (UnauthorizedAccessException) { continue; }
                    if (new DateTimeOffset(info.LastWriteTimeUtc) <= horizon) continue;
                    // Belt and braces: a link deeper than the root would otherwise
                    // reintroduce the double count.
                    var resolved = Collisions.Canonical(f);
                    if (!seenFiles.Add(resolved)) continue;
                    long size;
                    try { size = new FileInfo(resolved).Length; }
                    catch (IOException) { size = info.Length; }
                    catch (UnauthorizedAccessException) { size = info.Length; }
                    files.Add((resolved, size));
                }
            }
        }
        if (files.Count == 0) return null;

        // Read only what was appended since last time. A file that shrank was
        // replaced, so it starts over. Files that fell out of the window take
        // their cache with them.
        var entries = new List<(DateTimeOffset At, long Tokens)>();
        var nextCache = new Dictionary<string, (long Offset, List<(DateTimeOffset At, long Tokens)> Entries)>(StringComparer.Ordinal);
        foreach (var (path, size) in files)
        {
            var known = transcriptCache.TryGetValue(path, out var k) ? k : (Offset: 0L, Entries: new List<(DateTimeOffset, long)>());
            if (known.Offset > size) known = (0L, new List<(DateTimeOffset, long)>());
            if (known.Offset < size)
            {
                var (fresh, consumed) = TokenEntries(path, known.Offset);
                known.Entries.AddRange(fresh);
                known.Offset += consumed;
            }
            // Old entries can never re-enter the window; drop them so a
            // long-lived process doesn't accumulate a day's worth forever.
            known.Entries.RemoveAll(e => e.Item1 <= horizon);
            nextCache[path] = known;
            entries.AddRange(known.Entries);
        }
        transcriptCache = nextCache;

        // One assistant message spans several transcript lines (one per content
        // block), each repeating the same usage object — the per-file parse
        // already deduped by message id; the horizon cut happens here so a
        // cached file stays valid as the window slides.
        var usageByStamp = entries.Where(e => e.At > horizon).ToList();
        if (usageByStamp.Count == 0) return null;
        var stamps = usageByStamp.Select(e => e.At).ToList();
        var anchor = FloorToHour(stamps.Min());
        // Walk the block chain forward: each block is 5h from the top of the
        // hour of its first message; the current block is the one reaching now.
        while (anchor + BlockLength < DateTimeOffset.UtcNow)
        {
            var nextStart = anchor + BlockLength;
            var later = stamps.Where(s => s >= nextStart).ToList();
            if (later.Count == 0) return null;
            anchor = FloorToHour(later.Min());
        }
        var total = usageByStamp.Where(e => e.At >= anchor).Sum(e => e.Tokens);
        if (total <= 0) return null;
        var resets = anchor + BlockLength;
        // The switch is on and there is still no percentage: say why, once, in
        // the menu block where the meter would have been — and on the island too,
        // where a missing bar with no explanation was read as a broken app. It
        // stays out of `Text` so the two surfaces can each decide:
        // `UsageMeterRows.CompactRows` appends it, and the island's line truncates
        // it when there is no room.
        var why = ClaudeQuota.Enabled
            ? ClaudeQuota.ShortReason(ClaudeWeb.Connected ? ClaudeWebQuota.Shared.Status : ClaudeQuota.Shared.CurrentStatus)
            : null;
        return new Reading("Claude",
                           "~" + Compact(total) + " tok this 5h block · resets " + Clock(resets),
                           why is null ? null : "Percentages: " + why + ".",
                           note: why);
    }

    /// (timestamp, tokens) for the assistant messages in the bytes a transcript
    /// gained since `offset`, plus how many bytes were actually consumed —
    /// always up to a line boundary, so the next read resumes cleanly even if
    /// this one caught a half-written final line.
    ///
    /// A single message spans several transcript lines (one per content block),
    /// each repeating the same usage object, so message ids are deduped or the
    /// totals come out several times too high. The dedupe is per read; a
    /// message's blocks are written together, so a boundary can't split them in
    /// practice, and one duplicate would be a rounding error in a "~" figure.
    internal static (List<(DateTimeOffset At, long Tokens)> Entries, long Consumed) TokenEntries(string file, long offset)
    {
        byte[] data;
        try
        {
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            fs.Seek(offset, SeekOrigin.Begin);
            using var ms = new MemoryStream();
            fs.CopyTo(ms);
            data = ms.ToArray();
        }
        catch (IOException) { return (new(), 0); }
        catch (UnauthorizedAccessException) { return (new(), 0); }
        if (data.Length == 0) return (new(), 0);
        // Everything after the last newline is a line still being written.
        var lastBreak = Array.LastIndexOf(data, (byte)'\n');
        if (lastBreak < 0) return (new(), 0);
        var consumed = lastBreak + 1;

        var outp = new List<(DateTimeOffset, long)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        // Lossy decode: a transcript can carry anything, and one bad byte must
        // not cost the whole read.
        var text = Encoding.UTF8.GetString(data, 0, consumed);
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!line.Contains("\"usage\"", StringComparison.Ordinal)
                || !line.Contains("\"assistant\"", StringComparison.Ordinal)) continue;
            using var doc = JsonRead.Parse(Encoding.UTF8.GetBytes(line));
            if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object) continue;
            // One decode of `message.usage`, shared with the per-session reader.
            // Two copies of these field names drift the moment a provider adds
            // a fifth category.
            if (WeightReader.Usage(doc.RootElement) is not { } parsed || parsed.At is not { } t) continue;
            if (parsed.Id is { } id && !seen.Add(id)) continue;
            outp.Add((t, parsed.Weight.Total));
        }
        return (outp, consumed);
    }

    // MARK: - Small helpers

    /// The last `bytes` of a file another process may be appending to.
    private static string? Tail(string file, int bytes)
    {
        try
        {
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var size = fs.Length;
            var offset = size > bytes ? size - bytes : 0;
            fs.Seek(offset, SeekOrigin.Begin);
            using var ms = new MemoryStream();
            fs.CopyTo(ms);
            // Lossy on purpose: a byte-offset cut can land mid-UTF-8-sequence, and a
            // strict decode would then drop the whole file over one torn character.
            return Encoding.UTF8.GetString(ms.ToArray());
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static DateTimeOffset FloorToHour(DateTimeOffset d) =>
        DateTimeOffset.FromUnixTimeSeconds((long)Math.Floor(d.ToUnixTimeSeconds() / 3600.0) * 3600);

    /// The system's short time format, in local time: a clock time is a number, and
    /// numbers stay with the system.
    public static string Clock(DateTimeOffset d, TimeZoneInfo? zone = null) =>
        TimeZoneInfo.ConvertTime(d, zone ?? TimeZoneInfo.Local).ToString("t", CultureInfo.CurrentCulture);
}
