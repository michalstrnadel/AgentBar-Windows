using System.Text.Json;
using System.Text.Json.Nodes;
using AgentBar.Core.Home;
using AgentBar.Core.Json;
using AgentBar.Core.Rules;
using AgentBar.Core.Sessions;
using AgentBar.Core.Text;

namespace AgentBar.Core.Ledger;

/// Turns what Claude Code decided without asking — the `decisions` ring of each `mods.d`
/// sidecar, and the `refused` ring the hook keeps on a `state.d` row for what auto mode
/// refused — into `decisions.jsonl` rows (`via: "claude"`), one per tool call, ever
/// (`docs/protocol.md`). One instance per source (`Shared`, `Refusals`), each with its
/// own memory file. `SessionStore.Ingest` / `SessionStore.Refusals` are the seams.
///
/// **One row per id, ever** is the whole difficulty, and it is answered twice. A small
/// file of its own, `mods.d/.ingested.json`, remembers per session which ids of the ring
/// were already taken; and the ledger's own `toolUseId`s are checked too. Either alone
/// has a way to forget, and a duplicate needs both to have forgotten at once.
///
/// **What it writes depends on the same switch the person's own clicks do.** Here
/// AgentBar answered nothing — Claude Code did — and the row carries a command line
/// somebody may have typed a secret into, which is exactly what *Remember what I
/// decided* being off says not to keep. Ids seen while it is off are still marked as
/// taken, so turning it back on does not backfill what happened while it was off.
///
/// Off the caller's thread, one batch at a time: a ring is up to 200 entries and the
/// dedupe reads the ledger.
public sealed class ClaudeDecisionIngest : IDecisionIngest
{
    public static string DefaultStore => AgentBarHome.PathOf(Path.Combine("mods.d", ".ingested.json"));

    public static ClaudeDecisionIngest Shared { get; } = new();

    /// The second source: what auto mode **refused**, which the mod cannot tell from a
    /// command that failed, and the hook's `PermissionDenied` can. Its own memory file,
    /// beside the state folder rather than in `mods.d`: refusals arrive with or without
    /// the mod, and creating `mods.d` would read as the mod having been there.
    public static ClaudeDecisionIngest Refusals { get; } = new(storePath: AgentBarHome.PathOf(".refused-ingested.json"));

    private readonly string? _ledgerPath;
    private readonly string _storePath;
    private readonly Func<bool> _isEnabled;
    private readonly LedgerSeal? _seal;
    private readonly object _queue = new();
    private Task _tail = Task.CompletedTask;
    /// Both instances read the ledger's ids and append under it: one at a time, so a call
    /// both report cannot be written twice.
    private static readonly object LedgerTurn = new();
    /// Session id → the ids of its ring already taken. Loaded on first use.
    private Dictionary<string, HashSet<string>>? _taken;

    public ClaudeDecisionIngest(string? ledgerPath = null, string? storePath = null, Func<bool>? isEnabled = null,
                                LedgerSeal? seal = null)
    {
        _ledgerPath = ledgerPath;
        _storePath = storePath ?? DefaultStore;
        _isEnabled = isEnabled ?? (() => DecisionLedger.Enabled);
        _seal = seal;
    }

    void IDecisionIngest.Ingest(IReadOnlyList<ModReport> changed, IReadOnlyDictionary<string, string> projects,
                                IReadOnlySet<string> onDisk) => Ingest(changed, projects, onDisk);

    /// Reports whose content changed, with the project each session's row names. `onDisk`
    /// is every sidecar still in the folder: memory of the others goes.
    public void Ingest(IReadOnlyList<ModReport> reports, IReadOnlyDictionary<string, string> projects,
                       IReadOnlySet<string> onDisk, double? now = null)
    {
        if (reports.Count == 0) return;
        var t = now ?? Session.UnixNow();
        var snapshot = reports.ToList();
        var projectsCopy = new Dictionary<string, string>(projects);
        var onDiskCopy = onDisk.ToHashSet();
        lock (_queue) _tail = _tail.ContinueWith(_ => Run(snapshot, projectsCopy, onDiskCopy, t), TaskScheduler.Default);
    }

    private void Run(List<ModReport> reports, Dictionary<string, string> projects, HashSet<string> onDisk, double now)
    {
        var taken = _taken ?? Load(_storePath);
        var before = Canonical(taken);
        lock (LedgerTurn)
        {
            var ledgerPath = _ledgerPath ?? DecisionLedger.FileUrl;
            var ledgerIds = DecisionLedger.Cached(ledgerPath).Where(r => r.Via == "claude" && r.ToolUseId.Length != 0)
                .Select(r => r.ToolUseId).ToHashSet(StringComparer.Ordinal);
            var rows = new List<DecisionLedger.Record>();
            foreach (var report in reports)
            {
                var known = (taken.GetValueOrDefault(report.SessionId) ?? new HashSet<string>()).Union(ledgerIds).ToHashSet();
                rows.AddRange(Rows(report, projects.GetValueOrDefault(report.SessionId) ?? "", known, now));
                taken[report.SessionId] = report.Decisions.Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
            }
            foreach (var id in taken.Keys.Where(k => !onDisk.Contains(k)).ToList()) taken.Remove(id);
            if (_isEnabled() && rows.Count > 0) DecisionLedger.Append(rows, ledgerPath, _seal);
        }
        _taken = taken;
        if (Canonical(taken) != before) Save(taken, _storePath);
    }

    public void Flush()
    {
        Task t;
        lock (_queue) t = _tail;
        t.Wait();
    }

    private static string Canonical(Dictionary<string, HashSet<string>> taken) =>
        string.Join("\n", taken.OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => kv.Key + ":" + string.Join(",", kv.Value.OrderBy(x => x, StringComparer.Ordinal))));

    // MARK: - Pure

    /// The rows a report adds: every decision not already `known`, and young enough that
    /// the ledger would keep it — an older one would be written only to be pruned on the
    /// next launch, and then written again.
    public static List<DecisionLedger.Record> Rows(ModReport report, string project, IReadOnlySet<string> known, double now) =>
        report.Decisions.Where(d => !known.Contains(d.Id) && now - d.Ts <= DecisionLedger.MaxAge).Select(d =>
            new DecisionLedger.Record
            {
                Ts = d.Ts,
                Agent = "claude",
                SessionId = report.SessionId,
                Cwd = report.Cwd,
                Project = project.Length == 0 ? RuleText.Leaf(report.Cwd) : project,
                Tool = d.Tool,
                Shape = DecisionLedger.Shape(d.Tool, Input(d)),
                Display = Display(d, report.Cwd),
                Decision = d.Verdict,
                Waited = 0,
                Via = "claude",
                By = d.By,
                ClaudeRule = d.Rule,
                Reason = d.Reason,
                ToolUseId = d.Id,
            }).ToList();

    public static Dictionary<string, string?> Input(ModReport.Decision d)
    {
        var o = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (d.Command.Length != 0 || d.Tool == "Bash") o["command"] = d.Command;
        if (d.FilePath.Length != 0) o["file_path"] = d.FilePath;
        return o;
    }

    /// The one-line summary the permission hook writes for the same call, so a Claude
    /// Code row and a prompt about the same command read the same in the ledger.
    public static string Display(ModReport.Decision d, string cwd)
    {
        var t = d.Tool;
        if (t == "Bash") return "Bash: " + OneLine(d.Command);
        if (d.FilePath.Length != 0)
        {
            var f = d.FilePath;
            // Inside the session's directory, the file reads relative to it — whichever
            // separator the agent wrote it with.
            foreach (var sep in new[] { "/", "\\" })
                if (cwd.Length != 0 && f.StartsWith(cwd.TrimEnd('/', '\\') + sep,
                        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                {
                    f = f[(cwd.TrimEnd('/', '\\').Length + 1)..];
                    break;
                }
            return t + ": " + OneLine(f);
        }
        if (d.Url.Length != 0) return t + ": " + OneLine(d.Url);
        if (t.StartsWith("mcp__", StringComparison.Ordinal))
        {
            var parts = t[5..].Split("__");
            if (parts.Length >= 2 && parts[0].Length != 0) return parts[0] + ": " + string.Join("__", parts.Skip(1));
        }
        if (d.Description.Length != 0) return t + ": " + OneLine(d.Description);
        return t;
    }

    /// First line, trimmed, cut at 60 with an ellipsis — the hook's `oneLine`.
    public static string OneLine(string s, int n = 60)
    {
        var line = ModReport.OneLine(s, int.MaxValue);
        return Chars.Count(line) > n ? Chars.Prefix(line, n - 1) + "…" : line;
    }

    // MARK: - The small file

    public static Dictionary<string, HashSet<string>> Load(string path)
    {
        var output = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        using var doc = JsonRead.ParseFile(path);
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object) return output;
        var o = doc.RootElement;
        if (JsonRead.AsInt(JsonRead.Get(o, "v")) != 1 || JsonRead.Get(o, "sessions") is not { ValueKind: JsonValueKind.Object } sessions)
            return output;
        // A string the reader cannot decode throws; the file is then read as empty,
        // which costs re-reading reports, never a decision.
        try
        {
            foreach (var p in sessions.EnumerateObject())
                if (JsonRead.StringArray(p.Value) is { } list) output[p.Name] = list.ToHashSet(StringComparer.Ordinal);
        }
        catch (InvalidOperationException) { output.Clear(); }
        return output;
    }

    public static void Save(Dictionary<string, HashSet<string>> taken, string path)
    {
        var sessions = new JsonObject();
        foreach (var (id, ids) in taken.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            sessions[id] = new JsonArray(ids.OrderBy(x => x, StringComparer.Ordinal).Select(x => (JsonNode)x).ToArray());
        var body = new JsonObject { ["sessions"] = sessions, ["v"] = 1 };
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // Atomic: unlike the sidecars, this file is ours, and a torn copy of it would
            // be the one way to lose both memories at once.
            var tmp = path + $".{Environment.ProcessId}.tmp";
            File.WriteAllText(tmp, body.ToJsonString());
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
