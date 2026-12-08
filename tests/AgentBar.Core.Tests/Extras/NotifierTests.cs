using AgentBar.Core.Extras;
using AgentBar.Core.Games;
using AgentBar.Core.Requests;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;
using AgentBar.Core.Tests.Surfaces;

namespace AgentBar.Core.Tests.Extras;

/// What deserves a toast, and — the part that matters more — what must stop being one.
/// Everything here runs against the decision functions; nothing touches the WinRT toast
/// API, which needs a real Windows session.
public class NotifierTests
{
    private static Session Session(string id, SessionState state, string project = "AgentBar", bool started = true,
                                   string recap = "", double ts = 1_000, bool decayed = false) =>
        S.Make(id, state, ts: ts) with { Project = project, Started = started, Recap = recap, Label = "build", Pid = 4242, Decayed = decayed };

    private static ApprovalRequest Request(string name, string session = "a", string display = "Bash: git push",
                                           bool question = false, int hookPid = 2)
    {
        var r = S.Request(name, session, display: display, ts: 1_000) with { HookPid = hookPid, Pid = 1 };
        return question
            ? r with { ToolName = "AskUserQuestion", Context = new ApprovalContext.Question(new[] {
                new ApprovalContext.QuestionItem("Which one?", "Pick", new[] { new ApprovalContext.Option("A", "") }, false) }) }
            : r;
    }

    private static readonly IReadOnlySet<string> None = new HashSet<string>();
    private static IReadOnlySet<string> Set(params string[] s) => s.ToHashSet();
    private static Dictionary<string, SessionState> Prev(string id, SessionState s) => new() { [id] = s };

    // MARK: - Off means off

    /// Rule 2 says nothing unfolds over the screen on its own. The switch being off is
    /// what makes this an exception rather than a violation, so it is the first test.
    [Fact]
    public void NothingIsPostedWhileTheSwitchIsOff()
    {
        var (post, _) = NotifierRules.RequestEvents(None, new[] { Request("r1.json") }, Array.Empty<Session>(), enabled: false);
        Assert.Empty(post);
        Assert.Empty(NotifierRules.FailureEvents(Prev("a", SessionState.Thinking), new[] { Session("a", SessionState.Error) }, enabled: false));
    }

    /// Turning approvals off has to take back what is already on screen.
    [Fact]
    public void TurningItOffWithdrawsWhatIsAlreadyShowing()
    {
        var (_, withdraw) = NotifierRules.RequestEvents(Set("r1.json"), new[] { Request("r1.json") }, Array.Empty<Session>(), enabled: false);
        Assert.Equal(new[] { "r1.json" }, withdraw);
    }

    [Fact]
    public void EverySwitchIsOffByDefault()
    {
        var p = ExtrasPrefs.Read(new MemoryPrefs());
        Assert.False(p.NotifyApprovals || p.NotifyFailures || p.NotifyQuiet || p.NotifyCollisions || p.AnyNotification);
        Assert.False(p.SoundsEnabled);
        Assert.False(p.LauncherShortcut);
        Assert.False(p.ScreenshotShelf);
    }

    // MARK: - Approvals

    [Fact]
    public void AnApprovalIsPostedOnceAndNamesTheProject()
    {
        var s = Session("a", SessionState.Permission, project: "AgentBar");
        var r = Request("r1.json");
        var (post, _) = NotifierRules.RequestEvents(None, new[] { r }, new[] { s }, enabled: true);
        var e = Assert.Single(post);
        Assert.Equal(NotifierEvent.Kinds.Approval, e.Kind);
        Assert.Equal("AgentBar needs approval", e.Title);
        Assert.Equal("Bash: git push", e.Body);
        Assert.Equal("r1.json", e.Id);

        // Already showing: the store fires on every tick, and re-posting would make one
        // pending approval buzz forever.
        var (again, _) = NotifierRules.RequestEvents(Set("r1.json"), new[] { r }, new[] { s }, enabled: true);
        Assert.Empty(again);
    }

    /// File names repeat within a turn. A toast posted for one request must not answer the
    /// request that later took its file name.
    [Fact]
    public void AToastCannotAnswerTheRequestThatReplacedIt()
    {
        var first = Request("r1.json");
        var (post, _) = NotifierRules.RequestEvents(None, new[] { first }, Array.Empty<Session>(), enabled: true);
        var shown = post[0];
        Assert.Equal(first.Identity, shown.RequestIdentity);
        Assert.Equal(first.Identity, NotifierRules.Answerable(shown.Id, shown.RequestIdentity, new[] { first })?.Identity);

        var successor = Request("r1.json", display: "Bash: git reset", hookPid: 3);
        Assert.Null(NotifierRules.Answerable(shown.Id, shown.RequestIdentity, new[] { successor }));
        // A toast that carries no identity answers nothing either.
        Assert.Null(NotifierRules.Answerable(shown.Id, "", new[] { first }));
    }

    [Fact]
    public void ASuccessorUnderTheSameNameIsAnnounced()
    {
        var first = Request("r1.json");
        var successor = Request("r1.json", display: "Bash: git reset", hookPid: 3);
        var shown = new Dictionary<string, string> { ["r1.json"] = first.Identity };
        var (same, _) = NotifierRules.RequestEvents(Set("r1.json"), new[] { first }, Array.Empty<Session>(), true, shown);
        Assert.Empty(same);
        var (post, withdraw) = NotifierRules.RequestEvents(Set("r1.json"), new[] { successor }, Array.Empty<Session>(), true, shown);
        Assert.Equal(new[] { successor.Identity }, post.Select(e => e.RequestIdentity));
        Assert.Empty(withdraw);
    }

    /// Answered in the menu, by the hotkey, or timed out — the toast has to come down.
    [Fact]
    public void AnAnsweredRequestIsWithdrawn()
    {
        var (post, withdraw) = NotifierRules.RequestEvents(Set("r1.json"), Array.Empty<ApprovalRequest>(), Array.Empty<Session>(), true);
        Assert.Empty(post);
        Assert.Equal(new[] { "r1.json" }, withdraw);
    }

    [Fact]
    public void AQuestionGetsNoButtons()
    {
        var (post, _) = NotifierRules.RequestEvents(None, new[] { Request("q1.json", question: true) },
                                                    new[] { Session("a", SessionState.Question) }, true);
        Assert.Equal(NotifierEvent.Kinds.Question, post[0].Kind);
        Assert.Equal("AgentBar is asking", post[0].Title);
    }

    [Fact]
    public void AnApprovalWithNoSessionRowStillSaysSomething()
    {
        var (post, _) = NotifierRules.RequestEvents(None, new[] { Request("r1.json") }, Array.Empty<Session>(), true);
        Assert.Equal("Claude needs approval", post[0].Title);
    }

    // MARK: - The toast that had to go

    /// 1.17.0 fired on `done`, which Claude Code enters at the end of **every turn** — a
    /// long conversation posted a toast per reply. A successful ending is not an event.
    [Fact]
    public void ASuccessfulTurnIsNoLongerAToast()
    {
        var done = Session("a", SessionState.Done, recap: "Pushed 3 commits");
        Assert.Empty(NotifierRules.FailureEvents(Prev("a", SessionState.Thinking), new[] { done }, true));
    }

    // MARK: - Failures

    [Fact]
    public void AFailureIsAnnouncedOnce()
    {
        var failed = Session("a", SessionState.Error);
        var e = Assert.Single(NotifierRules.FailureEvents(Prev("a", SessionState.Tool), new[] { failed }, true));
        Assert.Equal("AgentBar failed", e.Title);
        Assert.Equal("build", e.Body);
        Assert.Empty(NotifierRules.FailureEvents(Prev("a", SessionState.Error), new[] { failed }, true));
    }

    [Fact]
    public void AFailureWithoutAProjectNamesTheAgentProperly()
    {
        var e = NotifierRules.FailureEvents(Prev("a", SessionState.Tool), new[] { Session("a", SessionState.Error, project: "") }, true);
        Assert.Equal("Claude failed", e[0].Title);
    }

    [Fact]
    public void AFailureWithNoLabelSaysWhatHappened()
    {
        var s = Session("a", SessionState.Error) with { Label = "" };
        Assert.Equal("The turn ended with an error.", NotifierRules.FailureEvents(Prev("a", SessionState.Tool), new[] { s }, true)[0].Body);
    }

    [Fact]
    public void ADecayedEndIsNotAnnounced() =>
        Assert.Empty(NotifierRules.FailureEvents(Prev("a", SessionState.Tool), new[] { Session("a", SessionState.Error, decayed: true) }, true));

    [Fact]
    public void ASessionThatNeverStartedIsNotAnnounced() =>
        Assert.Empty(NotifierRules.FailureEvents(new Dictionary<string, SessionState>(),
                                                 new[] { Session("ghost", SessionState.Error, started: false) }, true));

    [Fact]
    public void TwoFailedTurnsGetDistinctIdentifiers()
    {
        var a = NotifierRules.FailureEvents(Prev("a", SessionState.Tool), new[] { Session("a", SessionState.Error, ts: 1_000) }, true);
        var b = NotifierRules.FailureEvents(Prev("a", SessionState.Thinking), new[] { Session("a", SessionState.Error, ts: 2_000) }, true);
        Assert.NotEqual(a[0].Id, b[0].Id);
    }

    // MARK: - Collisions

    private static (Session, Session) Colliding()
    {
        var at = 1_000.0;
        var a = Session("a", SessionState.Tool, project: "web") with
        {
            Collision = new Collisions.Mark(Collisions.Kind.File, "C:\\repo\\src\\app.ts", new[] { new Collisions.Other("b", "Codex", "api", at + 5) }),
        };
        var b = Session("b", SessionState.Tool, project: "api") with
        {
            AgentId = "codex",
            Collision = new Collisions.Mark(Collisions.Kind.File, "C:\\repo\\src\\app.ts", new[] { new Collisions.Other("a", "Claude", "web", at) }),
        };
        return (a, b);
    }

    [Fact]
    public void ACollisionIsAnnouncedOnlyWhileAway()
    {
        var (a, b) = Colliding();
        var (here, seen) = NotifierRules.CollisionEvents(None, new[] { a, b }, away: false, enabled: true);
        Assert.Empty(here);
        Assert.Single(seen);
        // Seen while you were looking: walking away later does not make it news.
        var (later, _) = NotifierRules.CollisionEvents(seen, new[] { a, b }, away: true, enabled: true);
        Assert.Empty(later);
        var (fresh, _) = NotifierRules.CollisionEvents(None, new[] { a, b }, away: true, enabled: true);
        var e = Assert.Single(fresh);
        Assert.Equal(NotifierEvent.Kinds.Collision, e.Kind);
        Assert.Contains("are both editing app.ts", e.Title);
        Assert.EndsWith("while you were away. Whichever writes last wins.", e.Body);
    }

    [Fact]
    public void CollisionsRespectTheirOwnSwitch()
    {
        var (a, b) = Colliding();
        Assert.Empty(NotifierRules.CollisionEvents(None, new[] { a, b }, away: true, enabled: false).Post);
    }

    // MARK: - All quiet

    private static (NotifierRules.Burst, List<(double Since, double Until)>) Run(
        (Session[] Sessions, double Now, double Idle)[] steps, bool locked = false, bool enabled = true)
    {
        var burst = new NotifierRules.Burst();
        var announced = new List<(double, double)>();
        foreach (var step in steps)
        {
            var (next, outp) = NotifierRules.QuietStep(burst, step.Sessions, step.Now, step.Idle, locked, enabled, settle: 120);
            burst = next;
            if (outp is { } o) announced.Add(o);
        }
        return (burst, announced);
    }

    private static readonly Session[] Working = { Session("a", SessionState.Thinking) };
    private static readonly Session[] Done = { Session("a", SessionState.Done) };

    [Fact]
    public void ABurstIsAnnouncedOnceAndCoversItsWholeSpan()
    {
        var (_, outp) = Run(new[] { (Working, 1_000.0, 0.0), (Done, 1_100, 100), (Done, 1_300, 300), (Done, 1_400, 400) });
        var a = Assert.Single(outp);
        Assert.Equal(1_000, a.Since);
        Assert.Equal(1_300, a.Until);
    }

    [Fact]
    public void NothingIsAnnouncedBeforeTheQuietHolds() =>
        Assert.Empty(Run(new[] { (Working, 1_000.0, 0.0), (Done, 1_100, 100), (Done, 1_190, 190) }).Item2);

    [Fact]
    public void NothingIsAnnouncedWhileYouAreAtTheKeyboard() =>
        Assert.Empty(Run(new[] { (Working, 1_000.0, 0.0), (Done, 1_100, 0), (Done, 1_300, 2) }).Item2);

    [Fact]
    public void ALockedScreenCountsAsAway() =>
        Assert.Single(Run(new[] { (Working, 1_000.0, 0.0), (Done, 1_100, 0), (Done, 1_300, 0) }, locked: true).Item2);

    [Fact]
    public void ASessionWaitingOnYouHoldsTheBurstOpen()
    {
        var waiting = new[] { Session("a", SessionState.Permission) };
        Assert.Empty(Run(new[] { (Working, 1_000.0, 0.0), (waiting, 1_100, 100), (waiting, 1_400, 400) }).Item2);
    }

    [Fact]
    public void WorkResumingStartsAFreshBurst()
    {
        var (_, outp) = Run(new[] { (Working, 1_000.0, 0.0), (Done, 1_100, 100), (Done, 1_300, 300),
                                    (Working, 1_500, 0), (Done, 1_600, 100), (Done, 1_800, 300) });
        Assert.Equal(2, outp.Count);
        Assert.Equal(1_500, outp[1].Since);
    }

    [Fact]
    public void QuietRespectsItsOwnSwitch() =>
        Assert.Empty(Run(new[] { (Working, 1_000.0, 0.0), (Done, 1_100, 100), (Done, 1_300, 300) }, enabled: false).Item2);

    [Fact]
    public void AQuietStartAnnouncesNothing() =>
        Assert.Empty(Run(new[] { (Array.Empty<Session>(), 1_000.0, 999.0), (Array.Empty<Session>(), 1_300, 999) }).Item2);

    // MARK: - The stateful notifier

    private sealed class Sink : IToastSink
    {
        public List<NotifierEvent> Posted { get; } = new();
        public List<string> Withdrawn { get; } = new();
        public void Post(NotifierEvent e) => Posted.Add(e);
        public void Withdraw(IReadOnlyCollection<string> ids) => Withdrawn.AddRange(ids);
    }

    private static (Notifier, Sink, MemoryPrefs) Make(params string[] on)
    {
        var prefs = new MemoryPrefs();
        foreach (var k in on) prefs.SetBool(k, true);
        var sink = new Sink();
        return (new Notifier(sink, prefs), sink, prefs);
    }

    /// The launch snapshot is a baseline: a relaunch must not fire a dozen toasts.
    [Fact]
    public void TheFirstSnapshotIsABaseline()
    {
        var (n, sink, _) = Make(ExtrasPrefs.Keys.NotifyFailures);
        n.Observe(new[] { Session("a", SessionState.Error) });
        Assert.Empty(sink.Posted);
        n.Observe(new[] { Session("a", SessionState.Thinking) });
        n.Observe(new[] { Session("a", SessionState.Error, ts: 2_000) });
        Assert.Single(sink.Posted);
    }

    [Fact]
    public void AToastForTheSessionInFrontIsCountedButNotShown()
    {
        var (n, sink, _) = Make(ExtrasPrefs.Keys.NotifyApprovals);
        n.IsLookingAt = id => id == "a";
        var r = Request("r1.json");
        n.RequestsChanged(new[] { r }, Array.Empty<Session>());
        Assert.Empty(sink.Posted);
        // …and it does not arrive late the moment they look away.
        n.IsLookingAt = _ => false;
        n.RequestsChanged(new[] { r }, Array.Empty<Session>());
        Assert.Empty(sink.Posted);
    }

    [Fact]
    public void WithdrawAllTakesDownWhatIsShowing()
    {
        var (n, sink, _) = Make(ExtrasPrefs.Keys.NotifyApprovals);
        n.RequestsChanged(new[] { Request("r1.json") }, Array.Empty<Session>());
        n.WithdrawAll();
        Assert.Equal(new[] { "r1.json" }, sink.Withdrawn);
    }

    /// No account of the burst, no "All quiet" — it would cost attention and return nothing.
    [Fact]
    public void AQuietToastNeedsSomethingToSay()
    {
        var (n, sink, _) = Make(ExtrasPrefs.Keys.NotifyQuiet);
        var now = 1_000.0;
        n.Now = () => now;
        n.HumanIdle = () => 999;
        n.StepQuiet(Working);
        now = 1_100; n.StepQuiet(Done);
        now = 1_300; n.StepQuiet(Done);
        Assert.Empty(sink.Posted);

        var (n2, sink2, _) = Make(ExtrasPrefs.Keys.NotifyQuiet);
        now = 1_000;
        n2.Now = () => now;
        n2.HumanIdle = () => 999;
        n2.BurstHeadline = (since, until) => $"{since}-{until}";
        n2.StepQuiet(Working);
        now = 1_100; n2.StepQuiet(Done);
        now = 1_300; n2.StepQuiet(Done);
        var e = Assert.Single(sink2.Posted);
        Assert.Equal("All quiet", e.Title);
        Assert.Equal("1000-1300", e.Body);
    }

    // MARK: - Pressing a toast

    private sealed class Answers : IDisposable
    {
        public TempDir Dir { get; } = new("agentbar-toast");
        public FakePlatform Platform { get; } = new();
        public AgentActions Actions { get; }
        public Answers() => Actions = new AgentActions(Platform, Dir.Path);
        public string[] Files => Directory.GetFiles(Dir.Path);
        public void Dispose() => Dir.Dispose();
    }

    [Fact]
    public void AllowOnTheToastAnswersThroughAgentActionsOnce()
    {
        using var a = new Answers();
        var (n, _, _) = Make(ExtrasPrefs.Keys.NotifyApprovals);
        var r = Request("r1.json");
        var s = Session("a", SessionState.Permission);
        var press = new ToastResponse(ToastResponse.Allow, "approval", r.FileName, "a", r.Identity);
        Assert.Equal("allow", n.Respond(press, new[] { r }, new[] { s }, a.Actions));
        Assert.Single(a.Files);
        // The same press arriving by the other route answers nothing more.
        Assert.Equal("duplicate", n.Respond(press, new[] { r }, new[] { s }, a.Actions));
    }

    [Fact]
    public void APressForARequestThatWasReplacedOnlyTakesYouThere()
    {
        using var a = new Answers();
        var (n, _, _) = Make();
        var first = Request("r1.json");
        var successor = Request("r1.json", display: "Bash: git reset", hookPid: 3);
        var s = Session("a", SessionState.Permission);
        var press = new ToastResponse(ToastResponse.Allow, "approval", first.FileName, "a", first.Identity);
        Assert.Equal("focus", n.Respond(press, new[] { successor }, new[] { s }, a.Actions));
        // The focus hands the successor back to its terminal as a defer — never an allow.
        Assert.Contains("focus:a", a.Platform.Calls);
        foreach (var f in a.Files) Assert.Contains("\"defer\"", File.ReadAllText(f));
    }

    [Fact]
    public void ABodyClickFocusesAndACollisionClickWritesNothing()
    {
        using var a = new Answers();
        var (n, _, _) = Make();
        var s = Session("a", SessionState.Tool);
        Assert.Equal("focus", n.Respond(new ToastResponse("", "approval", "x.json", "a", ""), Array.Empty<ApprovalRequest>(), new[] { s }, a.Actions));
        Assert.Equal("forward", n.Respond(new ToastResponse(ToastResponse.Allow, "collision", "collision:k", "a", ""), Array.Empty<ApprovalRequest>(), new[] { s }, a.Actions));
        Assert.Empty(a.Files);
    }

    [Fact]
    public void DenyWithANoteCarriesTheNote()
    {
        using var a = new Answers();
        var (n, _, _) = Make();
        var r = Request("r1.json");
        var press = ToastResponse.Decode(ToastResponse.Encode(ToastResponse.DenyNote,
            new NotifierEvent(r.FileName, NotifierEvent.Kinds.Approval, "t", "b", "a", r.Identity)), "use the staging db");
        Assert.Equal("deny", n.Respond(press, new[] { r }, new[] { Session("a", SessionState.Permission) }, a.Actions));
        Assert.Contains("use the staging db", File.ReadAllText(Assert.Single(a.Files)));
    }

    [Fact]
    public void ToastArgumentsRoundTripAndForgeriesAnswerNothing()
    {
        var e = new NotifierEvent("r&1=.json", NotifierEvent.Kinds.Approval, "t", "b", "s&id", "1.5:2");
        var back = ToastResponse.Decode(ToastResponse.Encode(ToastResponse.Allow, e));
        Assert.Equal(("allow", "approval", "r&1=.json", "s&id", "1.5:2"),
                     (back.Action, back.Kind, back.RequestId, back.SessionId, back.RequestIdentity));
        // A verb nobody registered is a body click.
        Assert.Equal("", ToastResponse.Decode("action=always&requestId=x").Action);
        Assert.Equal("", ToastResponse.Decode(null).Action);
        // A note rides only on "deny with a note".
        Assert.Null(ToastResponse.Decode("action=allow", "x").Note);
    }
}
