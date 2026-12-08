using System.Text.Json;
using AgentBar.Core.Json;
using AgentBar.Core.Text;

namespace AgentBar.Core.Sessions;

/// What a finished turn left running: a shell, a subagent, a monitor — work that will
/// wake the session again — and how many wakeups it has scheduled. Claude Code lists
/// both on Stop (`background`, `wakeups` in docs/protocol.md), so a "done" row can say
/// it is not quite.
public sealed record BackgroundWork
{
    public sealed record Task(string Type, string What);

    public IReadOnlyList<Task> Tasks { get; init; } = System.Array.Empty<Task>();
    public int Wakeups { get; init; }

    public bool IsEmpty => Tasks.Count == 0 && Wakeups == 0;

    /// What the row says, or null when it left nothing running.
    public static BackgroundWork? From(JsonElement? tasks, JsonElement? wakeups)
    {
        var list = (JsonRead.ObjectArray(tasks) ?? new List<JsonElement>()).Take(5)
            .Select(o =>
            {
                var type = JsonRead.Str(o, "type");
                return type.Length == 0 ? null : new Task(Chars.Prefix(type, 20), Chars.Prefix(JsonRead.Str(o, "what"), 60));
            })
            .OfType<Task>().ToList();
        var n = (int)Math.Min(Math.Max(JsonRead.NSNumberIntValue(wakeups) ?? 0, 0), 99);
        if (list.Count == 0 && n == 0) return null;
        return new BackgroundWork { Tasks = list, Wakeups = n };
    }

    /// "2 still running · shell, subagent" / "wakes again later".
    public string Text
    {
        get
        {
            var parts = new List<string>();
            if (Tasks.Count > 0)
            {
                var kinds = new List<string>();
                foreach (var t in Tasks) if (!kinds.Contains(t.Type)) kinds.Add(t.Type);
                parts.Add($"{Tasks.Count} still running · " + string.Join(", ", kinds));
            }
            if (Wakeups > 0) parts.Add(Wakeups == 1 ? "wakes again later" : $"{Wakeups} wakeups scheduled");
            return string.Join(" · ", parts);
        }
    }

    /// One line per task, for a tooltip.
    public string Detail => string.Join("\n", Tasks.Select(t => t.What.Length == 0 ? t.Type : $"{t.Type}: {t.What}"));

    public bool Equals(BackgroundWork? other) =>
        other is not null && Wakeups == other.Wakeups && Tasks.SequenceEqual(other.Tasks);

    public override int GetHashCode() => HashCode.Combine(Wakeups, Tasks.Count);
}
