using AgentBar.Core.Mascot;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Surfaces;

/// The badge a mark wears instead of (or beside) a scene.
public enum MascotDot { None, Amber, Question, Red }

public enum MascotPlanKind
{
    /// Nothing is live: Claude's resting mark.
    Resting,
    /// A working agent's loop — Clawd's reel of scenes, or another agent's one loop.
    Working,
    /// Waiting on the human: Clawd raises a hand (`Scene` approve/ask); everyone else
    /// wears `Dot` on the resting mark.
    Waiting,
    /// One still picture, held: Clawd sad after a failed subagent.
    Still,
    /// Two or more agents live at once: their marks side by side.
    Multi,
}

/// One agent's mark in a multi-agent row.
public sealed record MascotPart(string AgentId, SessionState State, MascotDot Dot, bool Animates);

/// What the mark should show now, as data. `MascotDriver` decides; the WPF renderer
/// turns it into pictures and runs the animation timer. Equal plans mean "nothing to
/// redraw beyond the next frame".
public sealed record MascotPlan
{
    public MascotPlanKind Kind { get; init; }
    public string AgentId { get; init; } = "claude";
    /// Approve/ask for `Waiting`, sad for `Still`.
    public ClawdScene? Scene { get; init; }
    public MascotDot Dot { get; init; }
    /// The tempo the loop plays at, times the sprite's own rate.
    public double Pace { get; init; } = 1;
    /// A reel with the same key keeps its place rather than starting over: every store
    /// tick lands here while a turn runs, several a second during tool calls.
    public string ReelKey { get; init; } = "";
    /// A resting mark shows Clawd asleep (a still picture; only the island breathes).
    public bool Asleep { get; init; }
    /// A resting mark that just failed shows the sad picture with its red dot.
    public bool Sad { get; init; }
    /// A turn just finished: one celebratory hop, then rest.
    public bool Hop { get; init; }
    /// `Multi` only.
    public IReadOnlyList<MascotPart> Parts { get; init; } = Array.Empty<MascotPart>();
    public string? AnimatorId { get; init; }

    public bool Equals(MascotPlan? other) =>
        other is not null && Kind == other.Kind && AgentId == other.AgentId && Scene == other.Scene
        && Dot == other.Dot && Math.Abs(Pace - other.Pace) < 1e-9 && ReelKey == other.ReelKey
        && Asleep == other.Asleep && Sad == other.Sad && Hop == other.Hop && AnimatorId == other.AnimatorId
        && Parts.SequenceEqual(other.Parts);

    public override int GetHashCode() => HashCode.Combine(Kind, AgentId, Scene, Dot, ReelKey, Asleep, Sad, Hop);
}

/// Drives the mascot: picks which agent the bar should surface, animates its sprite
/// while work is happening, badges it when a session is waiting, and hops once when a
/// turn finishes. Surface-agnostic — both the tray icon and the island pill are fed
/// from one of these (through the app's `MascotRenderer`), so they show the same mascot
/// from one timer instead of two copies of this state machine.
///
/// This is the deciding half of macOS's `MascotDriver`: it owns no timer and draws no
/// picture. Every input arrives with the clock (`Update`, `Render`), and the renderer
/// asks `NextWake` when to look again without a store tick (Clawd falling asleep, the
/// sad picture ending) and `RotateWord` every three seconds while `WordsRotate`.
public sealed class MascotDriver
{
    public static readonly IReadOnlyList<string> ThinkingWords = new[]
    {
        "Thinking", "Brewing", "Pondering", "Tinkering", "Cooking",
        "Weaving", "Scheming", "Crunching", "Sketching", "Mulling",
    };

    /// Seconds between rotating verbs.
    public const double WordInterval = 3.0;

    private readonly Func<double> _clock;
    private readonly Func<bool> _reduceMotion;
    private readonly Func<string, bool> _hasScenes;
    private readonly Random _rng;

    private IReadOnlyList<Session> _sessions = Array.Empty<Session>();
    /// When a session last worked or waited on the human; Clawd sleeps once this is
    /// `ClawdScenes.SleepsAfter` old. Launch counts as busy, so a fresh start never
    /// opens on a sleeping crab.
    private double _lastBusy;
    private double _sadUntil;
    /// Each session's failed-subagent count when last seen, so a new failure is
    /// noticed once.
    private readonly Dictionary<string, int> _failedSeen = new();
    private SessionState? _previousTopState;

    /// How fast the sessions are going: the working loop's frame rate follows it, and a
    /// session stalled while working stops walking.
    public Tempo Tempo { get; } = new();

    /// Bare verb, e.g. "Mulling" — each surface formats it its own way. Empty when
    /// there is nothing to say.
    public string Word { get; private set; } = "";
    /// The renderer should call `RotateWord` every `WordInterval` while this holds.
    public bool WordsRotate { get; private set; }
    public MascotPlan Plan { get; private set; } = new();
    /// When `Render` should run again with no store tick: the end of a sad spell, or
    /// the moment Clawd falls asleep. Null when nothing is due.
    public double? NextWake { get; private set; }

    /// `hasScenes`: whether an agent's art carries Clawd's scenes (sad, sleep, approve,
    /// ask). Only Claude's does.
    public MascotDriver(Func<double>? clock = null, Func<bool>? reduceMotion = null,
                        Func<string, bool>? hasScenes = null, Random? rng = null)
    {
        _clock = clock ?? Session.UnixNow;
        _reduceMotion = reduceMotion ?? (() => false);
        _hasScenes = hasScenes ?? (id => id == "claude");
        _rng = rng ?? new Random();
        _lastBusy = _clock();
    }

    public IReadOnlyList<Session> Sessions => _sessions;

    /// A store tick. Sessions arrive sorted by (priority, recency), as the store keeps them.
    public MascotPlan Update(IReadOnlyList<Session> sessions)
    {
        _sessions = sessions;
        var now = _clock();
        Tempo.Observe(sessions.Select(s => new Tempo.Sample(s.Id, s.State, s.Label)), now);
        if (sessions.Any(s => s.State.IsWorking() || s.State.WaitsOnHuman())) _lastBusy = now;
        return Render();
    }

    private Session? Top => _sessions.Count > 0 ? _sessions[0] : null;

    /// One entry per agent with a live session, most urgent first. Sessions are already
    /// sorted, so the first session seen for an agent is that agent's most urgent one.
    public IReadOnlyList<(string AgentId, SessionState State)> AgentRow()
    {
        var seen = new HashSet<string>();
        var row = new List<(string, SessionState)>();
        foreach (var s in _sessions)
            if (seen.Add(s.AgentId)) row.Add((s.AgentId, s.State));
        return row;
    }

    /// Decides the picture from the sessions and the clock.
    public MascotPlan Render()
    {
        var now = _clock();
        NextWake = null;
        var row = AgentRow();
        if (row.Count > 1) return Publish(RenderMulti(row));

        var top = Top;
        var agent = top?.AgentId ?? "claude";
        var scenes = _hasScenes(agent);
        var state = top?.State;
        var previous = _previousTopState;
        _previousTopState = state;

        if (state is { } working && working.IsWorking())
        {
            // A subagent that just failed: Clawd is sad for `SadFor`, then back to work.
            if (top is not null && SubagentFailed(top, _failedSeen) && scenes) BeginSad(now);
            if (now < _sadUntil && scenes)
            {
                StopWords();
                NextWake = _sadUntil;
                return Publish(new MascotPlan { Kind = MascotPlanKind.Still, AgentId = agent, Scene = ClawdScene.Sad });
            }
            _sadUntil = 0;
            // Rotating verbs are Clawd's voice; other agents' loops carry the "working"
            // signal on their own. A fixed word (compacting) is not a mood but a fact,
            // so it holds still and shows for any agent. The id check is exact on
            // purpose: an id AgentBar does not know is a generic agent, never Claude.
            if (FixedWord(top) is { } fixedWord)
            {
                WordsRotate = false;
                Word = fixedWord;
            }
            else if (agent == "claude") StartWords();
            else StopWords();
            return Publish(new MascotPlan
            {
                Kind = MascotPlanKind.Working,
                AgentId = agent,
                Pace = Pace(top, now),
                ReelKey = scenes ? $"{agent} scenes" : agent,
            });
        }

        switch (state)
        {
            case SessionState.Permission:
            case SessionState.Question:
                StopWords();
                _sadUntil = 0;
                // Clawd raises a hand with the "!" or "?" in the badge's colour, in
                // place of the badge; everyone else wears the dot.
                return Publish(new MascotPlan
                {
                    Kind = MascotPlanKind.Waiting,
                    AgentId = agent,
                    Scene = state == SessionState.Permission ? ClawdScene.Approve : ClawdScene.Ask,
                    Dot = state == SessionState.Permission ? MascotDot.Amber : MascotDot.Question,
                    ReelKey = $"{agent} {(state == SessionState.Permission ? "approve" : "ask")}",
                });
            case SessionState.Error:
            {
                // Marked, not celebrated: the same dot the waiting states use, in the
                // failure colour, and never the finish hop. A turn that was working a
                // moment ago shows Clawd sad for `SadFor` first — a still, then rest.
                StopWords();
                if (previous is { } p && p.IsWorking() && scenes) BeginSad(now);
                var sad = now < _sadUntil && scenes;
                if (sad) NextWake = _sadUntil;
                return Publish(new MascotPlan { Kind = MascotPlanKind.Resting, AgentId = agent, Dot = MascotDot.Red, Sad = sad });
            }
            default:
            {
                _sadUntil = 0;
                StopWords();
                // A task just finished → a brief celebratory hop, then settle to calm.
                // Decayed = a watchdog's guess, not a reported finish — no celebration.
                // Reduce motion skips it: a hop after every turn is exactly the motion
                // that setting asks to be spared.
                var hop = state == SessionState.Done && previous is { } p && p.IsWorking()
                          && top?.Decayed != true && !_reduceMotion();
                var asleep = false;
                if (scenes)
                {
                    if (ClawdScenes.Asleep(_lastBusy, now)) asleep = true;
                    else NextWake = _lastBusy + ClawdScenes.SleepsAfter;
                }
                return Publish(new MascotPlan { Kind = MascotPlanKind.Resting, AgentId = agent, Hop = hop, Asleep = asleep && !hop });
            }
        }
    }

    /// Two or more agents live at once: their marks sit side by side, no words. Exactly
    /// one working agent animates — Claude wins (it has a real walk cycle), otherwise
    /// the most urgent working one. Everyone else shows the plain resting mark; a
    /// waiting session still carries its amber/blue dot.
    private MascotPlan RenderMulti(IReadOnlyList<(string AgentId, SessionState State)> row)
    {
        StopWords();
        _sadUntil = 0;
        _previousTopState = Top?.State;
        var working = row.Where(r => r.State.IsWorking()).Select(r => r.AgentId).ToList();
        var animator = working.Contains("claude") ? "claude" : working.FirstOrDefault();
        var parts = row.Select(r => new MascotPart(
            r.AgentId, r.State,
            r.State switch
            {
                SessionState.Permission => MascotDot.Amber,
                SessionState.Question => MascotDot.Question,
                _ => MascotDot.None,
            },
            r.State.IsWorking() && r.AgentId == animator)).ToList();
        var now = _clock();
        var pace = animator is null ? 1 : Pace(_sessions.FirstOrDefault(s => s.AgentId == animator), now);
        return new MascotPlan
        {
            Kind = MascotPlanKind.Multi,
            AgentId = animator ?? row[0].AgentId,
            Parts = parts,
            AnimatorId = animator,
            Pace = pace,
            ReelKey = animator is null ? "" : (_hasScenes(animator) ? $"{animator} scenes" : animator),
        };
    }

    private MascotPlan Publish(MascotPlan plan)
    {
        Plan = plan;
        return plan;
    }

    /// The scene Clawd's reel should cut to at the end of the one playing: re-chosen
    /// from whatever `agentId`'s most urgent session is doing by then.
    public ClawdScene SceneFor(string agentId)
    {
        var now = _clock();
        var s = _sessions.FirstOrDefault(x => x.AgentId == agentId);
        return s is null ? ClawdScene.Walk : ClawdScenes.Scene(SceneInput(s, now), now, Tempo.Stalled(s.Id, now));
    }

    /// The tempo a working session's loop plays at; 1 for anything else.
    public double Pace(Session? session, double now)
        => session is null || !session.State.IsWorking() ? 1 : Tempo.Multiplier(session.Id, now);

    private void BeginSad(double now) => _sadUntil = now + ClawdScenes.SadFor;

    /// True once when a session's failed-subagent count has grown since it was last
    /// seen. A row's first sighting is history, not news.
    public static bool SubagentFailed(Session s, Dictionary<string, int> seen)
    {
        var had = seen.TryGetValue(s.Id, out var before);
        seen[s.Id] = s.FailedSubagents;
        return had && s.FailedSubagents > before;
    }

    /// A word that says what the session is actually doing, in place of the rotating
    /// verbs. Null means "rotate as usual".
    public static string? FixedWord(Session? session) => session is { IsCompacting: true } ? "Compacting" : null;

    private void StartWords()
    {
        if (WordsRotate) return;
        WordsRotate = true;
        RotateWord();
    }

    private void StopWords()
    {
        WordsRotate = false;
        Word = "";
    }

    /// The next verb, never the one showing.
    public void RotateWord()
    {
        var choices = ThinkingWords.Where(w => w != Word).ToList();
        Word = choices.Count == 0 ? "Thinking" : choices[_rng.Next(choices.Count)];
    }

    /// What `ClawdScenes.Scene` reads from a session.
    public static ClawdSceneInput SceneInput(Session s, double now) =>
        new(s.State.ToMascot(), s.Label, s.Activity, s.Ts, s.Signals.Sweating(now));
}

public static class SessionMascot
{
    /// The protocol's seven words, as the mascot reads them.
    public static MascotState ToMascot(this SessionState s) => s switch
    {
        SessionState.Thinking => MascotState.Thinking,
        SessionState.Tool => MascotState.Tool,
        SessionState.Permission => MascotState.Permission,
        SessionState.Question => MascotState.Question,
        SessionState.Done => MascotState.Done,
        SessionState.Error => MascotState.Error,
        _ => MascotState.Idle,
    };
}
