using AgentBar.Core.Games;
using AgentBar.Core.Ledger;
using AgentBar.Core.Requests;
using AgentBar.Core.Rules;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;
using AgentBar.Core.Wiring;

namespace AgentBar.Core.Integration;

/// The decisions area, wired into the live stores (`AppDelegate.applicationDidFinishLaunching`
/// on macOS). Kept here rather than in the app so every connection is something a test
/// can make and check: which store hands what to whom.
public static class DecisionWiring
{
    /// Plugs the real decision units into the surfaces' seams, and the preferences the
    /// decisions area keeps (`DecisionPrefs`: rules on, remember what I decided, …) into
    /// the app's own settings store, so they survive a restart.
    public static void PlugSeams(IPrefsStore prefs)
    {
        DecisionPrefs.Store = prefs;
        Seams.BlastRadius = new BlastRadiusSeam();
        Seams.Ledger = new DecisionLedgerSeam();
        Seams.Demo = new DemoApprovalSeam();
    }

    /// The two stores' seams.
    ///
    /// - Before a pending request reaches any surface, a rule the human wrote may already
    ///   have an answer for it. The store publishes what is left, so a rule-answered
    ///   request never flashes on screen as a question nobody asked.
    /// - The engine's memory of what it answered is pruned to the requests still alive.
    /// - What Claude Code decided without asking (the mod's sidecars, and auto mode's
    ///   refusals) goes to the ledger, marked as Claude Code's and never yours.
    ///
    /// `sessions` is the last list the session store published: the rule engine needs the
    /// request's session for its directory when the request carries none.
    public static void Attach(SessionStore sessionStore, RequestStore requestStore,
                              Func<IReadOnlyList<Session>> sessions, RuleEngine? engine = null,
                              IDecisionIngest? ingest = null, IDecisionIngest? refusals = null,
                              Func<ApprovalRequest, Session?, bool>? handle = null)
    {
        var rules = engine ?? RuleEngine.Shared;
        // `handle` stands in for the engine's own in tests: the real one reads the real
        // rules file and may write a real answer.
        var answer = handle ?? ((request, session) => rules.Handle(request, session));
        requestStore.AnsweredElsewhere = request =>
            answer(request, sessions().FirstOrDefault(s => s.Id == request.SessionId));
        requestStore.LiveIdentities = live => rules.Forget(live);
        sessionStore.Ingest = ingest ?? ClaudeDecisionIngest.Shared;
        sessionStore.Refusals = refusals ?? ClaudeDecisionIngest.Refusals;
    }

    /// `RulesStore.Load` as the primitives Diagnostics takes: how many rules in each
    /// mode, whether the master switch is on, or why the file is refused.
    public static Diagnostics.RulesSummary RulesSummary(RulesStore.Load load, bool enabled) => load switch
    {
        RulesStore.Load.Invalid inv => new Diagnostics.RulesSummary(Diagnostics.RulesState.Invalid, Enabled: enabled, Invalid: inv.Why),
        RulesStore.Load.Rules r => new Diagnostics.RulesSummary(Diagnostics.RulesState.Rules,
            RulesStore.AllModes.Select(m => (m.Title(), r.List.Count(x => x.Mode == m))).ToList(), enabled),
        _ => new Diagnostics.RulesSummary(Diagnostics.RulesState.None, Enabled: enabled),
    };

    /// What Diagnostics is told about the rules and the ledger. Reading the ledger's key
    /// can wait on DPAPI, so callers run this off the UI thread, as `Diagnostics.Run` is.
    public static Diagnostics.Probes Probes(string appVersion, Diagnostics.Probes? start = null,
                                            LedgerSeal? seal = null, string? ledgerPath = null)
    {
        var s = seal ?? LedgerSeal.Shared;
        var report = s.Verify(ledgerPath ?? DecisionLedger.FileUrl);
        return (start ?? new Diagnostics.Probes()) with
        {
            Rules = RulesSummary(RulesStore.Cached(), RulesStore.Enabled),
            Ledger = LedgerVerify.ToDiagnostics(report, s.Trouble),
            AppVersion = appVersion,
        };
    }
}
