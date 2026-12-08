using System.Globalization;
using System.Text;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Extras;

/// `agentbar://` — the way PowerToys Run, a Stream Deck, a shortcut on the desktop and a
/// PowerShell script drive AgentBar without a keystroke of their own. Registered per
/// user under `HKCU\Software\Classes\agentbar`.
///
/// **Any web page can open one of these links.** A browser asks once before it hands a
/// scheme to an app, people tick "Always allow", and from then on a hidden iframe on a
/// page somebody was sent can fire `agentbar://…` as often as it likes. So the scheme is
/// built from what such a page may be allowed to do, not from what a script author would
/// find convenient:
///
/// - It **shows** things: a window, a page of Settings, the launcher, the session that is
///   waiting. Every one of those is something the person could have clicked their way
///   to, and every one of them waits for the person.
/// - It **never** approves, denies, answers a question, defers, writes or edits a rule,
///   changes a setting, or runs a command. There is no host for any of that, and the
///   parser's job is to make sure there never quietly becomes one: anything it does not
///   recognise exactly is `null`, and `null` does nothing at all. Rule 3 — AgentBar
///   answers nothing by itself — would mean little if a link could answer on the
///   person's behalf.
/// - `new-task` is the one that comes closest, and it stops short on purpose: it opens
///   the launcher **filled in**, and the person still presses Return. A link that could
///   start an agent in a directory of its choosing with a prompt of its choosing is a
///   link that runs code on this PC. The launcher also says that what is in it came from
///   a link, so a prompt nobody typed is read before it is sent.
///
/// A malformed or unknown URL is dropped with one log line and nothing on screen. A beep
/// or a dialog would be a way for a web page to make this PC beep or throw up dialogs,
/// which is its own small attack.
public sealed class URLCommands
{
    /// What a link may ask for. All of them "show me", none of them "do it". A case
    /// added here is a case any web page can reach — see the top of this file first.
    public abstract record Command
    {
        /// The session that most needs you, or a named one. `null` means "pick".
        public sealed record Focus(string? Session) : Command;
        /// The launcher, filled in, waiting for Return.
        public sealed record NewTask(Prefill Prefill) : Command;
        /// Settings, on a page when one is named.
        public sealed record Settings(string? Page) : Command;
        public sealed record Welcome : Command;
        /// The recap: `agentbar://day`, `week` or `month`. Opens it, nothing more.
        public sealed record Recap(RecapRange Range) : Command;
        /// AgentBar Wrapped, the year: `agentbar://year`. Opens Your Day on it.
        public sealed record Wrapped : Command;
    }

    public enum RecapRange { Today, Week, Month }

    /// What a link may put in the launcher. Every field is optional: a link that names
    /// only a prompt leaves the project and agent to the launcher's own defaults.
    public sealed record Prefill(string? Cwd = null, string? Agent = null, string? Prompt = null);

    public const string Scheme = "agentbar";

    /// Longer than anybody types into a one-line launcher, and short enough that a link
    /// cannot hide a second screenful behind the first. A prompt over it refuses the
    /// whole link rather than being cut: a prompt cut in half is a different prompt.
    public const int MaxPrompt = 2_000;
    /// The same ceiling the hooks cut an id to, with room to spare.
    public const int MaxSessionId = 128;
    /// A path no real checkout reaches, and a bound on how much a link can make the file
    /// system look at.
    public const int MaxPath = 1_024;

    /// The Settings pages a link may name, as the Settings window spells them
    /// (`SettingsPages.Raw`): the sidebar's own list, so a page added there is linkable and
    /// a link never names one the window does not have. Your Day's page is in the sidebar
    /// only once something contributes it, so a link may not name it.
    public static IReadOnlySet<string> SettingsPages { get; set; } = new HashSet<string>(
        global::AgentBar.Core.Settings.SettingsPages.Visible(yourDayContributed: false)
            .Select(global::AgentBar.Core.Settings.SettingsPages.Raw),
        StringComparer.Ordinal);

    // MARK: - Parsing (pure)

    /// URL → command, or `null` for anything that is not exactly one of the commands.
    ///
    /// Strict in the ways that matter and nowhere else: the scheme and the host must be
    /// ours, there is no user, password, port or fragment, a path appears only where a
    /// page is named, and a query key appears at most once. Keys a command does not read
    /// are ignored rather than refused, because none of them can do anything — there is
    /// no `approve=1` to honour, so there is nothing to guard against in seeing one.
    ///
    /// Parsed by hand rather than by `System.Uri`, which unescapes and canonicalises a
    /// custom scheme's host in ways that differ by .NET version; this has to read the
    /// same on every machine.
    public static Command? Parse(string? url, Func<string, bool>? isDirectory = null)
    {
        isDirectory ??= IsExistingDirectory;
        if (url is null) return null;
        var colon = url.IndexOf(':');
        if (colon <= 0 || !url[..colon].Equals(Scheme, StringComparison.OrdinalIgnoreCase)) return null;
        var rest = url[(colon + 1)..];
        if (!rest.StartsWith("//", StringComparison.Ordinal) || rest.Contains('#')) return null;
        rest = rest[2..];
        var authorityEnd = rest.IndexOfAny(new[] { '/', '?' });
        var authority = authorityEnd < 0 ? rest : rest[..authorityEnd];
        rest = authorityEnd < 0 ? "" : rest[authorityEnd..];
        // No user, password or port: `@` and `:` have no place in our host.
        if (authority.Length == 0 || authority.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '-'))) return null;
        var host = authority.ToLowerInvariant();

        var q = rest.IndexOf('?');
        var rawPath = q < 0 ? rest : rest[..q];
        var rawQuery = q < 0 ? null : rest[(q + 1)..];

        // Duplicate keys are refused, not resolved: which of two `cwd`s wins is exactly
        // the kind of question an attacker gets to pick the answer to.
        var query = new Dictionary<string, string>(StringComparer.Ordinal);
        if (rawQuery is not null)
        {
            foreach (var item in rawQuery.Split('&'))
            {
                if (item.Length == 0) continue;
                var eq = item.IndexOf('=');
                if (Decode(eq < 0 ? item : item[..eq]) is not { } name) return null;
                if (Decode(eq < 0 ? "" : item[(eq + 1)..]) is not { } value) return null;
                if (!query.TryAdd(name, value)) return null;
            }
        }
        // `agentbar://focus/` is the same link as `agentbar://focus`; anything longer is a
        // path, and only Settings has a use for one.
        if (Decode(rawPath) is not { } decodedPath) return null;
        var path = decodedPath.Split('/', StringSplitOptions.RemoveEmptyEntries);

        switch (host)
        {
            case "focus":
                if (path.Length != 0) return null;
                if (!query.TryGetValue("session", out var rawId)) return new Command.Focus(null);
                return SessionId(rawId) is { } id ? new Command.Focus(id) : null;

            case "new-task":
                if (path.Length != 0) return null;
                string? cwd = null, agent = null, prompt = null;
                if (query.TryGetValue("cwd", out var rawCwd) && (cwd = Directory(rawCwd, isDirectory)) is null) return null;
                if (query.TryGetValue("agent", out var rawAgent) && (agent = AgentId(rawAgent)) is null) return null;
                if (query.TryGetValue("prompt", out var rawPrompt) && (prompt = Prompt(rawPrompt)) is null) return null;
                return new Command.NewTask(new Prefill(cwd, agent, prompt));

            case "settings":
                return path.Length switch
                {
                    0 => new Command.Settings(null),
                    1 when SettingsPages.Contains(path[0].ToLowerInvariant()) => new Command.Settings(path[0].ToLowerInvariant()),
                    _ => null,
                };

            case "day" or "week" or "month":
                if (path.Length != 0) return null;
                return new Command.Recap(host == "day" ? RecapRange.Today : host == "week" ? RecapRange.Week : RecapRange.Month);

            case "year":
                return path.Length == 0 ? new Command.Wrapped() : null;

            // The window the menu calls Appearance, by either name.
            case "welcome" or "appearance":
                return path.Length == 0 ? new Command.Welcome() : null;

            default:
                // `approve`, `deny`, `answer`, `rule`, `run`, `set`, `awake` — and everything
                // else anybody thinks of. There is no host that decides anything.
                return null;
        }
    }

    /// Strict percent-decoding: `%` must be followed by two hex digits and the bytes must
    /// be UTF-8. `+` is a plus, as in the URL standard's query (not a form post).
    public static string? Decode(string s)
    {
        if (!s.Contains('%')) return s;
        var bytes = new List<byte>(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '%')
            {
                if (i + 2 >= s.Length || !byte.TryParse(s.AsSpan(i + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var b))
                    return null;
                bytes.Add(b);
                i += 2;
            }
            else bytes.AddRange(Encoding.UTF8.GetBytes(c.ToString()));
        }
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes.ToArray()); }
        catch (DecoderFallbackException) { return null; }
    }

    /// A session id is only ever compared against the ids of rows on screen, so it cannot
    /// reach anything by itself — but it is still kept to the characters the writers use,
    /// so a link cannot carry a path or a control character into a log line.
    public static string? SessionId(string raw) =>
        raw.Length > 0 && raw.Length <= MaxSessionId && raw.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':')
            ? raw : null;

    /// Agent ids are the table's own (`claude`, `codex`, …). An id that is well formed
    /// but not installed is dropped later, by the launcher, which knows what is installed.
    public static string? AgentId(string raw)
    {
        var id = raw.ToLowerInvariant();
        return id.Length > 0 && id.Length <= 32 && id.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-') ? id : null;
    }

    /// An absolute path to a directory that exists, spelled plainly: `C:\Users\me\app`.
    ///
    /// Plainly means a drive letter, no `.` or `..` component, no doubled separator, and
    /// nothing Windows would read differently from how it reads: a link has no business
    /// naming `C:\Users\you\project\..\..\..`, even though it resolves, because what the
    /// launcher shows the person should be where the agent will actually start. So a
    /// component ending in a dot or a space is refused too (Windows drops those
    /// silently), as are `<>:"|?*` and control characters. A UNC path (`\\server\share`)
    /// is refused outright: merely checking that it exists would make this PC reach out
    /// to a host the link chose, and send it the person's credentials. `~` and `%VAR%`
    /// are not expanded — expanding them is a guess about whose. `/` is read as `\`, and a
    /// trailing separator is dropped so the same folder is the same string.
    public static string? Directory(string raw, Func<string, bool> isDirectory)
    {
        if (raw.Length < 3 || raw.Length > MaxPath || raw.Any(char.IsControl)) return null;
        var path = raw.Replace('/', '\\');
        if (!char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\') return null;
        var components = path[3..].Split('\\');
        for (var i = 0; i < components.Length; i++)
        {
            var c = components[i];
            if (c.Length == 0)
            {
                // Only the empty one after a trailing separator (or the bare root).
                if (i != components.Length - 1) return null;
                continue;
            }
            if (c is "." or ".." || c.EndsWith('.') || c.EndsWith(' ')) return null;
            if (c.IndexOfAny(new[] { '<', '>', ':', '"', '|', '?', '*' }) >= 0) return null;
        }
        path = char.ToUpperInvariant(path[0]) + path[1..];
        while (path.Length > 3 && path.EndsWith('\\')) path = path[..^1];
        return isDirectory(path) ? path : null;
    }

    /// The prompt as the launcher's field will show it.
    ///
    /// Control characters become spaces — the field is one line, and a newline in it
    /// would hide everything after it. Invisible format characters (right-to-left
    /// overrides, zero-width joiners) are removed outright: they are how a string is made
    /// to *read* differently from what it *says*, and the one thing the person has to go
    /// on before pressing Return is what it reads. Nothing here tries to judge the
    /// content; `javascript:` or `rm -rf` in a prompt are just words in a text field, and
    /// the launcher never hands them to a shell except as one quoted argument.
    public static string? Prompt(string raw)
    {
        var runes = raw.EnumerateRunes().ToList();
        if (runes.Count > MaxPrompt) return null;
        var sb = new StringBuilder(raw.Length);
        foreach (var r in runes)
        {
            var cat = Rune.GetUnicodeCategory(r);
            if (cat == UnicodeCategory.Control) { sb.Append(' '); continue; }
            if (cat == UnicodeCategory.Format) continue;
            sb.Append(r.ToString());
        }
        var text = sb.ToString().Trim(' ', '\t');
        // Any web page can open a link. A prompt that is an option to the agent's CLI is
        // not one a link gets to fill in.
        return text.Length == 0 || text.StartsWith('-') ? null : text;
    }

    public static bool IsExistingDirectory(string path)
    {
        try { return System.IO.Directory.Exists(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    // MARK: - Choosing a session (pure)

    /// The session that most needs you: one waiting on a permission, then one asking a
    /// question, then whichever working session moved last. A finished or idle session is
    /// never "the one that needs you" — a link that jumps to yesterday's terminal is a
    /// link that did nothing useful and moved your focus.
    public static Session? MostNeeded(IReadOnlyList<Session> sessions) =>
        Linkable(sessions)
            .Where(s => s.State is SessionState.Permission or SessionState.Question || s.State.IsWorking())
            .OrderByDescending(Rank).ThenByDescending(s => s.Ts)
            .FirstOrDefault();

    /// What a link may jump to: local sessions only. Focusing a cloud row opens its `url`
    /// — a string whoever wrote the row chose, a remote host over ssh included — so a link
    /// that could reach one is a link that launches things.
    public static List<Session> Linkable(IReadOnlyList<Session> sessions) =>
        sessions.Where(s => s.Entrypoint != "cloud").ToList();

    private static int Rank(Session s) => s.State switch
    {
        SessionState.Permission => 2,
        SessionState.Question => 1,
        _ => 0,
    };

    // MARK: - Dispatching

    /// What a command opens. Every member shows something and waits for the person.
    public interface ITarget
    {
        /// A row click without its hand-off (`AgentActions.Focus` with no requests).
        void Focus(Session session);
        void ShowLauncher(Prefill prefill);
        void ShowSettings(string? page);
        void ShowWelcome();
        void ShowRecap(RecapRange range);
        void ShowWrapped();
    }

    private readonly ITarget _target;
    private readonly Action<string> _log;
    private Command? _pending;
    private bool _ready;

    /// The same poll every surface reads.
    public Func<IReadOnlyList<Session>> Sessions { get; set; } = () => Array.Empty<Session>();
    public Func<string, bool> IsDirectory { get; set; } = IsExistingDirectory;

    public URLCommands(ITarget target, Action<string>? log = null)
    {
        _target = target;
        _log = log ?? (_ => { });
    }

    /// A link that launched the app arrives before the first poll has read `state.d`,
    /// when "the session that needs you" is nobody. It is held — one of them, the latest —
    /// until the stores are live. Called once the first poll has landed.
    public void StoresReady()
    {
        if (_ready) return;
        _ready = true;
        if (_pending is { } command)
        {
            _pending = null;
            Run(command);
        }
    }

    /// Everything the app was handed on its command line or by a second instance. A string
    /// that is not a command is logged and forgotten.
    public void Handle(IEnumerable<string> urls)
    {
        foreach (var url in urls)
        {
            if (Parse(url, IsDirectory) is not { } command)
            {
                // The scheme only, never the rest: a query can carry a prompt, and a prompt
                // is somebody's words, not the log's.
                var colon = url.IndexOf(':');
                _log($"AgentBar: ignored an unrecognised {(colon > 0 && colon < 20 ? url[..colon] : "")}: link");
                continue;
            }
            if (!_ready) { _pending = command; continue; }
            Run(command);
        }
    }

    /// Whether an argument looks like one of ours at all (so the app can tell a link from
    /// a flag on its command line).
    public static bool LooksLikeLink(string arg) => arg.StartsWith(Scheme + ":", StringComparison.OrdinalIgnoreCase);

    private void Run(Command command)
    {
        switch (command)
        {
            case Command.Focus f:
                var all = Linkable(Sessions());
                var target = f.Session is { } id ? all.FirstOrDefault(s => s.Id == id) : MostNeeded(all);
                // A row click without its hand-off. A click hands a waiting prompt back to
                // its terminal (`defer`); a link does not, because any web page can open
                // one, and a link must not move a pending decision anywhere — the card
                // stays on the island, answerable, and the terminal comes forward.
                if (target is not null) _target.Focus(target);
                break;
            case Command.NewTask n: _target.ShowLauncher(n.Prefill); break;
            case Command.Settings s: _target.ShowSettings(s.Page); break;
            case Command.Welcome: _target.ShowWelcome(); break;
            case Command.Recap r: _target.ShowRecap(r.Range); break;
            case Command.Wrapped: _target.ShowWrapped(); break;
        }
    }
}
