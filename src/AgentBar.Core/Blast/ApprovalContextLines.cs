using System.Text.Json;
using AgentBar.Core.Requests;

namespace AgentBar.Core.Blast;

/// The lines of the compact, monospaced box under a request row that says *what* a
/// permission request will do: the full Bash command, an Edit's diff, or a Write
/// preview. The WPF `ApprovalContextView` draws these; the choosing lives here so it
/// is tested without a window. Content is already capped by the hook; this caps lines.
///
/// The diff is a **real** one (`LineDiff`): only what moved, with a line of context
/// and a marker wherever something was skipped.
public static class ApprovalContextLines
{
    public enum Kind { Plain, Add, Del, Gap }

    /// `Emphasis`: the characters that differ within a one-line replacement.
    public sealed record Line(string Text, Kind Kind, (int Start, int End)? Emphasis = null);

    /// Whether `pretty` holds anything worth a box: not empty, not `{}`.
    public static bool HasArguments(string pretty)
    {
        var t = pretty.Trim();
        return t.Length > 0 && t != "{}";
    }

    /// The arguments of a tool the hook carries no structured detail for — an MCP
    /// call, a fetch — read out of its full input, one `key: value` a line, keys in
    /// order, each value compact and cut at a line. Input the hook cut at 4 KB is no
    /// longer JSON; then it is shown as it came.
    public static List<string> ArgumentLines(string pretty)
    {
        JsonDocument? doc = null;
        try { doc = JsonDocument.Parse(pretty); }
        catch (JsonException) { }
        using (doc)
        {
            if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object)
                return SplitLines(pretty).Where(l => l.Trim(' ', '\t').Length > 0).ToList();
            var props = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var p in doc.RootElement.EnumerateObject()) props[p.Name] = p.Value;
            return props.Keys.OrderBy(k => k, StringComparer.Ordinal).Select(key =>
            {
                var v = props[key];
                var text = v.ValueKind == JsonValueKind.String ? v.GetString()! : Compact(v);
                text = ApprovalRequest.OneLine(text);
                if (text.Length > 90) text = text[..89] + "…";
                return $"{key}: {text}";
            }).ToList();
        }
    }

    /// A value as compact JSON with its keys sorted, the way `JSONSerialization`
    /// writes it with `.sortedKeys`.
    private static string Compact(JsonElement v)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(v.GetRawText());
        return Sorted(node)?.ToJsonString(new JsonSerializerOptions
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }) ?? "null";
    }

    private static System.Text.Json.Nodes.JsonNode? Sorted(System.Text.Json.Nodes.JsonNode? n) => n switch
    {
        System.Text.Json.Nodes.JsonObject o => new System.Text.Json.Nodes.JsonObject(
            o.OrderBy(p => p.Key, StringComparer.Ordinal)
             .Select(p => KeyValuePair.Create(p.Key, Sorted(p.Value?.DeepClone())))),
        System.Text.Json.Nodes.JsonArray a => new System.Text.Json.Nodes.JsonArray(
            a.Select(x => Sorted(x?.DeepClone())).ToArray()),
        _ => n?.DeepClone(),
    };

    /// The lines as text, for tests.
    public static List<string> Texts(ApprovalContext context) => Lines(context).Select(l => l.Text).ToList();

    public static List<Line> Arguments(string pretty) => Take(ArgumentLines(pretty), 6, Kind.Plain);

    public static List<Line> Lines(ApprovalContext context)
    {
        switch (context)
        {
            case ApprovalContext.Bash b:
                return Take(SplitLines(b.Command), 5, Kind.Plain);
            case ApprovalContext.Write w:
            {
                var output = Take(SplitLines(w.Preview), 5, Kind.Plain);
                // Whether this makes a file or replaces one is the first thing to know.
                if (w.Target is { } t) output.Insert(0, new Line(t.Text, Kind.Gap));
                return output;
            }
            case ApprovalContext.Diff d:
            {
                // Every edit the hook sent, one after another, under one row budget:
                // a MultiEdit used to show its first edit and "+4 more edits".
                var output = new List<Line>();
                if (d.All) output.Add(new Line("every occurrence in the file", Kind.Gap));
                var edits = new List<ApprovalContext.Edit> { new(d.Old, d.New) };
                edits.AddRange(d.Rest);
                var budget = d.Rest.Count == 0 ? 10 : 16;
                var shown = 0;
                for (var n = 0; n < edits.Count; n++)
                {
                    var left = budget - output.Count;
                    if (n > 0 && left <= 2) break;
                    if (edits.Count > 1) output.Add(new Line($"edit {n + 1} of {d.More + 1}", Kind.Gap));
                    output.AddRange(DiffLines(edits[n].Old, edits[n].New, left - (edits.Count > 1 ? 1 : 0)));
                    shown++;
                }
                var unseen = d.More + 1 - shown;
                if (unseen > 0) output.Add(new Line($"+{unseen} more edit{(unseen == 1 ? "" : "s")}", Kind.Plain));
                return output.Count == 0 ? new List<Line> { new("(no change)", Kind.Plain) } : output;
            }
            case ApprovalContext.Question q:
                // Questions render their own answerable cards; this fallback only
                // shows if one ever lands here.
                return Take(q.Questions.Select(x => x.Question).ToList(), 4, Kind.Plain);
            case ApprovalContext.Plan p:
                // A taste of the plan; the island card renders the whole thing.
                return Take(SplitLines(p.Text), 8, Kind.Plain);
            default:
                return new List<Line>();
        }
    }

    private static IEnumerable<Line> DiffLines(string old, string @new, int limit) =>
        LineDiff.Rows(SplitLines(old), SplitLines(@new), 1, Math.Max(1, limit)).Select(row => row.Kind switch
        {
            LineDiff.Kind.Add => new Line(row.Text, Kind.Add, row.Emphasis),
            LineDiff.Kind.Del => new Line(row.Text, Kind.Del, row.Emphasis),
            LineDiff.Kind.Same => new Line(row.Text, Kind.Plain),
            _ => new Line(row.Text, Kind.Gap),
        });

    private static List<string> SplitLines(string s) => s.Split('\n').ToList();

    /// First `max` lines; if truncated, replace the last with an ellipsis marker.
    private static List<Line> Take(List<string> all, int max, Kind kind)
    {
        if (all.Count <= max) return all.Select(t => new Line(t, kind)).ToList();
        var output = all.Take(max - 1).Select(t => new Line(t, kind)).ToList();
        output.Add(new Line($"… (+{all.Count - (max - 1)} more lines)", Kind.Plain));
        return output;
    }

    /// How far each line has to be slid for its change to be on screen. A `−`/`+`
    /// pair is slid by the **same** amount: computed independently the two land at
    /// different offsets, and two lines meant to be read column against column stop
    /// lining up.
    public static int[] WindowStarts(IReadOnlyList<Line> lines, int columns)
    {
        var output = lines.Select(l => LineDiff.WindowStart(l.Text, l.Emphasis, columns)).ToArray();
        for (var i = 0; i < Math.Max(0, lines.Count - 1); i++)
        {
            if (lines[i].Kind != Kind.Del || lines[i + 1].Kind != Kind.Add) continue;
            if (lines[i].Emphasis is null || lines[i + 1].Emphasis is null) continue;
            var shared = Math.Min(output[i], output[i + 1]);
            output[i] = shared;
            output[i + 1] = shared;
        }
        return output;
    }
}
