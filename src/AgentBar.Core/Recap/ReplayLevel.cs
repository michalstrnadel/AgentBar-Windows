using AgentBar.Core.Mascot;
using AgentBar.Core.Text;

namespace AgentBar.Core.Recap;

/// A turn as a little side-scrolling level: Clawd walks from one tool call to the
/// next, stops at each to do what it did (a book to read, an anvil to hammer), hops
/// over the pit an error left, waits at a gate while the session waited on you,
/// and reaches a flag at the end.
///
/// Pure on purpose, like `ClawdScene`: what happened goes in, a level comes out,
/// and every number the picture is drawn from can be read and tested without
/// drawing. `ReplayRenderer` draws it; `ReplayTurn` reads what goes in.
///
/// Positions are in Clawd's own pixels (he is 12 wide, a prop makes him 22), so
/// the level is the same at every size. Times are seconds of the clip, which lasts
/// `MinSeconds`…`MaxSeconds` whatever the turn took: an hour's gap is a longer walk
/// and a sign saying so, not an hour of walking.
public static class ReplayLevel
{
    // MARK: - What goes in

    /// A tool result that came back as an error. `Tests`: the command that failed
    /// ran tests (`AwayFailure.IsTestRun`).
    public readonly record struct Failure(double At, bool Tests = false);

    // MARK: - What comes out

    public abstract record Kind
    {
        private Kind() { }

        /// One tool call, or several of the same kind in a row: a station with that
        /// tool's scene. `Word` is what it says under the station.
        public sealed record Station(ClawdScene Scene, string Word, int Count) : Kind;
        /// An error: a gap in the ground Clawd hops over.
        public sealed record Pit(bool Tests) : Kind;
        /// The session waited on you this long: a gate that opens.
        public sealed record Gate(double Waited) : Kind;
        /// The end of the turn.
        public sealed record Flag : Kind;

        public static readonly Kind TheFlag = new Flag();
    }

    /// `RealAt`: when it happened, on the turn's own clock. Clawd reaches the beat at
    /// `X0` at `Arrive` and leaves it from `X1` at `Leave` — the same place, except
    /// over a pit. `GapBefore`: real time since the beat before, shown on a sign when
    /// it was long.
    public readonly record struct Beat(Kind Kind, double RealAt, double X0, double X1, double Arrive, double Leave,
                                       double GapBefore);

    public readonly record struct Bubble(string Text, double From, double To);

    public sealed class Level
    {
        public required IReadOnlyList<Beat> Beats { get; init; }
        public required IReadOnlyList<Bubble> Bubbles { get; init; }
        public double Duration { get; init; }
        /// Tool calls left out at the start so the rest fits the clip.
        public int Earlier { get; init; }
        /// What happened, for the words around the level.
        public int Steps { get; init; }
        public int Errors { get; init; }
        public double Waited { get; init; }
        public double RealStart { get; init; }
        public double RealEnd { get; init; }
        public double RealSeconds => Math.Max(0, RealEnd - RealStart);
        /// Where the flag stands.
        public double Length => (Beats.Count > 0 ? Beats[^1].X1 : 0) + FlagReach;
    }

    // MARK: - Tuning

    public const double MinSeconds = 8;
    public const double MaxSeconds = 15;
    /// A gap this long between two beats gets a sign: "12 min later".
    public const double SignAfter = 120;
    /// Said lines are cut to this many characters.
    public const int SaidLength = 40;
    /// Where Clawd starts walking from, and how far past his stop the flag is.
    public const double Start = 0;
    public const double FlagReach = 16;

    /// Room a station takes: Clawd with a prop is 22 pixels, and a walk between
    /// two needs some ground to read as a walk.
    public const double Spacing = 34;
    public const double PitWidth = 8;
    /// Walking pace, pixels a second, at full speed.
    public const double Pace = 44;
    public const double Act = 1.0;
    public const double Hop = 0.7;
    public const double Intro = 0.6;
    public const double Outro = 1.8;
    /// The shortest an action may get before steps are left out instead.
    public const double MinAct = 0.45;

    private readonly record struct Raw(double At, Kind Kind);

    // MARK: - Making one

    /// The level for one turn. `entries` are its tool calls and said lines,
    /// `failures` the errors that came back, `segments` what AgentBar saw the
    /// session doing (its waits become gates). `includeSaid` is off whenever the
    /// clip may leave the PC without project names: what the agent said is the
    /// most private thing in it.
    public static Level Make(IReadOnlyList<TimelinePeek.Entry> entries, IReadOnlyList<Failure>? failures = null,
                             IReadOnlyList<SessionTimeline.Segment>? segments = null, bool includeSaid = false)
    {
        failures ??= Array.Empty<Failure>();
        segments ??= Array.Empty<SessionTimeline.Segment>();
        // OrderBy is stable: at a tie, the order they came in.
        var sorted = entries.OrderBy(e => e.At).ToList();
        var realStart = sorted.Count > 0 ? sorted[0].At : segments.Count > 0 ? segments[0].Start : 0;
        var realEnd = Math.Max(sorted.Count > 0 ? sorted[^1].At : realStart,
                               failures.Count > 0 ? failures.Max(f => f.At) : realStart);

        // Every beat in the order it happened, before any positions.
        var raw = new List<Raw>();
        foreach (var e in sorted)
        {
            if (e.Item is not LiveFeed.Item.Tool tool) continue;
            raw.Add(new Raw(e.At, new Kind.Station(Scene(tool.Name), Word(tool.Name, includeSaid), 1)));
        }
        foreach (var f in failures)
            if (f.At >= realStart - 1) raw.Add(new Raw(f.At, new Kind.Pit(f.Tests)));
        foreach (var s in segments)
            if (s.Phase == SessionTimeline.Phase.Waiting && s.End > s.Start
                && s.Start >= realStart - 5 && s.Start <= realEnd + 5)
                raw.Add(new Raw(s.Start, new Kind.Gate(s.End - s.Start)));
        // Stable by time; at a tie the tool call comes before what came of it.
        raw = raw.OrderBy(r => r.At).ToList();

        // The same tool again and again is one station with a count.
        var merged = new List<Raw>();
        foreach (var r in raw)
        {
            if (merged.Count > 0 && merged[^1].Kind is Kind.Station last && r.Kind is Kind.Station next
                && last.Scene == next.Scene && last.Word == next.Word)
                merged[^1] = merged[^1] with { Kind = last with { Count = last.Count + 1 } };
            else
                merged.Add(r);
        }
        var steps = raw.Count(r => r.Kind is Kind.Station);

        // What fits: the newest beats, as many as the clip holds at the shortest
        // action. A turn of two hundred calls keeps its end and says how many came
        // before.
        var kept = merged;
        var earlier = 0;
        while (kept.Count > 1 && TimingOf(kept, GapsOf(kept)).Fixed(MinAct) > MaxSeconds)
        {
            var gone = kept[0];
            kept.RemoveAt(0);
            if (gone.Kind is Kind.Station st) earlier += st.Count;
        }

        var gaps = GapsOf(kept);
        var t = TimingOf(kept, gaps);
        // Scale everything that moves so the whole lands in the range.
        var natural = t.Total(Act, 1);
        var target = Math.Min(MaxSeconds, Math.Max(MinSeconds, natural));
        // Solve for a speed factor k: walks and actions take 1/k as long.
        var fixedPart = Intro + Outro;
        // Never slower than half pace: a short turn holds its flag longer instead.
        var k = Math.Max(0.5, (natural - fixedPart) / Math.Max(0.0001, target - fixedPart));

        var beats = new List<Beat>();
        var x = Start;
        var clock = 0.0;
        for (var i = 0; i < kept.Count; i++)
        {
            var b = kept[i];
            var distance = WalkDistance(gaps[i]);
            var walk = distance / Pace / k + (i == 0 ? Intro : 0);
            var arriveX = x + distance;
            var arrive = clock + walk;
            var beat = b.Kind switch
            {
                Kind.Pit => new Beat(b.Kind, b.At, arriveX, arriveX + PitWidth + 14, arrive, arrive + Hop / k, gaps[i]),
                Kind.Gate g => new Beat(b.Kind, b.At, arriveX, arriveX, arrive, arrive + GateHold(g.Waited) / k, gaps[i]),
                _ => new Beat(b.Kind, b.At, arriveX, arriveX, arrive, arrive + Act / k, gaps[i]),
            };
            beats.Add(beat);
            x = beat.X1;
            clock = beat.Leave;
        }
        // The flag: a last short walk, then the hold.
        var lastGap = Math.Max(0, realEnd - (kept.Count > 0 ? kept[^1].At : realEnd));
        var flagWalk = Spacing * 0.6 / Pace / k + (kept.Count == 0 ? Intro : 0);
        var flag = new Beat(Kind.TheFlag, realEnd, x + Spacing * 0.6, x + Spacing * 0.6,
                            clock + flagWalk, clock + flagWalk + Outro, lastGap);
        beats.Add(flag);
        var duration = Math.Min(MaxSeconds, Math.Max(MinSeconds, flag.Leave));

        var bubbles = new List<Bubble>();
        if (includeSaid)
        {
            // Words from before the steps that were left out stay out with them.
            var from = earlier > 0 ? (kept.Count > 0 ? kept[0].At : realStart) : double.NegativeInfinity;
            bubbles = Said(sorted.Where(e => e.At >= from), beats, duration);
        }
        var waits = segments.Where(s => s.Phase == SessionTimeline.Phase.Waiting
                                        && s.Start >= realStart - 5 && s.Start <= realEnd + 5).ToList();
        var waited = waits.Sum(s => Math.Max(0, s.End - s.Start));
        return new Level
        {
            Beats = beats, Bubbles = bubbles, Duration = duration, Earlier = earlier, Steps = steps,
            Errors = failures.Count(f => f.At >= realStart - 1), Waited = waited,
            RealStart = realStart, RealEnd = Math.Max(realEnd, waits.Count > 0 ? waits.Max(s => s.End) : realEnd),
        };
    }

    /// How long each beat's own part takes at a given action length, and the walks.
    private readonly record struct Timing(double Walks, int Stations, int Hops, double Gates)
    {
        public double Total(double act, double k) =>
            Intro + Outro + (Walks + Stations * act + Hops * Hop + Gates) / k;

        /// The clip's length with every action cut to `shortest` and walks scaled alike.
        public double Fixed(double shortest) => Total(Act, Act / shortest);
    }

    private static Timing TimingOf(List<Raw> beats, List<double> gaps)
    {
        var walks = Spacing * 0.6 / Pace;
        int stations = 0, hops = 0;
        var gates = 0.0;
        for (var i = 0; i < beats.Count; i++)
        {
            walks += WalkDistance(gaps[i]) / Pace;
            switch (beats[i].Kind)
            {
                case Kind.Station or Kind.Flag: stations++; break;
                case Kind.Pit: hops++; break;
                case Kind.Gate g: gates += GateHold(g.Waited); break;
            }
        }
        return new Timing(walks, stations, hops, gates);
    }

    /// Real time between a beat and the end of the one before — a gate ends when
    /// the wait did, so the time spent waiting is the gate's, not the next walk's.
    private static List<double> GapsOf(List<Raw> beats)
    {
        var out_ = new List<double>(beats.Count);
        for (var i = 0; i < beats.Count; i++)
        {
            if (i == 0) { out_.Add(0); continue; }
            var end = beats[i - 1].At;
            if (beats[i - 1].Kind is Kind.Gate g) end += g.Waited;
            out_.Add(Math.Max(0, beats[i].At - end));
        }
        return out_;
    }

    /// The walk to a beat: always room for Clawd and his prop, a little more for
    /// a longer gap, and never more than twice the room however long it was.
    public static double WalkDistance(double gap) =>
        Spacing + Math.Min(Spacing, 6 * Math.Log2(1 + Math.Max(0, gap) / 10));

    /// A longer wait holds the gate a little longer, never long.
    public static double GateHold(double waited) =>
        0.9 + Math.Min(1.2, 0.25 * Math.Log2(1 + Math.Max(0, waited) / 10));

    /// Said lines as bubbles over Clawd: each from the beat it was said at, held a
    /// moment, never two at once.
    private static List<Bubble> Said(IEnumerable<TimelinePeek.Entry> entries, List<Beat> beats, double duration)
    {
        var out_ = new List<Bubble>();
        foreach (var e in entries)
        {
            if (e.Item is not LiveFeed.Item.Said said) continue;
            var line = Clip(said.Text);
            if (line.Length == 0) continue;
            // The first beat at or after the moment it was said.
            var at = beats.FirstOrDefault(b => b.RealAt >= e.At) is { Kind: not null } hit ? hit.Arrive : duration - 1.6;
            var from = Math.Max(at - 0.2, out_.Count > 0 ? out_[^1].To + 0.15 : 0);
            var to = Math.Min(from + 1.6, duration);
            if (to - from < 0.8) continue;
            out_.Add(new Bubble(line, from, to));
        }
        return out_;
    }

    /// A said line at most `SaidLength` characters, cut at a word (`Handoff.clip`).
    public static string Clip(string s) => WrapRenderer.Clip(s, SaidLength);

    // MARK: - Clawd's position

    public abstract record Pose
    {
        private Pose() { }

        public sealed record Walk(int Step) : Pose;
        /// In the air over a pit, 0…1 of the hop.
        public sealed record Hop(double F) : Pose;
        public sealed record Acting(ClawdScene Scene, double Since) : Pose;
        /// At a closed gate, `Open` 0…1 as it lifts.
        public sealed record Waiting(double Open) : Pose;
        public sealed record Done(double Since) : Pose;
    }

    /// Where Clawd is at `t` (in level pixels) and what he is doing.
    public static (double X, Pose Pose) Clawd(double t, Level level)
    {
        var x = Start;
        var left = 0.0;
        foreach (var b in level.Beats)
        {
            if (t < b.Arrive)
            {
                var f = (t - left) / Math.Max(0.001, b.Arrive - left);
                var px = x + (b.X0 - x) * Math.Max(0, Math.Min(1, f));
                return (px, new Pose.Walk((int)(px / 3) % 2));
            }
            if (t < b.Leave)
            {
                var f = (t - b.Arrive) / Math.Max(0.001, b.Leave - b.Arrive);
                return b.Kind switch
                {
                    Kind.Station s => (b.X0, new Pose.Acting(s.Scene, t - b.Arrive)),
                    Kind.Pit => (b.X0 + (b.X1 - b.X0) * f, new Pose.Hop(f)),
                    Kind.Gate => (b.X0, new Pose.Waiting(Math.Max(0, Math.Min(1, (f - 0.45) / 0.45)))),
                    _ => (b.X0, new Pose.Done(t - b.Arrive)),
                };
            }
            x = b.X1;
            left = b.Leave;
        }
        return (x, new Pose.Done(t - (level.Beats.Count > 0 ? level.Beats[^1].Arrive : 0)));
    }

    // MARK: - Tools as scenes

    /// The scene for a tool's own name, as the transcript spells it (Claude Code's
    /// `Read`, Codex's `Shell`). Anything without a picture is a plain crate.
    public static ClawdScene Scene(string toolName) => toolName switch
    {
        "Bash" or "Shell" or "BashOutput" => ClawdScene.Hammer,
        "Read" or "NotebookRead" => ClawdScene.Read,
        "Edit" or "Write" or "MultiEdit" or "NotebookEdit" => ClawdScene.Type,
        "Grep" or "Glob" or "LS" => ClawdScene.Search,
        "WebFetch" or "WebSearch" or "Web" => ClawdScene.Web,
        "Agent" or "Task" or "Message" => ClawdScene.Delegate,
        _ => ClawdScene.Walk,
    };

    /// The word under a station. A tool with no scene says its own name only
    /// when names may be shown: an MCP tool's name can say whose server it is.
    public static string Word(string toolName, bool named) => Scene(toolName) switch
    {
        ClawdScene.Hammer => "Run",
        ClawdScene.Read => "Read",
        ClawdScene.Type => toolName == "Write" ? "Write" : "Edit",
        ClawdScene.Search => "Search",
        ClawdScene.Web => "Web",
        ClawdScene.Delegate => "Agent",
        _ => named && toolName.Length > 0 ? Chars.Prefix(toolName, 14) : "Tool",
    };
}
