using AgentBar.Core.Sessions;

namespace AgentBar.Core.Extras;

/// Hand a file to an agent: drop it on a session's row in the island and its path goes
/// into that session's prompt.
///
/// What this is allowed to do is narrow on purpose, because it is the one place AgentBar
/// puts text into somebody's terminal:
///
/// - It types **only the paths of what was dropped**, quoted the way Windows Terminal
///   quotes a dragged file. Nothing from the session, the agent or a file's contents is
///   ever part of it.
/// - It **never presses Return.** The path lands in the prompt and the person decides
///   what to say about it — a drop is not an instruction.
/// - It pastes only into a tab `TerminalFocus` has **verified** is that session's own.
///   No Windows host lets another process verify which tab is in front
///   (`TerminalFocusRules.CanTargetTab` is false for all of them), so today every drop
///   takes the other road: the path goes on the clipboard, the terminal comes forward,
///   and the row says Ctrl+V. The paste road stays, behind the same check, for the day a
///   host can be verified.
/// - The clipboard it borrowed is put back a moment later.
public static class DropToAgent
{
    public abstract record Outcome
    {
        /// The paths are in the session's prompt.
        public sealed record Pasted : Outcome;
        /// The paths are on the clipboard and the terminal is in front.
        public sealed record Copied(string App) : Outcome;
        public sealed record Refused(string Why) : Outcome;
    }

    /// Why a session cannot take a file, or null when it can. A run on somebody else's
    /// machine, or in an app with no prompt AgentBar can reach, has nowhere for a path on
    /// this PC to go.
    public static string? Refusal(Session s) => s.Entrypoint switch
    {
        "cloud" => "runs in the cloud — a path on this PC means nothing there",
        "claude-desktop" => "lives in the Claude app — drop the file there",
        "antigravity-app" => "lives in Antigravity — drop the file there",
        "demo" => "is a demo — there is no agent to hand it to",
        _ => s.Id == Collisions.DemoSessionId ? "is a demo — there is no agent to hand it to"
            : s.Pid > 0 ? null : "has no terminal AgentBar can find",
    };

    // MARK: - The text

    /// Characters that make a shell (PowerShell, cmd) or an agent's prompt read a path as
    /// more than one thing. A path holding any of them, or a space, is wrapped in double
    /// quotes — what Windows Terminal does with a dragged file, and what every agent's
    /// prompt understands. A Windows path can never contain `"` itself, so the quotes
    /// cannot be closed from inside.
    public static readonly IReadOnlySet<char> Special = new HashSet<char>(" '`&;|<>$()[]{}#~=%^,!@".ToCharArray());

    public static string Escape(string path) =>
        path.Any(c => Special.Contains(c) || char.IsWhiteSpace(c)) ? "\"" + path + "\"" : path;

    /// The paths as one line, with a trailing space so the person can keep typing. A path
    /// carrying a line break (pasted, it would be a Return), a double quote (it would
    /// end the quoting — and no real Windows file has one) or any other control character
    /// is left out.
    public static string? Text(IEnumerable<string> paths)
    {
        var clean = paths.Where(p => p.Length > 0 && !p.Any(char.IsControl) && !p.Contains('"')
                                     && !p.Contains((char)0x2028) && !p.Contains((char)0x2029)).ToList();
        return clean.Count == 0 ? null : string.Join(" ", clean.Select(Escape)) + " ";
    }

    /// What the app should do with a drop, decided before anything is touched.
    public abstract record Plan
    {
        public sealed record Refuse(string Why) : Plan;
        /// Clipboard, then bring the terminal forward. `App` is what the row names.
        public sealed record Copy(string Text, string App) : Plan;
        /// Focus the verified tab, then paste (never Return); copy when the tab is not
        /// found.
        public sealed record Paste(string Text, string App) : Plan;
    }

    public static Plan Decide(Session s, IEnumerable<string> paths, bool canTargetTab, string appName)
    {
        if (Refusal(s) is { } why) return new Plan.Refuse(why);
        if (Text(paths) is not { } text) return new Plan.Refuse("nothing to hand over");
        return canTargetTab ? new Plan.Paste(text, appName) : new Plan.Copy(text, appName);
    }

    /// The row's word for an outcome.
    public static string Say(Outcome o) => o switch
    {
        Outcome.Pasted => "Handed over — it's in the prompt",
        Outcome.Copied c => $"Copied — press Ctrl+V in {c.App}",
        Outcome.Refused r => $"This session {r.Why}",
        _ => "",
    };

    // MARK: - Images with no file

    /// Where an image that arrived as pixels rather than a file is kept, so it has a path
    /// to hand over. Pruned after a week.
    public static string DropsDir(string? root = null) => Path.Combine(root ?? Home.AgentBarHome.Root(), "drops");

    /// "Dropped 2026-12-08 at 14.03.22.png" — sortable, and no character a shell or an
    /// agent's prompt reads as more than a name.
    public static string DroppedName(DateTime local) =>
        "Dropped " + local.ToString("yyyy-MM-dd 'at' HH.mm.ss", System.Globalization.CultureInfo.InvariantCulture) + ".png";

    public static void Prune(string? dir = null, DateTime? nowUtc = null, double maxAgeSeconds = 7 * 86_400)
    {
        dir ??= DropsDir();
        var now = nowUtc ?? DateTime.UtcNow;
        try
        {
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles())
                if ((now - f.LastWriteTimeUtc).TotalSeconds > maxAgeSeconds)
                    try { f.Delete(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
