using System.Text;
using System.Text.Json;
using AgentBar.Core.Json;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Recap;

/// One turn of a Claude Code session, read out of its transcript for a replay:
/// the tool calls and said lines with their times, and which tool results came
/// back as errors. A turn starts at a prompt the person typed, like `LiveFeed`'s.
///
/// Read-only and local, like `TimelinePeek`: only the transcript's end is read,
/// on the thread pool, and nothing leaves the PC unless the person saves it.
public sealed record ReplayTurn
{
    public IReadOnlyList<TimelinePeek.Entry> Entries { get; init; } = Array.Empty<TimelinePeek.Entry>();
    public IReadOnlyList<ReplayLevel.Failure> Failures { get; init; } = Array.Empty<ReplayLevel.Failure>();
    /// When the prompt that started it was typed, when it is in what was read.
    public double? Prompted { get; init; }

    public bool IsEmpty => Entries.Count == 0 && Failures.Count == 0;

    /// What a replay is of: a session, and optionally a moment the turn reached —
    /// "the turn that was going on then" for a row in Your Day. `By` is null for the
    /// session's last turn.
    public sealed record Subject(string SessionId, string Cwd, string Project, string AgentId = "claude", double? By = null);

    public const int TailBytes = 2 * 1024 * 1024;

    // MARK: - Pure

    /// The last turn in these transcript lines — or, given `by`, the last one that
    /// had started by then, cut at that moment. Subagents' lines are their own
    /// story and are left out; a line without a readable time is skipped, never
    /// guessed.
    public static ReplayTurn Last(IEnumerable<string> lines, double? by = null)
    {
        var entries = new List<TimelinePeek.Entry>();
        var failures = new List<ReplayLevel.Failure>();
        double? prompted = null;
        // Tool calls in this turn by id, for matching their results.
        var commands = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            var isUser = line.Contains("\"type\":\"user\"", StringComparison.Ordinal);
            if (!(isUser || line.Contains("\"type\":\"assistant\"", StringComparison.Ordinal))
                || line.Contains("\"isSidechain\":true", StringComparison.Ordinal)) continue;
            var bytes = Encoding.UTF8.GetBytes(line);
            if (WorkSpans.ClaudeScan.Timestamp(bytes) is not { } at) continue;
            if (by is { } b && at > b) break;
            using var doc = JsonRead.Parse(bytes);
            if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object
                || JsonRead.Get(doc.RootElement, "message") is not { ValueKind: JsonValueKind.Object } message) continue;
            var content = JsonRead.Get(message, "content");
            if (isUser)
            {
                if (JsonRead.AsBool(JsonRead.Get(doc.RootElement, "isMeta")) != true && LiveFeed.IsPrompt(content))
                {
                    entries = new List<TimelinePeek.Entry>();
                    failures = new List<ReplayLevel.Failure>();
                    prompted = at;
                    commands.Clear();
                    continue;
                }
                foreach (var block in JsonRead.ObjectArray(content) ?? new List<JsonElement>())
                {
                    if (JsonRead.AsString(JsonRead.Get(block, "type")) != "tool_result"
                        || JsonRead.AsBool(JsonRead.Get(block, "is_error")) != true) continue;
                    var id = JsonRead.AsString(JsonRead.Get(block, "tool_use_id")) ?? "";
                    failures.Add(new ReplayLevel.Failure(
                        at, commands.TryGetValue(id, out var command) && AwayFailure.IsTestRun(command)));
                }
                continue;
            }
            foreach (var block in JsonRead.ObjectArray(content) ?? new List<JsonElement>())
            {
                switch (JsonRead.AsString(JsonRead.Get(block, "type")))
                {
                    case "text":
                        var said = LiveFeed.LastWords(JsonRead.AsString(JsonRead.Get(block, "text")) ?? "");
                        if (said.Length > 0) entries.Add(new TimelinePeek.Entry(at, new LiveFeed.Item.Said(said)));
                        break;
                    case "tool_use":
                        var name = JsonRead.AsString(JsonRead.Get(block, "name")) ?? "";
                        var input = JsonRead.Get(block, "input");
                        if (JsonRead.AsString(JsonRead.Get(block, "id")) is { } toolId && name == "Bash")
                            commands[toolId] = input is { ValueKind: JsonValueKind.Object } o
                                ? JsonRead.AsString(JsonRead.Get(o, "command")) ?? "" : "";
                        if (LiveFeed.Tool(name, input) is { } item) entries.Add(new TimelinePeek.Entry(at, item));
                        break;
                }
            }
        }
        return new ReplayTurn { Entries = entries, Failures = failures, Prompted = prompted };
    }

    // MARK: - Reading

    /// Fixed turns by session id, for previews and the demo. Guarded by its own lock.
    public static Dictionary<string, ReplayTurn> Preview { get; } = new(StringComparer.Ordinal);

    /// Reads the subject's turn on the thread pool; the caller marshals the result
    /// back to its UI thread. Only Claude Code's transcript says when each step
    /// happened: any other agent gets an empty turn. `home` is for tests.
    public static Task<ReplayTurn> LoadAsync(Subject subject, string? home = null)
    {
        lock (Preview)
            if (Preview.TryGetValue(subject.SessionId, out var fixedTurn)) return Task.FromResult(fixedTurn);
        return Task.Run(() =>
        {
            if (subject.AgentId == "claude" && WeightReader.Transcript(subject.SessionId, subject.Cwd, home) is { } path)
                return Last(LiveFeed.Tail(path, TailBytes), subject.By);
            return new ReplayTurn();
        });
    }
}
