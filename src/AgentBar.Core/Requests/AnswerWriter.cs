using System.Diagnostics;
using System.Text.Json.Nodes;
using AgentBar.Core.Text;

namespace AgentBar.Core.Requests;

/// Writes the user's decision for a pending request; the blocking hook polls for it.
/// The answer file name must equal the request's so the hook finds its own answer.
public static class AnswerWriter
{
    /// `behavior`: "allow" | "always" | "deny" | "defer". The hook maps them to the
    /// PermissionRequest decision schema; "defer" means fall back to the terminal prompt.
    /// Returns false when the answer never reached disk — the hook keeps waiting, so the
    /// caller must leave the request actionable instead of clearing it.
    ///
    /// `rule` rides only on "always", echoed verbatim from `request.RuleSuggestion`: the
    /// hook pins a rule only when it structurally equals one Claude itself offered.
    ///
    /// `message` rides only on a deny: what the human wants done instead ("use pnpm
    /// here"). The hook hands it to the agent as the denial's reason — the one channel a
    /// permission hook has for steering rather than stopping — so it is dropped on every
    /// other verb rather than smuggled into an approval.
    ///
    /// `answersDir` defaults to the protocol's `answers.d` under `AgentBarHome`.
    public static bool Write(string behavior, ApprovalRequest request, JsonNode? rule = null, string? message = null,
                             string? answersDir = null)
    {
        var obj = new JsonObject { ["behavior"] = behavior };
        if (rule is not null) obj["rule"] = rule.DeepClone();
        if (behavior == "deny" && DenyNote.Clean(message) is { } note) obj["message"] = note;
        return WriteObject(obj, behavior, request, answersDir);
    }

    /// A question's answer: the chosen option labels, one array per question. The hook
    /// only accepts labels the request itself offered, so there is nothing here a
    /// frontend could get creative with.
    public static bool WriteAnswer(IReadOnlyList<IReadOnlyList<string>> labels, ApprovalRequest request,
                                   string? answersDir = null)
    {
        var answers = new JsonArray();
        foreach (var q in labels)
        {
            var arr = new JsonArray();
            foreach (var l in q) arr.Add(l);
            answers.Add(arr);
        }
        return WriteObject(new JsonObject { ["behavior"] = "answer", ["answers"] = answers }, "answer", request, answersDir);
    }

    private static bool WriteObject(JsonObject obj, string behavior, ApprovalRequest request, string? answersDir)
    {
        // Name the hook this answer is meant for. Request file names repeat across the
        // tools of one turn, so a successor hook polling the same name must be able to
        // tell a predecessor's answer from its own — it discards answers stamped with a
        // pid that isn't its own.
        if (request.HookPid > 0) obj["hookPid"] = request.HookPid;
        var dir = answersDir ?? RequestStore.DefaultAnswersDir;
        var final = Path.Combine(dir, request.FileName);
        var tmp = Path.Combine(dir, $"{request.FileName}.{Environment.ProcessId}.tmp");
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(tmp, obj.ToJsonString());
            // A rename is what makes the write atomic for the poller. On Windows the hook
            // may hold the old answer open for a moment (Node opens with delete sharing,
            // so this normally just works); a sharing violation is retried briefly
            // before the answer is given up as not written.
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    File.Move(tmp, final, overwrite: true);
                    return true;
                }
                catch (IOException) when (attempt < 5)
                {
                    Thread.Sleep(20);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            Trace.WriteLine($"AgentBar: answer '{behavior}' not written to {final}: {e.Message}");
            return false;
        }
    }
}

/// The note a human types next to Deny. One line, trimmed, capped — the hook applies the
/// same rules again, so this is for what the UI shows, not a guard.
public static class DenyNote
{
    public const int MaxLength = 500;

    /// Null for nothing worth sending: no note, or only whitespace.
    public static string? Clean(string? raw)
    {
        if (raw is null) return null;
        var flat = string.Join(" ", Chars.ReplaceControls(raw, " ")
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (flat.Length == 0) return null;
        return Chars.Count(flat) > MaxLength ? Chars.Prefix(flat, MaxLength - 1) + "…" : flat;
    }
}
