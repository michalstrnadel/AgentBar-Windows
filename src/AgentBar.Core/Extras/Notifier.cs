using AgentBar.Core.Agents;
using AgentBar.Core.Games;
using AgentBar.Core.Requests;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;

namespace AgentBar.Core.Extras;

/// Native Windows notifications (toasts), with Allow and Deny on the toast itself.
///
/// This is a deliberate, narrow exception to rule 2 ("nothing that unfolds over the
/// screen on its own"), and it earns it twice over. It is **off by default and stays
/// off** until the user turns it on, like sounds — a status app must not start
/// interrupting people after an update. And the surface belongs to Windows: AgentBar
/// draws nothing of its own, it hands the system a toast and the system decides where
/// and whether to show it, under the user's own Focus Assist / Do Not Disturb rules.
///
/// What made it worth building was the display picker. Pin the island to one screen and
/// work on another and there is no longer anywhere a pending approval can appear — the
/// hole is new, and this is what fills it.
///
/// The buttons land in exactly the seam the menu, the island and the global hotkey
/// already use: `AgentActions.Answer(new ApprovalAction(...))`. No fourth code path.
///
/// Everything that decides lives here, in Core, against a sink (`IToastSink`) the app
/// implements with the WinRT toast API — so what earns a toast is tested on any OS.
public sealed record NotifierEvent(string Id, NotifierEvent.Kinds Kind, string Title, string Body,
                                   string SessionId, string RequestIdentity = "")
{
    public enum Kinds { Approval, Question, Failed, Quiet, Collision }

    /// The kind as the toast's launch arguments carry it.
    public string KindRaw => Kind.ToString().ToLowerInvariant();
}

/// What the app's toast layer does on Core's behalf. `Post` replaces a toast with the
/// same id; `Withdraw` takes toasts down by id.
public interface IToastSink
{
    void Post(NotifierEvent e);
    void Withdraw(IReadOnlyCollection<string> ids);
}

/// One press on a toast, as the toast layer received it. `Action` is "allow", "deny",
/// "denyNote" or "" for a click on the toast's body.
public sealed record ToastResponse(string Action, string Kind, string RequestId, string SessionId,
                                   string RequestIdentity, string? Note = null)
{
    public const string Allow = "allow";
    public const string Deny = "deny";
    public const string DenyNote = "denyNote";

    /// The `launch` / `arguments` string a toast and its buttons carry: query-string
    /// shaped, each value escaped, so a session id or a note cannot smuggle a field.
    public static string Encode(string action, NotifierEvent e) => string.Join("&",
        Pair("action", action), Pair("kind", e.KindRaw), Pair("requestId", e.Id),
        Pair("sessionId", e.SessionId), Pair("requestIdentity", e.RequestIdentity));

    private static string Pair(string k, string v) => k + "=" + Uri.EscapeDataString(v);

    /// The arguments back. Anything malformed is a body click that answers nothing.
    public static ToastResponse Decode(string? arguments, string? note = null)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in (arguments ?? "").Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            string value;
            try { value = Uri.UnescapeDataString(part[(eq + 1)..]); }
            catch (UriFormatException) { continue; }
            map.TryAdd(part[..eq], value);
        }
        string Get(string k) => map.TryGetValue(k, out var v) ? v : "";
        var action = Get("action");
        if (action is not (Allow or Deny or DenyNote)) action = "";
        return new ToastResponse(action, Get("kind"), Get("requestId"), Get("sessionId"), Get("requestIdentity"),
                                 action == DenyNote ? note : null);
    }
}

/// The pure half: what deserves a toast, from plain values. No clock, no prefs, no
/// toast API — everything here is tested.
public static class NotifierRules
{
    /// Approvals and questions, keyed by the request's file name so the toast can be
    /// taken back down when the request goes away.
    ///
    /// Questions get no buttons: their answer is a choice from a list or free text,
    /// which a two-button toast cannot express — clicking one jumps to the session.
    /// `shown` is the identity each toast was posted for. A file name that comes back
    /// holding a different request is a new request, and it is announced — posted
    /// under the same id, so it replaces the stale toast instead of leaving the old
    /// command on screen and the new one unheard.
    public static (List<NotifierEvent> Post, List<string> Withdraw) RequestEvents(
        IReadOnlySet<string> previous, IReadOnlyList<ApprovalRequest> requests, IReadOnlyList<Session> sessions,
        bool enabled, IReadOnlyDictionary<string, string>? shown = null)
    {
        if (!enabled) return (new List<NotifierEvent>(), previous.ToList());
        shown ??= new Dictionary<string, string>();
        var live = requests.Select(r => r.FileName).ToHashSet(StringComparer.Ordinal);
        var post = requests
            .Where(r => !previous.Contains(r.FileName)
                        || (shown.TryGetValue(r.FileName, out var was) && was != r.Identity))
            .Select(r =>
            {
                // The project names the work; the agent names it when there is no project
                // yet, and the request carries its own agent id — a request can arrive
                // before the session row it belongs to.
                var project = sessions.FirstOrDefault(s => s.Id == r.SessionId)?.Project ?? "";
                var who = project.Length == 0 ? r.Agent.Name : project;
                return r.Questions is not null
                    ? new NotifierEvent(r.FileName, NotifierEvent.Kinds.Question, $"{who} is asking", r.Display,
                                        r.SessionId, r.Identity)
                    : new NotifierEvent(r.FileName, NotifierEvent.Kinds.Approval, $"{who} needs approval", r.Display,
                                        r.SessionId, r.Identity);
            })
            .ToList();
        return (post, previous.Where(p => !live.Contains(p)).ToList());
    }

    /// Turns that ended badly. Edge-detected against the previous tick, the way
    /// `SoundCenter` does it, so a row sitting in `error` notifies once.
    ///
    /// Only `error`, deliberately. A successful turn ending is the single most frequent
    /// event AgentBar sees and it wants nothing from you; a failed one is rare and is
    /// the reason you would go and look.
    ///
    /// `Decayed` rows are skipped: a watchdog guessing that a quiet session is over is
    /// not the agent saying it failed, and a toast claiming otherwise would be inventing
    /// an outcome.
    public static List<NotifierEvent> FailureEvents(IReadOnlyDictionary<string, SessionState> previous,
                                                    IReadOnlyList<Session> sessions, bool enabled)
    {
        if (!enabled) return new List<NotifierEvent>();
        var outp = new List<NotifierEvent>();
        foreach (var s in sessions)
        {
            if (!s.Started || s.Decayed || s.State != SessionState.Error) continue;
            if (previous.TryGetValue(s.Id, out var was) && was == SessionState.Error) continue;
            // The display name, not the raw id — "claude failed" is a log line, not a
            // notification. Matches what `RequestEvents` above already does.
            var who = s.Project.Length == 0 ? s.Agent.Name : s.Project;
            outp.Add(new NotifierEvent($"error:{s.Id}:{(long)s.Ts}", NotifierEvent.Kinds.Failed, $"{who} failed",
                                       s.Label.Length == 0 ? "The turn ended with an error." : s.Label, s.Id));
        }
        return outp;
    }

    /// File collisions that **began** while nobody was at the keyboard. `previous` is
    /// every pair key seen on the last pass, posted or not: a collision that started
    /// while you were looking is on the row already and is never announced later just
    /// because you then walked away. Keys that are gone drop out, so a pair that parts
    /// and collides again is a new collision. Tree overlaps are never announced — same
    /// checkout is not yet same file.
    public static (List<NotifierEvent> Post, HashSet<string> Seen) CollisionEvents(
        IReadOnlySet<string> previous, IReadOnlyList<Session> sessions, bool away, bool enabled)
    {
        var pairs = Collisions.Pairs(sessions);
        var seen = pairs.Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
        if (!enabled || !away) return (new List<NotifierEvent>(), seen);
        var post = pairs.Where(p => !previous.Contains(p.Key)).Select(p =>
        {
            // The later editor first: it may have written over the other.
            var (later, earlier) = (p.Later, p.Earlier);
            var file = Launcher.LastComponent(p.Path);
            var who = later.AgentId == earlier.AgentId && later.AgentName == earlier.AgentName
                ? $"Two {later.Agent.Name} sessions" : $"{later.Agent.Name} and {earlier.Agent.Name}";
            var projects = new[] { later.Project, earlier.Project }.Where(x => x.Length > 0).Distinct().ToList();
            return new NotifierEvent($"collision:{p.Key}", NotifierEvent.Kinds.Collision,
                                     $"{who} are both editing {file}",
                                     (projects.Count == 0 ? "" : string.Join(" · ", projects) + " — ")
                                     + "while you were away. Whichever writes last wins.",
                                     later.Id);
        }).ToList();
        return (post, seen);
    }

    /// One burst of work: from the moment something started running until everything
    /// has stopped and stayed stopped.
    ///
    /// The unit is deliberately not the session. Sessions finish constantly — every
    /// turn, in Claude's case — and none of those endings is news. A *burst* ending is:
    /// you set some agents going, and now there is nothing left running.
    public readonly record struct Burst(double StartedAt = 0, double? QuietSince = null, bool Announced = false);

    /// How long everything must stay stopped, and how long the human must have been
    /// away, before the day is called quiet. Two minutes is long enough that reading an
    /// agent's output does not end the burst, and short enough to still be news.
    public const double QuietSettle = 120;

    /// Returns the next burst state and, when this is the tick that earns one, the
    /// window the toast should summarise.
    ///
    /// `inputIdle` is seconds since the human last touched the PC. It is the difference
    /// between a notification and an interruption: if you are at the keyboard, the
    /// island and the tray have been telling you this all along, and a toast is just
    /// noise on top. Being away — or locked — is what makes the same fact worth saying
    /// out loud.
    public static (Burst Next, (double Since, double Until)? Announce) QuietStep(
        Burst prev, IReadOnlyList<Session> sessions, double now, double inputIdle, bool locked, bool enabled,
        double settle = QuietSettle, bool requireAway = true)
    {
        // Busy is "not finished", so a session parked on `permission` or `question`
        // holds the burst open. Something waiting on you is not a day's work over.
        var busy = sessions.Any(s => s.Started && !s.State.IsFinished());
        var next = prev;

        if (busy)
        {
            // A burst begins on the first work ever seen, and again whenever work
            // resumes after a quiet spell. Otherwise this one is simply still running.
            if (next.StartedAt == 0 || next.QuietSince is not null)
                next = next with { StartedAt = now, Announced = false };
            return (next with { QuietSince = null }, null);
        }

        if (!enabled || next.StartedAt <= 0 || next.Announced)
        {
            if (next.QuietSince is null) next = next with { QuietSince = now };
            return (next, null);
        }
        if (next.QuietSince is not { } since) return (next with { QuietSince = now }, null);
        if (now - since < settle) return (next, null);
        if (requireAway && !locked && inputIdle < settle) return (next, null);

        next = next with { Announced = true };
        return (next, (next.StartedAt, now));
    }

    /// The request a toast's button may answer: the one still under that file name
    /// *and* still the one the toast showed. A toast with no identity answers nothing.
    public static ApprovalRequest? Answerable(string requestId, string identity, IReadOnlyList<ApprovalRequest> requests)
    {
        if (identity.Length == 0) return null;
        var r = requests.FirstOrDefault(x => x.FileName == requestId);
        return r is not null && r.Identity == identity ? r : null;
    }
}

/// The stateful half: the previous tick, what is on screen, the burst. The app feeds it
/// the stores and a timer; it decides and tells `IToastSink`.
public sealed class Notifier
{
    private readonly IToastSink _sink;
    private readonly IPrefsStore _prefs;

    /// Seconds since the human last touched the PC (`InputIdle`, nudges discounted).
    public Func<double> HumanIdle { get; set; } = () => 0;
    /// A banner is the whole point while the screen is locked, but the lock is also
    /// the strongest possible signal that nobody is watching the island.
    public Func<bool> ScreenLocked { get; set; } = () => false;
    /// In front of them already, in its own window: `LookingAt`.
    public Func<string, bool> IsLookingAt { get; set; } = _ => false;
    /// The recap of a burst — "4 sessions · 2h 10m" — or null when nothing was recorded
    /// for it. Supplied by the history port (`HistoryDigest`); without it no "All quiet"
    /// toast is ever posted, because a quiet toast with no account of what happened costs
    /// attention and returns nothing.
    public Func<double, double, string?> BurstHeadline { get; set; } = (_, _) => null;
    public Func<double> Now { get; set; } = Session.UnixNow;

    private Dictionary<string, SessionState> _lastStates = new(StringComparer.Ordinal);
    private bool _primed;
    /// Identifiers currently on screen, so they can be taken back down.
    private readonly HashSet<string> _deliveredRequests = new(StringComparer.Ordinal);
    /// File name → the identity of the request its toast was posted for.
    private readonly Dictionary<string, string> _deliveredIdentities = new(StringComparer.Ordinal);
    /// Identities a toast already answered. The COM activator and the in-process
    /// `Activated` event can both report one press; it answers once.
    private readonly HashSet<string> _answered = new(StringComparer.Ordinal);
    private NotifierRules.Burst _burst;
    private HashSet<string> _collisionsSeen = new(StringComparer.Ordinal);

    public Notifier(IToastSink sink, IPrefsStore prefs)
    {
        _sink = sink;
        _prefs = prefs;
    }

    public NotifierRules.Burst Burst => _burst;

    public void Observe(IReadOnlyList<Session> sessions)
    {
        try
        {
            // The launch snapshot is a baseline; every failed session already on disk
            // did not just fail, and a relaunch must not fire a dozen toasts.
            if (!_primed)
            {
                _primed = true;
                _collisionsSeen = Collisions.Pairs(sessions).Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
                return;
            }
            var p = ExtrasPrefs.Read(_prefs);
            foreach (var e in NotifierRules.FailureEvents(_lastStates, sessions, p.NotifyFailures)) _sink.Post(e);
            var away = ScreenLocked() || HumanIdle() >= NotifierRules.QuietSettle;
            var (collided, seen) = NotifierRules.CollisionEvents(_collisionsSeen, sessions, away, p.NotifyCollisions);
            _collisionsSeen = seen;
            foreach (var e in collided) _sink.Post(e);
            StepQuiet(sessions);
        }
        finally
        {
            var next = new Dictionary<string, SessionState>(StringComparer.Ordinal);
            foreach (var s in sessions) next.TryAdd(s.Id, s.State);
            _lastStates = next;
        }
    }

    /// The burst, advanced against the clock rather than against a change.
    ///
    /// `SessionStore` only calls back when something *visibly changed* — which is
    /// precisely what a quiet spell is the absence of. The tick where the last session
    /// went quiet is the last tick there is, so waiting for another one waits forever.
    /// Hence a slow timer of its own (the app calls this every 10 s).
    public void StepQuiet(IReadOnlyList<Session> sessions)
    {
        var p = ExtrasPrefs.Read(_prefs);
        // `notifyQuietDebug` exists because the honest version of this feature is, by
        // design, almost impossible to see on purpose: it waits two minutes and wants
        // you to have walked away.
        var (next, announce) = NotifierRules.QuietStep(_burst, sessions, Now(), HumanIdle(), ScreenLocked(),
                                                       p.NotifyQuiet, settle: p.NotifyQuietDebug ? 10 : NotifierRules.QuietSettle,
                                                       requireAway: !p.NotifyQuietDebug);
        _burst = next;
        if (announce is not { } a) return;
        // Nothing was recorded for this burst — an agent we cannot time, or a session
        // that never reached an end we trust. Saying "all quiet" with no account of what
        // happened is a toast that costs attention and returns nothing.
        if (BurstHeadline(a.Since, a.Until) is not { Length: > 0 } headline) return;
        _sink.Post(new NotifierEvent($"quiet:{(long)a.Until}", NotifierEvent.Kinds.Quiet, "All quiet", headline, ""));
    }

    public void RequestsChanged(IReadOnlyList<ApprovalRequest> requests, IReadOnlyList<Session> sessions)
    {
        var (post, withdraw) = NotifierRules.RequestEvents(_deliveredRequests, requests, sessions,
                                                           ExtrasPrefs.Read(_prefs).NotifyApprovals, _deliveredIdentities);
        // Withdraw first, and always — a delivered toast whose request has been answered
        // elsewhere, or has timed out, has two live buttons that would do nothing. That
        // is worse than never having shown it.
        if (withdraw.Count > 0)
        {
            _sink.Withdraw(withdraw);
            foreach (var id in withdraw)
            {
                _deliveredRequests.Remove(id);
                _deliveredIdentities.Remove(id);
            }
        }
        var live = requests.Select(r => r.Identity).ToHashSet(StringComparer.Ordinal);
        _answered.IntersectWith(live);
        foreach (var e in post)
        {
            // In front of them already, in its own window: counted as delivered, so it
            // does not arrive late the moment they look away.
            var session = requests.FirstOrDefault(r => r.FileName == e.Id)?.SessionId ?? "";
            if (!IsLookingAt(session)) _sink.Post(e);
            _deliveredRequests.Add(e.Id);
            _deliveredIdentities[e.Id] = e.RequestIdentity;
        }
    }

    /// Everything on screen goes away — used when the user turns approvals off, so a
    /// toast posted a moment ago cannot outlive the setting that allowed it.
    public void WithdrawAll()
    {
        if (_deliveredRequests.Count == 0) return;
        _sink.Withdraw(_deliveredRequests.ToList());
        _deliveredRequests.Clear();
        _deliveredIdentities.Clear();
    }

    /// A press on a toast. Returns what it did, for the log and the tests.
    public string Respond(ToastResponse r, IReadOnlyList<ApprovalRequest> pending, IReadOnlyList<Session> live,
                          AgentActions actions)
    {
        _deliveredRequests.Remove(r.RequestId);
        _deliveredIdentities.Remove(r.RequestId);

        // A collision toast points at a session; it never stands for a request, so its
        // click brings that session forward and writes nothing — not even the defer a
        // row click would.
        if (r.Kind == "collision")
        {
            if (live.FirstOrDefault(s => s.Id == r.SessionId) is { } target)
            {
                actions.BringForward(target);
                return "forward";
            }
            return "none";
        }
        var behavior = r.Action switch
        {
            ToastResponse.Allow => "allow",
            ToastResponse.Deny or ToastResponse.DenyNote => "deny",
            _ => null, // the toast itself was clicked
        };
        if (behavior is null)
        {
            // Clicking the body means "take me there", for an approval and a question
            // alike — a question's answer is a list or free text, which a toast cannot
            // carry.
            if (live.FirstOrDefault(s => s.Id == r.SessionId) is { } s)
            {
                actions.Focus(s, pending);
                return "focus";
            }
            return "none";
        }
        // Re-look-up rather than trusting the toast: request file names repeat across the
        // tools of one turn, so by the time this is clicked the name may belong to a
        // *successor* request showing a different command. Answering that one would allow
        // something the user never read — so a name that now holds another request only
        // takes you to it, and the answer is yours there.
        if (NotifierRules.Answerable(r.RequestId, r.RequestIdentity, pending) is not { } request)
        {
            if (live.FirstOrDefault(s => s.Id == r.SessionId) is { } s)
            {
                actions.Focus(s, pending);
                return "focus";
            }
            return "none";
        }
        // One press, one answer: the same press can arrive by two routes.
        if (!_answered.Add(request.Identity)) return "duplicate";
        if (live.FirstOrDefault(s => s.Id == request.SessionId) is not { } session)
        {
            _answered.Remove(request.Identity);
            return "none";
        }
        var note = string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim();
        // An answer that never reached disk is not an answer: the request is still
        // pending, still on the island, and a second press may try again.
        if (!actions.Answer(new ApprovalAction(request, behavior, session, note)))
        {
            _answered.Remove(request.Identity);
            return "failed";
        }
        return behavior;
    }
}
