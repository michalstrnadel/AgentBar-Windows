using System.Text.Json;
using AgentBar.Core.Agents;
using AgentBar.Core.Json;
using AgentBar.Core.Text;

namespace AgentBar.Core.Sessions;

/// One live agent session, decoded from a `.agentbar/state.d/*.json` file written by the
/// hook scripts in `scripts/hooks/`. Immutable: a store that changes a row (a decay, a
/// mod's figures, a collision) makes a copy with `with`.
public sealed record Session
{
    public required string Id { get; init; }
    public required string AgentId { get; init; }
    /// What a writer outside the known agents calls itself (`agent_name`), already
    /// cleaned for display; "" for every agent AgentBar ships with.
    public string AgentName { get; init; } = "";
    public SessionState State { get; init; }
    /// True when `State` was synthesized by a frontend watchdog (Antigravity's 90s quiet
    /// decay, `StalledTurn`), not reported by the agent — celebrations should skip it.
    public bool Decayed { get; init; }
    public string Label { get; init; } = "";
    public string Project { get; init; } = "";
    public string Cwd { get; init; } = "";
    /// "cli", "claude-desktop", "cloud", …
    public string Entrypoint { get; init; } = "";
    /// TERM_PROGRAM of the hosting terminal, for row clicks.
    public string TermProgram { get; init; } = "";
    /// The agent process; used for liveness pruning. 0 = no handle.
    public int Pid { get; init; }
    /// False until the session has real activity.
    public bool Started { get; init; } = true;
    public double Ts { get; init; }
    /// 0 = the writer doesn't carry the field.
    public double StartedAt { get; init; }
    /// Latest user prompt — names the task ("" ok).
    public string Prompt { get; init; } = "";
    /// Model name when the agent reports one ("" ok).
    public string Model { get; init; } = "";
    /// What the agent last said at turn end ("" ok).
    public string Recap { get; init; } = "";
    /// The turn's recent tool steps, oldest → newest.
    public IReadOnlyList<string> Activity { get; init; } = Array.Empty<string>();
    /// Where the session lives when it isn't local ("" ok).
    public string Url { get; init; } = "";

    // What the AgentBar Claude Code mod reports beside the row (`mods.d`), merged in by
    // `SessionStore`. Absent for every other agent, and for Claude Code without the mod:
    // null and 0 there mean "not reported", never "empty".
    public int? ContextPercent { get; init; }
    public int Subagents { get; init; }
    /// The kinds of the subagents working for it, newest last (`subagentRuns`, from the
    /// hook). `Subagents` above is the mod's count when it runs.
    public IReadOnlyList<string> SubagentTypes { get; init; } = Array.Empty<string>();
    /// The agent's own task list, counted; null when it keeps none.
    public TaskProgress? Todo { get; init; }
    /// What the last turn left running in the background; null when nothing.
    public BackgroundWork? Background { get; init; }
    /// What auto mode refused this turn; null when nothing.
    public AutoModeBlock? Blocked { get; init; }
    /// Every refusal the row still carries, across turns, for the decision history
    /// (`refused`; Claude Code only). Nothing on screen reads it.
    public IReadOnlyList<ModReport.Decision> Refused { get; init; } = Array.Empty<ModReport.Decision>();
    /// A failure streak, the last test run's colour, a comeback (`fails`, `tests`,
    /// `comeback`); empty when not written.
    public SessionSignals Signals { get; init; } = SessionSignals.None;
    /// How many subagents are working, by whichever source saw more.
    public int SubagentCount => Math.Max(Subagents, SubagentTypes.Count);
    /// What the mod knows about each of them: kind, task, model, since when.
    public IReadOnlyList<ModReport.Subagent> SubagentDetails { get; init; } = Array.Empty<ModReport.Subagent>();
    public int FailedSubagents { get; init; }
    /// What the session has cost so far (the mod's `cost_usd`); null when unknown.
    public double? CostUsd { get; init; }
    /// The files it edited lately, newest last (`edits`, a ring of 20 the Claude Code
    /// hook keeps; a Codex row's come from its rollout): absolute paths and when. Read by
    /// `Collisions`.
    public IReadOnlyList<WorkSpans.Edit> Edits { get; init; } = Array.Empty<WorkSpans.Edit>();
    /// Another live session is editing the same file, or working in the same git tree
    /// (`Collisions`, set by `SessionStore`). A marker and a line on the row, on both
    /// surfaces, and nothing else.
    public Collisions.Mark? Collision { get; init; }
    public bool ModSeen { get; init; }
    /// The row is waiting because a mod is holding a call, not because Claude Code
    /// asked: there is no request to answer from here, only a pane in the terminal.
    public bool HeldByMod { get; init; }
    /// What a waiting row says it wants. A held call has nothing to approve here — the
    /// person answers the mod's own pane — so it does not say "approval".
    public string PermissionWord => HeldByMod ? "waiting on you" : "needs approval";

    /// The label Claude Code's PreCompact hook writes while the session summarises its
    /// context (`scripts/hooks/claude/update.js`). Not a state of its own: the row stays
    /// `thinking`, and the label carries the detail.
    public const string CompactingLabel = "Compacting…";
    public bool IsCompacting => State.IsWorking() && Label == CompactingLabel;

    /// Sort/priority weight: what the tray should surface first.
    public int Priority => State.Priority();

    /// Who this row belongs to: a known agent, or a generic one named by the row.
    public Agent Agent => Agent.ById(AgentId, AgentName);

    // MARK: - Decoding

    /// The row in `path`, or null when it cannot be read or is not a JSON object.
    public static Session? FromFile(string path)
    {
        using var doc = JsonRead.ParseFile(path);
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object) return null;
        // A string the reader cannot turn into text (half a surrogate pair, `"\ud800"`)
        // throws from inside the reader. Any writer can leave one in a row, and one bad
        // row must not take the store's whole poll down with it: it reads as no row.
        try { return FromJson(Path.GetFileNameWithoutExtension(path), doc.RootElement); }
        catch (InvalidOperationException) { return null; }
        catch (FormatException) { return null; }
        catch (ArgumentException) { return null; }
    }

    /// The row object `o`, filed under `id`.
    public static Session FromJson(string id, JsonElement o)
    {
        var agentId = JsonRead.Str(o, "agent", "claude");
        var ts = PlausibleTime(JsonRead.Get(o, "ts"));
        return new Session
        {
            Id = id,
            AgentId = agentId,
            AgentName = DisplayName(JsonRead.Get(o, "agent_name")),
            State = SessionStateExtensions.Parse(JsonRead.AsString(JsonRead.Get(o, "state"))),
            Label = JsonRead.Str(o, "label"),
            Project = JsonRead.Str(o, "project"),
            Cwd = JsonRead.Str(o, "cwd"),
            Entrypoint = JsonRead.Str(o, "entrypoint"),
            TermProgram = JsonRead.Str(o, "term_program"),
            // Third-party writers reach state.d too (the protocol invites them): an
            // out-of-range or negative pid must degrade to "no liveness handle", never
            // throw — the poisoned file survives on disk, so a crash here is a crash loop
            // that outlives every relaunch.
            Pid = JsonRead.AsInt(JsonRead.Get(o, "pid")) is { } p && p is >= 0 and <= int.MaxValue ? (int)p : 0,
            // Only an explicit `false` hides a row (docs/protocol.md). The NUMBER 0 is not
            // false: the CLI never read it that way.
            Started = JsonRead.Get(o, "started") is not { ValueKind: JsonValueKind.False },
            Ts = ts,
            StartedAt = PlausibleTime(JsonRead.Get(o, "started_at")),
            Prompt = JsonRead.Str(o, "prompt"),
            Model = JsonRead.Str(o, "model"),
            Recap = JsonRead.Str(o, "recap"),
            Activity = (JsonRead.StringArray(JsonRead.Get(o, "activity")) ?? new List<string>())
                .Take(5).Select(a => Chars.Prefix(a, 40)).ToList(),
            Url = JsonRead.Str(o, "url"),
            Todo = TaskProgress.From(JsonRead.Get(o, "todo")),
            Background = BackgroundWork.From(JsonRead.Get(o, "background"), JsonRead.Get(o, "wakeups")),
            Blocked = AutoModeBlock.From(JsonRead.Get(o, "blocked")),
            Signals = SessionSignals.From(o),
            Refused = agentId == "claude"
                ? AutoModeBlock.Refusals(JsonRead.Get(o, "refused"), ts) : Array.Empty<ModReport.Decision>(),
            Edits = ReadEdits(JsonRead.Get(o, "edits")),
            SubagentTypes = JsonRead.Suffix(JsonRead.ObjectArray(JsonRead.Get(o, "subagentRuns")) ?? new List<JsonElement>(), 8)
                .Select(r => JsonRead.AsString(JsonRead.Get(r, "type")))
                .OfType<string>()
                .Select(t => Chars.Prefix(DisplayName(t), 30))
                .Where(t => t.Length > 0).ToList(),
        };
    }

    /// The `edits` ring, read the way everything in `state.d` is: anybody may write it,
    /// so only absolute paths of a sane length with a plausible time, the newest 20.
    public static List<WorkSpans.Edit> ReadEdits(JsonElement? raw)
    {
        if (JsonRead.ObjectArray(raw) is not { } rows) return new();
        var outp = new List<WorkSpans.Edit>();
        foreach (var r in JsonRead.Suffix(rows, 20))
        {
            if (JsonRead.AsString(JsonRead.Get(r, "path")) is not { } path) continue;
            if (!PathText.IsAbsolute(path) || Chars.Count(path) > 1_024 || Chars.ContainsControl(path)) continue;
            var ts = PlausibleTime(JsonRead.Get(r, "ts"));
            if (ts > 0) outp.Add(new WorkSpans.Edit(ts, path));
        }
        return outp;
    }

    /// A writer-chosen name, fit to sit in a menu row: control characters (a newline
    /// would split the row, an escape could reach a terminal through the CLI) dropped,
    /// whitespace trimmed, and capped at 24 characters so a long one cannot push the
    /// state off the edge. Shared with `ApprovalRequest`.
    public static string DisplayName(JsonElement? raw) =>
        JsonRead.AsString(raw) is { } s ? DisplayName(s) : "";

    public static string DisplayName(string? raw)
    {
        if (raw is null) return "";
        var kept = Chars.DropControls(raw);
        return Chars.TrimSpaces(Chars.Prefix(kept.Trim(), 24));
    }

    /// A Unix time a row may carry, or 0. `state.d` is a folder anybody may write to —
    /// the cloud poller mirrors rows from other machines into it — and a time outside
    /// any sane range breaks every later conversion of it. `1e300` in one file would
    /// fault the app on every poll, and the writer rewrites it every fifteen seconds, so
    /// the fault outlives a relaunch. Checked once here, where it enters, rather than at
    /// each of the places it is converted.
    public static double PlausibleTime(JsonElement? raw)
    {
        if (JsonRead.AsNSNumber(raw) is not { } v) return 0;
        return PlausibleTime(v);
    }

    public static double PlausibleTime(double v) =>
        double.IsFinite(v) && v > 0 && v < 32_503_680_000 ? v : 0;   // year 3000

    // MARK: - Derived

    /// "‹1m" / "28m" / "3h" / "2d" — how long the session has been going. Null until a
    /// writer carries `started_at`, so old files render unchanged.
    public string? Elapsed(double? now = null)
    {
        if (StartedAt <= 0) return null;
        var s = (long)((now ?? UnixNow()) - StartedAt);
        if (s < 0) return null;
        if (s < 60) return "<1m";
        if (s < 3600) return $"{s / 60}m";
        if (s < 86400) return $"{s / 3600}h";
        return $"{s / 86400}d";
    }

    /// The model, stripped of brand noise a chip has no room for: "claude-opus-5" →
    /// "opus-5". Null when unknown.
    public string? ModelChip
    {
        get
        {
            if (Model.Length == 0) return null;
            var m = Model.ToLowerInvariant();
            foreach (var prefix in new[] { "claude-", "anthropic/", "openai/", "google/" })
                if (m.StartsWith(prefix, StringComparison.Ordinal)) m = m[prefix.Length..];
            return Chars.Prefix(m, 16);
        }
    }

    /// Synthetic row for the welcome window's live preview. Never written by a hook and
    /// never reaches the stores — it exists so the preview animates the real mascot
    /// through the real driver instead of faking a picture.
    public static Session Preview(SessionState state, string project, string label, string agentId = "claude") => new()
    {
        Id = "preview",
        AgentId = agentId,
        State = state,
        Label = label,
        Project = project,
        Started = true,
        Ts = UnixNow(),
    };

    /// Current git branch of the session's project, read straight from `.git/HEAD` (no
    /// `git` invocation; handles worktrees and submodules via the `gitdir:` indirection).
    public string? GitBranch
    {
        get
        {
            if (Cwd.Length == 0) return null;
            var gitPath = Path.Combine(Cwd, ".git");
            try
            {
                if (File.Exists(gitPath)) // worktree: .git is a file containing "gitdir: <path>"
                {
                    var s = File.ReadAllText(gitPath);
                    var colon = s.IndexOf(':');
                    if (colon < 0) return null;
                    var dir = s[(colon + 1)..].Trim();
                    // Submodules (and worktrees made with `--relative-paths`) write the path
                    // relative to the directory holding the `.git` file: `../.git/modules/x`.
                    gitPath = PathText.IsAbsolute(dir) ? dir : Path.Combine(Cwd, dir);
                }
                else if (!Directory.Exists(gitPath)) return null;
                var line = File.ReadAllText(Path.Combine(gitPath, "HEAD")).Trim();
                const string prefix = "ref: refs/heads/";
                if (line.StartsWith(prefix, StringComparison.Ordinal)) return line[prefix.Length..];
                return Chars.Prefix(line, 7); // detached HEAD: short SHA
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (ArgumentException) { return null; }
        }
    }

    public static double UnixNow() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
}
