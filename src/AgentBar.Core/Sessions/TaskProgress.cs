using System.Text.Json;
using AgentBar.Core.Json;
using AgentBar.Core.Requests;
using AgentBar.Core.Text;

namespace AgentBar.Core.Sessions;

/// How far along the agent's own task list is: Claude Code's TodoWrite, as the hook
/// wrote it into the row (`todo: {done, total, now}`). Drawn as a thin bar under a
/// working session and "3/7 · Running tests" beside it — the agent's plan, counted,
/// never estimated.
public sealed record TaskProgress(int Done, int Total, string Now)
{
    /// The row's `todo`, or null when it is not a usable count.
    public static TaskProgress? From(JsonElement? raw)
    {
        if (raw is not { ValueKind: JsonValueKind.Object } o) return null;
        if (JsonRead.NSNumberIntValue(JsonRead.Get(o, "total")) is not { } total || total <= 0 || total > 200) return null;
        if (JsonRead.NSNumberIntValue(JsonRead.Get(o, "done")) is not { } done || done < 0) return null;
        var now = Chars.Prefix(ApprovalRequest.OneLine(JsonRead.Str(o, "now")), 60);
        return new TaskProgress((int)Math.Min(done, total), (int)total, now);
    }

    public double Fraction => Total > 0 ? (double)Done / Total : 0;

    /// "3/7 · Running tests", or "3/7" when no step is in progress.
    public string Text => Now.Length == 0 ? $"{Done}/{Total}" : $"{Done}/{Total} · {Now}";
}
