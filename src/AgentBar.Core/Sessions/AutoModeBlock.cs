using System.Text.Json;
using AgentBar.Core.Json;
using AgentBar.Core.Text;

namespace AgentBar.Core.Sessions;

/// What auto mode's classifier refused this turn: the newest call, why, and how many.
/// Claude Code fires PermissionDenied for it and the model carries on, so a working row
/// would otherwise look as if nothing had happened (`blocked` in docs/protocol.md). Only
/// what the hook wrote; AgentBar answers none of it.
public sealed record AutoModeBlock(string Tool, string What, string Reason, int Count)
{
    /// The row's `blocked`, or null.
    public static AutoModeBlock? From(JsonElement? raw)
    {
        if (raw is not { ValueKind: JsonValueKind.Object } o) return null;
        var tool = JsonRead.Str(o, "tool");
        if (tool.Length == 0) return null;
        return new AutoModeBlock(
            Chars.Prefix(tool, 40),
            Chars.Prefix(JsonRead.Str(o, "what"), 80),
            Chars.Prefix(JsonRead.Str(o, "reason"), 200),
            (int)Math.Min(Math.Max(JsonRead.NSNumberIntValue(JsonRead.Get(o, "n")) ?? 1, 1), 99));
    }

    /// "auto mode refused Bash · curl x | sh", or the count when it is not the first.
    public string Text =>
        $"auto mode refused {Tool} · " + (Count > 1 ? $"{Count} this turn" : What.Length == 0 ? "this turn" : What);

    /// The classifier's own words, for a tooltip.
    public string Detail =>
        string.Join("\n", new[] { Count > 1 && What.Length > 0 ? $"Last: {Tool} {What}" : "", Reason }
            .Where(s => s.Length > 0));

    /// The hook keeps at most this many refusals on a row (`refused`).
    public const int MaxRefusals = 20;

    /// Every call auto mode refused that the row still carries (`refused` in
    /// docs/protocol.md), as the verdicts they are: `deny`, decided by auto mode
    /// (`by: "auto"`) — the same decider the mod names when auto mode lets a call
    /// through, so one source in the history says both what it ran and what it refused.
    /// `ClaudeDecisionIngest` writes each to the ledger once, by its id.
    ///
    /// Checked the way `ModReport` checks a sidecar's decisions: the row is the hook's,
    /// the folder is anybody's. An entry without a usable id is dropped — it could not
    /// be counted only once.
    public static List<ModReport.Decision> Refusals(JsonElement? any, double fallbackTs)
    {
        if (!JsonRead.IsArray(any)) return new();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var outp = new List<ModReport.Decision>();
        foreach (var item in JsonRead.Suffix(JsonRead.Array(any), MaxRefusals))
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var id = JsonRead.AsString(JsonRead.Get(item, "id"));
            if (string.IsNullOrEmpty(id) || Chars.Count(id) > 128) continue;
            if (id.EnumerateRunes().Any(r => Chars.IsControl(r) || Chars.IsSpaceOrTab(r))) continue;
            var tool = JsonRead.AsString(JsonRead.Get(item, "tool"));
            if (string.IsNullOrEmpty(tool)) continue;
            if (!seen.Add(id)) continue;
            var stamp = Session.PlausibleTime(JsonRead.Get(item, "ts"));
            var input = JsonRead.Get(item, "input");
            string Field(string k)
            {
                var s = input is { ValueKind: JsonValueKind.Object } i ? JsonRead.AsString(JsonRead.Get(i, k)) : null;
                return s is null ? "" : Chars.Cap(s, ModReport.MaxField);
            }
            outp.Add(new ModReport.Decision
            {
                Id = id,
                Ts = stamp > 0 ? stamp : fallbackTs,
                Tool = ModReport.OneLine(tool, 128),
                Verdict = "deny",
                By = "auto",
                Command = Field("command"),
                FilePath = Field("file_path"),
                Url = Field("url"),
                Reason = ModReport.OneLine(JsonRead.Str(item, "reason"), ModReport.MaxReason),
            });
        }
        return outp;
    }
}
