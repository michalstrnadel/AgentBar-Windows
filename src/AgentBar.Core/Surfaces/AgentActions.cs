using AgentBar.Core.Agents;
using AgentBar.Core.Requests;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Surfaces;

/// One approval decision: the request, what was chosen, and the session it belongs to.
/// `Behavior` is "allow" | "always" | "deny" | "defer". `Note` is what to do instead,
/// typed next to Deny, ignored on every other verb. `Via` is where the person answered,
/// for the ledger: "app" for every surface on this PC, "phone" for a tap in ntfy.
public sealed record ApprovalAction(ApprovalRequest Request, string Behavior, Session Session,
                                    string? Note = null, string Via = "app");

/// What the actions need from the machine — everything Win32 lives behind it, in the
/// app project (`WindowsSurfacePlatform`), so the decisions here run in tests.
public interface ISurfacePlatform
{
    /// Open an agent: its app, the preferred terminal for a CLI-only one, or its URL.
    void OpenAgent(Agent agent, IReadOnlyList<Session> sessions);
    /// Open a URL that `AgentActions.OpenableCloudUrl` already allowed.
    void OpenUrl(string url);
    /// Where a session lives, brought forward (`TerminalFocus`). `done` runs on the UI
    /// thread with the name of the app now showing the session's own tab in front — null
    /// unless that was verified, and only a non-null answer makes it safe to type.
    void FocusSession(Session session, Action<string?>? done = null);
    bool CanTargetTab(string termProgram);
    /// Whether keystrokes may be sent at all. Windows asks no permission for SendInput;
    /// what it refuses (an elevated window from a normal one) is checked per send.
    bool KeystrokeTrusted { get; }
    void RequestKeystrokeAccess();
    /// Bring the session's window forward and send `keys` into it, only while that
    /// window is the foreground one (`KeystrokeGate`). `landedIn` as from `FocusSession`.
    void SendKeystrokes(Session session, IReadOnlyList<ushort> keys, string? landedIn = null);
    void Log(string message);
}

/// Everything a session row can do, independent of the surface that hosts it. The tray
/// menu's handlers and the island's button callbacks both land here, so a click behaves
/// identically wherever it came from — **the one path every answer goes through**.
public sealed class AgentActions
{
    /// The app's instance, wired at startup. Tests build their own.
    public static AgentActions Shared { get; set; } = new(new NullPlatform());

    private readonly ISurfacePlatform _platform;
    private readonly string? _answersDir;

    /// The live session set. The preferred terminal is guessed from the most recent
    /// session, so the actions need a view of it without owning a store.
    public Func<IReadOnlyList<Session>> CurrentSessions { get; set; } = () => Array.Empty<Session>();

    /// The plan dialog's "2. manually approve edits": virtual key '2'.
    public const ushort PlanApproveKey = 0x32;

    public AgentActions(ISurfacePlatform platform, string? answersDir = null)
    {
        _platform = platform;
        _answersDir = answersDir;
    }

    public ISurfacePlatform Platform => _platform;

    public void Open(Agent agent) => _platform.OpenAgent(agent, CurrentSessions());

    /// Any state file in `.agentbar\state.d` can name a `url`, and the protocol invites
    /// third-party writers — so a row click must not become "open whatever handler this
    /// scheme names". A list of what may open, not of what may not: the web, and the
    /// vendors whose cloud rows link into their app. A denylist was always one scheme
    /// short.
    public static readonly IReadOnlySet<string> OpenableUrlSchemes =
        new HashSet<string> { "https", "http", "ssh", "cursor", "devin", "codex", "vscode" };

    public static bool OpenableCloudUrl(string? url)
    {
        if (string.IsNullOrEmpty(url)) return false;
        var colon = url.IndexOf(':');
        if (colon <= 0) return false;
        var scheme = url[..colon].ToLowerInvariant();
        // A scheme is letters, digits, + - . after a letter; anything else is a path.
        if (!char.IsAsciiLetter(scheme[0]) || scheme.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.')))
            return false;
        return OpenableUrlSchemes.Contains(scheme);
    }

    /// A row click: jump to wherever the session actually lives. A session waiting on us
    /// is released to its own prompt first, or the user lands on a spinner with the hook
    /// still blocked. (A question's wizard is already on screen, but deferring still
    /// retires the island card — answered where the user is going.)
    public void Focus(Session s, IReadOnlyList<ApprovalRequest> requests)
    {
        // The demo has no terminal; its card is where it is answered.
        if (Seams.Demo.IsDemo(s)) return;
        // A cloud session lives at a URL: there is no blocked hook to release.
        if (s.Entrypoint != "cloud" && s.State.WaitsOnHuman()
            && requests.FirstOrDefault(r => r.SessionId == s.Id) is { } r)
        {
            ReportFailedAnswer(AnswerWriter.Write("defer", r, answersDir: _answersDir));
        }
        BringForward(s);
    }

    /// Where a session lives, brought to the front — and nothing else. No defer is
    /// written, so a request it is waiting on stays waiting on the island and in the
    /// menu. What a click on a Collision Radar line does: it points at the *other*
    /// session, and must not answer it on the way.
    public void BringForward(Session s)
    {
        if (Seams.Demo.IsDemo(s)) return;
        if (s.Entrypoint == "cloud")
        {
            if (OpenableCloudUrl(s.Url)) _platform.OpenUrl(s.Url);
            else Seams.Sounds.Beep(); // no url, or one we refuse to open — nowhere to go
            return;
        }
        switch (s.Entrypoint)
        {
            case "claude-desktop": Open(Agent.ById("claude")); break;
            case "antigravity-app": Open(Agent.ById("antigravity")); break;
            default: _platform.FocusSession(s); break;
        }
    }

    /// Allow / Always / Deny / defer from an inline button strip. False means the answer
    /// never reached disk: the request is still pending and still answerable.
    public bool Answer(ApprovalAction a)
    {
        // The "Try an approval" demo: no hook waits on it, so nothing is written — not
        // an answer file, not a ledger row. It only learns how it was answered.
        if (Seams.Demo.IsDemo(a.Request))
        {
            Seams.Demo.Finish(a.Behavior);
            return Ack(true);
        }
        // A plan cannot be approved through the hook — Claude Code ignores a hook allow
        // at the plan dialog (the approval also picks the next permission mode). Approve
        // by answering the dialog itself: focus the session's exact tab and select "2.
        // manually approve edits".
        if (a.Request.IsPlanRequest && a.Behavior is "allow" or "always")
        {
            // Typing "2" is only safe when the session's OWN tab is the one in front. A
            // desktop session keeps its dialog inside the Claude app, and no Windows host
            // can aim a tab (`TerminalFocusRules`) — hand over rather than type blind.
            if (a.Session.Entrypoint == "claude-desktop" || !_platform.CanTargetTab(a.Session.TermProgram))
            {
                if (!ReportFailedAnswer(AnswerWriter.Write("defer", a.Request, answersDir: _answersDir))) return false;
                if (a.Session.Entrypoint == "claude-desktop") Open(a.Session.Agent);
                else _platform.FocusSession(a.Session);
                return true;
            }
            if (!_platform.KeystrokeTrusted)
            {
                _platform.RequestKeystrokeAccess();
                return false;
            }
            // Only after the tab select actually reports a hit.
            _platform.FocusSession(a.Session, landedIn =>
            {
                if (landedIn is null)
                {
                    // The tab didn't match: the user is already looking at the terminal —
                    // let them answer the dialog themselves rather than type into it.
                    ReportFailedAnswer(AnswerWriter.Write("defer", a.Request, answersDir: _answersDir));
                    return;
                }
                _platform.SendKeystrokes(a.Session, new[] { PlanApproveKey }, landedIn);
            });
            return Ack(true);
        }
        switch (a.Behavior)
        {
            case "always":
                return Ack(Remember("always", a, ReportFailedAnswer(
                    AnswerWriter.Write("always", a.Request, a.Request.RuleSuggestion, answersDir: _answersDir))));
            case "defer":
                // Hand off only once the hook can actually see the answer, or the user
                // arrives at a prompt that never reappears.
                if (!Remember("defer", a, ReportFailedAnswer(AnswerWriter.Write("defer", a.Request, answersDir: _answersDir))))
                    return false;
                // The prompt is about to reappear where the session lives: bring it forward.
                if (a.Session.Entrypoint == "claude-desktop") Open(a.Session.Agent);
                else _platform.FocusSession(a.Session);
                return true;
            default:
                return Ack(Remember(a.Behavior, a, ReportFailedAnswer(
                    AnswerWriter.Write(a.Behavior, a.Request, message: a.Note, answersDir: _answersDir))));
        }
    }

    /// Writes the decision to the ledger, but **only once it actually reached disk** — a
    /// click that failed is not something you did, and counting it would make "allowed
    /// 23× here" include prompts that went on to time out in the terminal.
    ///
    /// The plan branch above is deliberately not on this path: approving a plan is a
    /// keystroke into a terminal, and nothing here learns what the terminal made of it.
    private static bool Remember(string decision, ApprovalAction a, bool written)
    {
        if (written) Seams.Ledger.Record(decision, a.Request, a.Session, a.Via);
        return written;
    }

    /// Chosen option labels for a pending question, one list per question. False means
    /// the answer never reached disk — the card stays answerable.
    public bool AnswerQuestion(IReadOnlyList<IReadOnlyList<string>> labels, ApprovalRequest request)
    {
        var written = ReportFailedAnswer(AnswerWriter.WriteAnswer(labels, request, _answersDir));
        if (written)
        {
            // A question has no session in hand here, and needs none: what the day wants
            // from it is how long the agent waited for an answer.
            Seams.Ledger.Record("answer", request, CurrentSessions().FirstOrDefault(s => s.Id == request.SessionId), "app");
        }
        return Ack(written);
    }

    /// A dropped answer has no surface of its own — the row just stays pending — so the
    /// beep is the only cue that the click didn't land.
    public static bool ReportFailedAnswer(bool written)
    {
        if (!written) Seams.Sounds.Beep();
        return written;
    }

    /// The tiny confirm tick for a decision that actually reached disk. Defer is a
    /// hand-off, not a decision — it stays silent.
    public static bool Ack(bool written)
    {
        if (written) Seams.Sounds.PlayAck();
        return written;
    }

    /// Whether a keystroke may be aimed at this session at all.
    ///
    /// A keystroke lands in a terminal **on this machine**. A row carrying `entrypoint:
    /// "cloud"` describes a run on somebody else's, so there is no window to aim at and
    /// the keys would go to whatever window happens to be in front — with `ApproveKeys`
    /// that is a Return typed into a stranger's prompt. The protocol lets **anybody**
    /// write a row, so the poller's own discipline is not the place to rely on.
    public static bool MayKeystroke(Session session) =>
        session.Entrypoint != "cloud" && session.Agent.ApproveKeys is not null;

    /// The inline strip on keystroke-backed permission rows (Antigravity, Codex, Copilot).
    public void Keystroke(string behavior, Session session)
    {
        switch (behavior)
        {
            case "allow":
                if (!MayKeystroke(session) || session.Agent.ApproveKeys is not { } keys) return;
                if (!_platform.KeystrokeTrusted)
                {
                    _platform.RequestKeystrokeAccess();
                    return;
                }
                // Same discipline the plan approval follows: when the host can be aimed
                // at a single tab, wait for the match before typing. A desktop Antigravity
                // session has no tab to aim, and no Windows host exposes one — those keep
                // the window-level path, which is what "sends keystroke" has always promised.
                if (session.Entrypoint == "antigravity-app" || !_platform.CanTargetTab(session.TermProgram))
                {
                    _platform.SendKeystrokes(session, keys);
                    return;
                }
                _platform.FocusSession(session, landedIn =>
                {
                    if (landedIn is null)
                    {
                        _platform.Log("AgentBar: session tab not found; approval keystroke not sent");
                        return;
                    }
                    _platform.SendKeystrokes(session, keys, landedIn);
                });
                break;
            case "grant":
                _platform.RequestKeystrokeAccess();
                break;
            default: // "open" — jump to the prompt and answer there
                if (session.Entrypoint == "antigravity-app") Open(session.Agent);
                else _platform.FocusSession(session);
                break;
        }
    }

    private sealed class NullPlatform : ISurfacePlatform
    {
        public void OpenAgent(Agent agent, IReadOnlyList<Session> sessions) { }
        public void OpenUrl(string url) { }
        public void FocusSession(Session session, Action<string?>? done = null) => done?.Invoke(null);
        public bool CanTargetTab(string termProgram) => false;
        public bool KeystrokeTrusted => false;
        public void RequestKeystrokeAccess() { }
        public void SendKeystrokes(Session session, IReadOnlyList<ushort> keys, string? landedIn = null) { }
        public void Log(string message) { }
    }
}
