using AgentBar.Core.Games;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Surfaces;

/// A working session that has gone quiet: no word from its agent for a while.
///
/// A question, not a verdict — a long test run is quiet too, and it is fine. So
/// the flag says **"quiet 12m?"**, never "stuck", and it only offers the jump to
/// the session that a click on the row already makes. Every hook write moves a
/// session's `ts`, so silence is measured from the last one.
public static class QuietWatch
{
    public const string Key = "quietWatchMinutes";
    public static readonly IReadOnlyList<int> Choices = new[] { 0, 10, 20, 30 };

    /// Minutes of silence before the flag, 0 for never. Ten unless changed. The host
    /// sets it from its preferences; Core keeps the value so every row reads one.
    public static int Minutes { get; set; } = 10;

    public static int Read(IPrefsStore d) => d.GetInt(Key) ?? 10;

    /// How long `s` has been quiet, in whole minutes, when that is long enough to say
    /// so; null otherwise. Only a session that is working and on this PC: one waiting
    /// on you is quiet because of you, a decayed row is already a guess, and a cloud
    /// run is not ours to time.
    public static int? QuietMinutes(Session s, double? now = null, int? threshold = null)
    {
        var minutes = threshold ?? Minutes;
        if (minutes <= 0 || !s.State.IsWorking() || s.Decayed || s.Entrypoint == "cloud" || s.Ts <= 0) return null;
        var quiet = (now ?? Session.UnixNow()) - s.Ts;
        if (quiet < minutes * 60.0) return null;
        return (int)(quiet / 60);
    }

    public static string Label(int minutes) =>
        minutes < 60 ? $"quiet {minutes}m?" : $"quiet {minutes / 60}h {minutes % 60}m?";
}

/// What an empty session list says. Text only: the menu and the island each draw it
/// their own way (CLAUDE.md rule 2), and this is the one place the words live.
///
/// Two different empties. Nothing running after a day of work is ordinary and needs
/// one line. Nothing running on a fresh install is the moment a new user decides
/// whether AgentBar works at all — and the usual reason for it is that every session
/// they have open started before the hooks existed, which nothing on screen would
/// otherwise tell them.
public static class EmptyState
{
    public static string Title(bool firstRun) => firstRun ? "Waiting for your first session" : "No active sessions";

    public static string? Hint(bool firstRun) => firstRun
        ? "Start a new one in any agent you have — sessions already open began before AgentBar was watching."
        : null;

    /// No session has ever ended on this PC: `history.jsonl` is written as sessions
    /// finish, so an absent or empty file means none has.
    public static bool FirstRun(string? historyFile = null)
    {
        var path = historyFile ?? Home.AgentBarHome.PathOf("history.jsonl");
        try { return !File.Exists(path) || new FileInfo(path).Length == 0; }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }
}
