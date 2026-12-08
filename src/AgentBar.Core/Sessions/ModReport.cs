using System.Text.Json;
using AgentBar.Core.Json;
using AgentBar.Core.Text;

namespace AgentBar.Core.Sessions;

/// One `mods.d/<session_id>.json`, as the AgentBar Claude Code mod writes it
/// (`docs/protocol.md`, "mods.d"): what Claude Code measures about a session — its
/// context, the account's rate limits — and the calls it decided without asking anybody.
///
/// Pure: bytes in, a value or null out. Everything a stranger could put in the file is
/// checked here, where it enters, the way `Session.PlausibleTime` checks a row's times.
/// The mod is ours, but the folder is anybody's, and this is the one file in the
/// protocol that is rewritten in place — a reader can catch it half-written. A file that
/// does not parse, or says something that is not a sidecar, is null; what to do about
/// that (keep the last good one) is the caller's business.
public sealed record ModReport
{
    public sealed record ContextInfo
    {
        /// 0…100, rounded. Null when Claude Code did not say — never zero for "unknown".
        public int? Percent { get; init; }
        public int? Tokens { get; init; }
        public int? Window { get; init; }
    }

    public sealed record RateLimit
    {
        /// Claude Code's own name: `five_hour`, `seven_day`, …
        public required string Kind { get; init; }
        /// Not clamped to 100: an exceeded spend limit is reported past it, and that is
        /// the reading. Clamped to what a meter can draw where it is drawn.
        public required double PercentUsed { get; init; }
        public DateTimeOffset? ResetsAt { get; init; }
    }

    /// One verdict Claude Code reached without a prompt.
    public sealed record Decision
    {
        public required string Id { get; init; }
        public required double Ts { get; init; }
        public required string Tool { get; init; }
        public string Command { get; init; } = "";
        public string FilePath { get; init; } = "";
        public string Url { get; init; } = "";
        public string Description { get; init; } = "";
        /// allow | deny — nothing else is a verdict here.
        public required string Verdict { get; init; }
        /// rule | mode | hook | auto — who decided, as far as can be told.
        public required string By { get; init; }
        /// The settings rule, when `By` is "rule". Empty otherwise.
        public string Rule { get; init; } = "";
        public string Reason { get; init; } = "";
    }

    /// One subagent at work: its kind, its task in the Agent call's own few words, its
    /// model, and since when.
    public sealed record Subagent
    {
        public required string Type { get; init; }
        public string What { get; init; } = "";
        public string Model { get; init; } = "";
        public bool Background { get; init; }
        public double Since { get; init; }
    }

    /// A call held before it runs — a mod waiting on the person in its own pane.
    public sealed record HeldCall
    {
        public required string Tool { get; init; }
        public string Command { get; init; } = "";
        public string FilePath { get; init; } = "";
        public required double Since { get; init; }
    }

    public required string SessionId { get; init; }
    public required double Ts { get; init; }
    public string Cwd { get; init; } = "";
    public string Mod { get; init; } = "";
    public bool Ended { get; init; }
    public ContextInfo? Context { get; init; }
    public IReadOnlyList<RateLimit> RateLimits { get; init; } = Array.Empty<RateLimit>();
    public int Subagents { get; init; }
    /// The subagents behind `Subagents`, oldest first (since 1.60.0).
    public IReadOnlyList<Subagent> Agents { get; init; } = Array.Empty<Subagent>();
    /// Subagent turns that ended in an error or were aborted.
    public int FailedAgents { get; init; }
    /// What the session has cost so far, as Claude Code prices it.
    public double? CostUsd { get; init; }
    public IReadOnlyList<Decision> Decisions { get; init; } = Array.Empty<Decision>();
    public HeldCall? Held { get; init; }

    // MARK: - Caps

    /// The protocol's own ceilings, applied again on the way in: the mod caps input
    /// fields at 2 KB and keeps 200 decisions; a file claiming more was not written by
    /// it, and is cut rather than believed.
    public const int MaxField = 2_048;
    public const int MaxReason = 300;
    public const int MaxRule = 256;
    public const int MaxDecisions = 200;
    public const int MaxRateLimits = 8;
    /// A sidecar of 200 capped decisions stays well under this. Anything larger is not
    /// one, and is not read into memory to find out.
    public const int MaxBytes = 4 * 1_024 * 1_024;

    public static readonly IReadOnlySet<string> Verdicts = new HashSet<string> { "allow", "deny" };
    public static readonly IReadOnlySet<string> Deciders = new HashSet<string> { "rule", "mode", "hook", "auto" };

    // MARK: - Decoding

    /// The report in `data`, for the session the file is named after. Null for a torn
    /// write, a version this reader does not know, or a file that names a different
    /// session than the one it is filed under.
    public static ModReport? Decode(ReadOnlyMemory<byte> data, string sessionId)
    {
        if (data.IsEmpty || data.Length > MaxBytes) return null;
        using var doc = JsonRead.Parse(data);
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object) return null;
        var o = doc.RootElement;
        if (Int(JsonRead.Get(o, "v")) != 1) return null;
        // The file is joined to its session by name. One that says it belongs to
        // another session is a copy, or a mistake, and either way not this one's.
        if (JsonRead.Get(o, "session_id") is { } named)
        {
            if (named.ValueKind != JsonValueKind.String || named.GetString() != sessionId) return null;
        }
        if (JsonRead.Get(o, "agent") is { } agent && JsonRead.AsString(agent) != "claude") return null;
        var ts = Session.PlausibleTime(JsonRead.Get(o, "ts"));
        if (ts <= 0) return null;

        double? cost = Number(JsonRead.Get(o, "cost_usd")) is { } c && c >= 0 && c < 1e6 ? c : null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        // The newest end of the ring: a file listing more than the mod keeps loses the
        // oldest, the way the mod's own ring would have.
        var decisions = JsonRead.Suffix(JsonRead.Array(JsonRead.Get(o, "decisions")), MaxDecisions)
            .Select(d => DecodeDecision(d, ts)).OfType<Decision>()
            .Where(d => seen.Add(d.Id)).ToList();

        return new ModReport
        {
            SessionId = sessionId,
            Ts = ts,
            Cwd = Text(JsonRead.Get(o, "cwd"), 4_096),
            Mod = Text(JsonRead.Get(o, "mod"), 32),
            Ended = JsonRead.IsTrue(JsonRead.Get(o, "ended")),
            Context = DecodeContext(JsonRead.Get(o, "context")),
            RateLimits = JsonRead.Array(JsonRead.Get(o, "rate_limits")).Take(MaxRateLimits)
                .Select(DecodeRateLimit).OfType<RateLimit>().ToList(),
            Subagents = Int(JsonRead.Get(o, "subagents")) is { } s ? (int)Math.Min(Math.Max(s, 0), 999) : 0,
            Agents = JsonRead.Array(JsonRead.Get(o, "agents")).Take(8).Select(DecodeSubagent).OfType<Subagent>().ToList(),
            FailedAgents = Int(JsonRead.Get(o, "failed_agents")) is { } f ? (int)Math.Min(Math.Max(f, 0), 999) : 0,
            CostUsd = cost,
            Held = DecodeHeld(JsonRead.Get(o, "held")),
            Decisions = decisions,
        };
    }

    private static Subagent? DecodeSubagent(JsonElement o)
    {
        if (o.ValueKind != JsonValueKind.Object) return null;
        var type = Text(JsonRead.Get(o, "type"), 40);
        if (type.Length == 0) return null;
        return new Subagent
        {
            Type = type,
            What = Text(JsonRead.Get(o, "what"), 60),
            Model = Text(JsonRead.Get(o, "model"), 40),
            Background = JsonRead.IsTrue(JsonRead.Get(o, "background")),
            Since = Session.PlausibleTime(JsonRead.Get(o, "since")),
        };
    }

    private static ContextInfo? DecodeContext(JsonElement? any)
    {
        if (any is not { ValueKind: JsonValueKind.Object } o) return null;
        int? percent = null, tokens = null, window = null;
        if (Number(JsonRead.Get(o, "percent")) is { } p)
            percent = (int)Math.Round(Math.Min(Math.Max(p, 0), 100), MidpointRounding.AwayFromZero);
        // Tokens and windows are counts. Past a billion they are not tokens.
        if (Number(JsonRead.Get(o, "tokens")) is { } t && t >= 0 && t < 1e9) tokens = (int)t;
        if (Number(JsonRead.Get(o, "window")) is { } w && w > 0 && w < 1e9) window = (int)w;
        return percent is null && tokens is null && window is null
            ? null : new ContextInfo { Percent = percent, Tokens = tokens, Window = window };
    }

    private static HeldCall? DecodeHeld(JsonElement? any)
    {
        if (any is not { ValueKind: JsonValueKind.Object } o) return null;
        var tool = JsonRead.AsString(JsonRead.Get(o, "tool"));
        if (string.IsNullOrEmpty(tool)) return null;
        var since = Session.PlausibleTime(JsonRead.Get(o, "since"));
        if (since <= 0) return null;
        var input = JsonRead.Get(o, "input") is { ValueKind: JsonValueKind.Object } i ? i : (JsonElement?)null;
        return new HeldCall
        {
            Tool = OneLine(tool, 128),
            Command = OneLine(Text(input is { } a ? JsonRead.Get(a, "command") : null, MaxField), MaxField),
            FilePath = OneLine(Text(input is { } b ? JsonRead.Get(b, "file_path") : null, MaxField), MaxField),
            Since = since,
        };
    }

    private static RateLimit? DecodeRateLimit(JsonElement o)
    {
        if (o.ValueKind != JsonValueKind.Object) return null;
        var kind = JsonRead.AsString(JsonRead.Get(o, "kind"));
        if (string.IsNullOrEmpty(kind) || Chars.Count(kind) > 32) return null;
        if (!kind.EnumerateRunes().All(r => System.Text.Rune.IsLetterOrDigit(r) || r.Value == '_')) return null;
        if (Number(JsonRead.Get(o, "percent_used")) is not { } used || used < 0 || used > 10_000) return null;
        return new RateLimit { Kind = kind, PercentUsed = used, ResetsAt = ResetTime(JsonRead.Get(o, "resets_at")) };
    }

    private static Decision? DecodeDecision(JsonElement o, double fallbackTs)
    {
        if (o.ValueKind != JsonValueKind.Object) return null;
        var id = JsonRead.AsString(JsonRead.Get(o, "id"));
        if (string.IsNullOrEmpty(id) || Chars.Count(id) > 128) return null;
        if (id.EnumerateRunes().Any(r => Chars.IsControl(r) || r.Value == ' ')) return null;
        var tool = JsonRead.AsString(JsonRead.Get(o, "tool"));
        if (string.IsNullOrEmpty(tool) || Chars.Count(tool) > 128) return null;
        var verdict = JsonRead.AsString(JsonRead.Get(o, "verdict"));
        if (verdict is null || !Verdicts.Contains(verdict)) return null;
        var by = JsonRead.AsString(JsonRead.Get(o, "by"));
        if (by is null || !Deciders.Contains(by)) return null;
        var stamp = Session.PlausibleTime(JsonRead.Get(o, "ts"));
        var input = JsonRead.Get(o, "input") is { ValueKind: JsonValueKind.Object } i ? i : (JsonElement?)null;
        JsonElement? In(string k) => input is { } x ? JsonRead.Get(x, k) : null;
        return new Decision
        {
            Id = id,
            Ts = stamp > 0 ? stamp : fallbackTs,
            Tool = OneLine(tool, 128),
            Verdict = verdict,
            By = by,
            Command = Text(In("command"), MaxField),
            FilePath = Text(In("file_path"), MaxField),
            Url = Text(In("url"), MaxField),
            Description = Text(In("description"), MaxField),
            // A rule is named only when a rule decided; anything else carrying one would
            // put a name on a decision it did not make.
            Rule = by == "rule" ? OneLine(Text(JsonRead.Get(o, "rule"), MaxRule), MaxRule) : "",
            Reason = OneLine(Text(JsonRead.Get(o, "reason"), MaxReason), MaxReason),
        };
    }

    // MARK: - Pieces

    /// An integer, and only a number that is one: `true` is not `1` here.
    private static long? Int(JsonElement? any)
    {
        if (Number(any) is not { } n || n != Math.Round(n) || Math.Abs(n) >= 1e15) return null;
        return (long)n;
    }

    private static double? Number(JsonElement? any) => JsonRead.AsNumberNotBool(any);

    private static string Text(JsonElement? any, int cap) =>
        JsonRead.AsString(any) is { } s ? Chars.Cap(s, cap) : "";

    /// First line, control characters dropped, capped. For fields that end up on one
    /// line of a card or a spreadsheet cell.
    public static string OneLine(string s, int cap)
    {
        var end = s.IndexOfAny(new[] { '\n', '\r' });
        var first = end < 0 ? s : s[..end];
        var kept = Chars.TrimSpaces(Chars.DropControls(first));
        return Chars.Cap(kept, cap);
    }

    /// An ISO-8601 string, or Unix seconds; a silly year is no reset time rather than a
    /// trap later (`UsageCenter.resetTime` on macOS).
    private static DateTimeOffset? ResetTime(JsonElement? any)
    {
        if (JsonRead.AsString(any) is { } s)
            return WeightReader.ParseISO(s) is { } d ? ResetTime(d.ToUnixTimeMilliseconds() / 1000.0) : null;
        return Number(any) is { } n ? ResetTime(n) : null;
    }

    /// A reset time from Unix seconds, or null outside (1970, 2100).
    public static DateTimeOffset? ResetTime(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0 || seconds >= 4_102_444_800) return null;
        return DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(seconds * 1000));
    }

    public bool Equals(ModReport? other) =>
        other is not null && SessionId == other.SessionId && Ts == other.Ts && Cwd == other.Cwd && Mod == other.Mod
        && Ended == other.Ended && Equals(Context, other.Context) && RateLimits.SequenceEqual(other.RateLimits)
        && Subagents == other.Subagents && Agents.SequenceEqual(other.Agents) && FailedAgents == other.FailedAgents
        && CostUsd == other.CostUsd && Decisions.SequenceEqual(other.Decisions) && Equals(Held, other.Held);

    public override int GetHashCode() => HashCode.Combine(SessionId, Ts, Decisions.Count);
}
