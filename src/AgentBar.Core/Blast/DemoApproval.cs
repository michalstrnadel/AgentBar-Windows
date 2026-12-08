using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentBar.Core.Requests;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Blast;

/// "Try an approval": one made-up request, so somebody who has just installed
/// AgentBar can answer one before any agent is wired.
///
/// It is a request **only on screen**. It lives in memory, never in `requests.d`;
/// it reaches the surfaces through `Merged(…)` and nothing else — not the history,
/// not the ledger, not the notifications, not a rule. Answering it writes no file
/// and runs nothing: the app's answer path hands it here before anything else.
/// It says it is a demo in its own words, and it goes away by itself after a few
/// minutes, the way a real one times out.
///
/// It opens nothing either. Started from a button the person pressed, it appears
/// the way a real request does, so the demo teaches the gesture rather than
/// skipping it.
public sealed class DemoApproval
{
    public static DemoApproval Shared { get; } = new();

    public const string SessionId = "agentbar-demo";
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(3);

    /// Told whenever the demo appears or goes, so the surfaces redraw.
    public Action OnChange { get; set; } = () => { };
    /// Told how it ended: "allow", "deny", "defer", or "expired".
    public Action<string> OnFinish { get; set; } = _ => { };

    private readonly object _gate = new();
    private readonly Func<TimeSpan, Action, IDisposable> _schedule;
    private IDisposable? _expiry;

    public Session? Session { get; private set; }
    public ApprovalRequest? Request { get; private set; }
    public bool IsActive => Request is not null;

    /// `schedule` runs its action once after the delay and cancels on dispose; tests
    /// pass one they fire by hand. The default is a one-shot `System.Threading.Timer`.
    public DemoApproval(Func<TimeSpan, Action, IDisposable>? schedule = null)
    {
        _schedule = schedule ?? ((delay, act) => new Timer(_ => act(), null, delay, Timeout.InfiniteTimeSpan));
    }

    public static bool IsDemo(ApprovalRequest r) => r.SessionId == SessionId;
    public static bool IsDemo(Session s) => s.Id == SessionId;

    /// Puts the demo request up — once; a second press while it waits does nothing.
    public void Start(DateTimeOffset? now = null)
    {
        lock (_gate)
        {
            if (IsActive || Make(now ?? DateTimeOffset.UtcNow) is not { } pair) return;
            Session = pair.Session;
            Request = pair.Request;
            _expiry = _schedule(Lifetime, () => Finish("expired"));
        }
        OnChange();
    }

    /// The person answered it (or it timed out). Nothing is written anywhere.
    public void Finish(string behavior)
    {
        lock (_gate)
        {
            if (!IsActive) return;
            _expiry?.Dispose();
            _expiry = null;
            Session = null;
            Request = null;
        }
        OnChange();
        OnFinish(behavior);
    }

    public IReadOnlyList<Session> Merged(IReadOnlyList<Session> sessions)
    {
        var s = Session;
        if (s is null) return sessions;
        return new[] { s }.Concat(sessions.Where(x => !IsDemo(x))).ToList();
    }

    public IReadOnlyList<ApprovalRequest> Merged(IReadOnlyList<ApprovalRequest> requests)
    {
        var r = Request;
        if (r is null) return requests;
        return new[] { r }.Concat(requests.Where(x => !IsDemo(x))).ToList();
    }

    /// The pair, built through the same decoders a real one goes through, so the
    /// card it gets is exactly the card a real request gets. Nothing touches the
    /// disk: both decoders read bytes, so there is no temporary file to clean up.
    public static (Session Session, ApprovalRequest Request)? Make(DateTimeOffset now)
    {
        var ts = now.ToUnixTimeSeconds();
        var pid = Environment.ProcessId;
        var session = new JsonObject
        {
            ["agent"] = "claude", ["state"] = "permission", ["started"] = true, ["ts"] = ts,
            ["started_at"] = ts - 95, ["project"] = "Try AgentBar", ["cwd"] = "", ["pid"] = pid,
            ["sessionId"] = SessionId, ["label"] = "Bash",
            ["prompt"] = "This is a demo — answering it runs nothing", ["entrypoint"] = "demo",
        };
        var request = new JsonObject
        {
            ["sessionId"] = SessionId, ["agent"] = "claude", ["toolName"] = "Bash",
            ["display"] = "Bash: npm test", ["toolInputPretty"] = "{\n  \"command\": \"npm test\"\n}",
            ["context"] = new JsonObject
            {
                ["kind"] = "bash", ["command"] = "npm test",
                ["description"] = "Run the test suite (a demo — nothing will run)",
            },
            ["pid"] = pid, ["hookPid"] = pid, ["ts"] = ts,
        };
        using var doc = JsonDocument.Parse(session.ToJsonString());
        var s = Session.FromJson(SessionId, doc.RootElement);
        var r = ApprovalRequest.FromBytes(SessionId + ".json", Encoding.UTF8.GetBytes(request.ToJsonString()));
        return r is null ? null : (s, r);
    }
}
