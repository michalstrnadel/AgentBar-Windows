using AgentBar.Core.Requests;

namespace AgentBar.Core.Blast;

/// Allow every pending request that asks exactly the same thing, in one click.
///
/// Three agents waiting on the same `npm test` are one decision the person has to
/// make three times. This makes it one — and stays a click, not a rule: it answers
/// only what is on screen when the click lands, never what arrives afterwards, and
/// every request it answers is written to the ledger as its own decision, made by
/// the person (CLAUDE.md rule 3).
///
/// "The same thing" is strict: the same tool, the **whole** input character for
/// character (not its shape — `git push origin main` and `git push --force` share
/// one), and the same directory, because a command that is routine in one checkout
/// can be the opposite in another. The directory is compared as written, with its
/// case: `C:\Work` and `C:\work` are one folder on Windows, but two spellings are
/// two requests here, and a batch that is one too small costs a second click. Plans
/// and questions never batch: a plan is approved in its own dialog, and a question
/// has answers, not a yes.
public static class ApprovalBatch
{
    /// What two requests must share to be answered together; null when `r` never
    /// batches.
    public static string? Key(ApprovalRequest r, string sessionCwd = "")
    {
        if (r.IsPlanRequest || r.Questions is not null || r.ToolName.Length == 0) return null;
        var input = r.ToolInputPretty.Length == 0 ? r.Display : r.ToolInputPretty;
        if (input.Length == 0) return null;
        var cwd = r.Cwd.Length == 0 ? sessionCwd : r.Cwd;
        if (cwd.Length == 0) return null;
        return string.Join('\0', r.ToolName, cwd, input);
    }

    /// Every pending request that asks what `r` asks, `r` included, oldest first —
    /// or just `[r]` when nothing else does. `cwd` maps a request to its session's
    /// directory when the request does not carry one.
    public static IReadOnlyList<ApprovalRequest> Alike(ApprovalRequest r, IReadOnlyList<ApprovalRequest> pending,
                                                       Func<ApprovalRequest, string>? cwd = null)
    {
        cwd ??= _ => "";
        if (Key(r, cwd(r)) is not { } k) return new[] { r };
        var same = pending.Where(p => Key(p, cwd(p)) == k).ToList();
        if (!same.Any(p => p.Identity == r.Identity)) same.Insert(0, r);
        return same.OrderBy(p => p.Ts).ToList();
    }

    /// The requests to answer when the click lands: those that were on screen
    /// (`shown`, by identity) and are still waiting. A request that arrived after
    /// the button was drawn was never seen, so it is not part of the click.
    public static IReadOnlyList<ApprovalRequest> StillPending(IEnumerable<string> shown, IReadOnlyList<ApprovalRequest> pending)
    {
        var ids = new HashSet<string>(shown, StringComparer.Ordinal);
        return pending.Where(p => ids.Contains(p.Identity)).ToList();
    }

    /// "Allow all 3".
    public static string Title(int count) => $"Allow all {count}";
}
