using AgentBar.Core.Games;

namespace AgentBar.Core.Mascot;

/// The decisions behind the island mascot's small signs of life — where its eyes
/// point, when it blinks, when a finish earns a sparkle, and what a poke turns
/// into. Pure on purpose: every clock and every pointer position is passed in, so
/// all of it can be read (and tested) without a panel, a timer or a screen.
/// The island mascot is what puts the answers on the island, and only there — the
/// tray mark is a status glyph among other status glyphs, and a crab in it looking
/// around would be the one thing in the tray that moves for no reason.
public static class MascotPersonality
{
    /// On for a new install, off for everyone who had AgentBar before it existed.
    /// It stays inside the pill and the open panel and the largest motion is a pupil
    /// moving by one point, but with it on the blink plays whenever the pill shows
    /// Clawd at rest, and a click on a row's mark pokes it instead of jumping to the
    /// session. For someone who already relies on that click, both are a change
    /// nobody asked for, so an existing install keeps it off (a missing key reads
    /// false) until switched on in Settings ▸ General. Someone meeting AgentBar for
    /// the first time relies on nothing yet, and the mascot is most of its charm.
    /// Windows' "Show animations" off (the Reduce Motion equivalent) turns all of it
    /// off whatever the switch says.
    public static class Prefs
    {
        public const string Key = "islandMascotPersonality";

        public static bool Enabled(IPrefsStore d) => d.GetBool(Key) ?? false;
        public static void SetEnabled(IPrefsStore d, bool value) => d.SetBool(Key, value);

        /// Called once, before anything at launch has written a preference: an
        /// empty domain (the keys the settings held when the app started; null for
        /// none at all) is a copy that has never run on this account. Returns
        /// whether it switched the personality on.
        public static bool SeedForNewInstall(IPrefsStore d, IReadOnlyCollection<string>? domain)
        {
            if (!(domain is null || domain.Count == 0) || d.GetBool(Key) is not null) return false;
            d.SetBool(Key, true);
            return true;
        }
    }

    /// Whether any of it plays. Reduce Motion is not a preference to weigh against
    /// the switch — it is the user saying motion costs them something — so it
    /// wins outright, and with it the blink goes too: a mascot that only blinks
    /// would be a half-measure nobody asked for.
    public static bool Plays(bool enabled, bool reduceMotion) => enabled && !reduceMotion;

    /// Where the pupils sit, in whole steps of one point each way. Pixel art has
    /// no half-glance: an eye is either where it was drawn or one step over.
    public readonly record struct Pupil(int Dx, int Dy)
    {
        public static readonly Pupil Ahead = new(0, 0);
    }

    // MARK: - Gaze

    /// The eyes follow the pointer — while it is near, while it moves, and with
    /// enough hysteresis that a pointer sitting on a boundary does not make them
    /// twitch at the poll's eight hertz.
    ///
    /// Each axis is decided on its own from the direction to the pointer (the unit
    /// vector, so distance never tips an axis on its own): a component has to pass
    /// `Engage` to move the eye that way and drop under `Release` to bring it
    /// back. The gap between the two is the smoothing; there is no easing to run,
    /// because there is nothing between "here" and "one point over" to ease
    /// through.
    public sealed class Gaze
    {
        /// Beyond this many points the pointer is somewhere else entirely and the
        /// eyes look ahead. The pill sits at the top of the screen, so anything
        /// inside this is the top band of the screen — where the user is reaching for it.
        public const double Reach = 320;
        /// Already following: let it wander a little further before giving up, or
        /// a pointer parked at the edge of reach flips the eyes on every tick.
        public const double ReleaseReach = 380;
        /// On top of the mark itself there is no direction worth turning to; the
        /// eyes hold whatever they were doing.
        public const double OnTop = 6;
        public const double Engage = 0.45;
        public const double Release = 0.28;
        /// A pointer that stops is no longer interesting. After this long without
        /// moving the eyes drift back ahead — a glance, not a stare.
        public const double BoredAfter = 4;

        public Pupil Pupil { get; private set; } = Pupil.Ahead;
        private (double X, double Y)? _lastPointer;
        private double _lastMoved = double.NegativeInfinity;

        /// One poll. `dx`/`dy` run from the mark to the pointer, y up; `pointer`
        /// is the pointer's own position, so "has it moved" does not depend on the
        /// mark staying put. Returns the pupil to draw.
        public Pupil Follow(double dx, double dy, (double X, double Y) pointer, double now)
        {
            if (_lastPointer is { } last && last.X == pointer.X && last.Y == pointer.Y)
            {
                // Still. Hold until bored.
            }
            else
            {
                _lastMoved = now;
            }
            _lastPointer = pointer;
            var distance = Math.Sqrt(dx * dx + dy * dy);
            var following = Pupil != Pupil.Ahead;
            if (now - _lastMoved > BoredAfter || distance > (following ? ReleaseReach : Reach))
            {
                Pupil = Pupil.Ahead;
                return Pupil;
            }
            if (!(distance > OnTop)) return Pupil;
            Pupil = new Pupil(Step(dx / distance, Pupil.Dx), Step(dy / distance, Pupil.Dy));
            return Pupil;
        }

        /// The pill is not on screen, or not the mascot's: eyes ahead, and the next
        /// look starts fresh rather than from a pointer seen minutes ago.
        public void Rest()
        {
            Pupil = Pupil.Ahead;
            _lastPointer = null;
        }

        /// Where the eyes go to look at something that is not the pointer — the
        /// window of a session waiting on the person. No reach and no boredom: it
        /// is wherever it is, on this display or another, and it stays interesting
        /// for as long as it waits. The same hysteresis as the pointer, from
        /// `current`, so a window straddling a diagonal does not flip the eyes.
        public static Pupil Toward(double dx, double dy, Pupil current)
        {
            var distance = Math.Sqrt(dx * dx + dy * dy);
            if (!(distance > OnTop)) return current;
            return new Pupil(Step(dx / distance, current.Dx), Step(dy / distance, current.Dy));
        }

        public static int Step(double component, int current)
        {
            var sign = component < 0 ? -1 : 1;
            var magnitude = Math.Abs(component);
            if (current == sign) return magnitude >= Release ? sign : 0;
            return magnitude >= Engage ? sign : 0;
        }
    }

    // MARK: - Blink

    /// An occasional blink, read off the same poll — no timer of its own. Closed
    /// for `Length`, which at the poll's 0.12 s is one or two ticks: long enough
    /// to see, short enough to read as a blink and not a wink.
    public sealed class Blink
    {
        public const double Length = 0.15;
        /// Seconds between blinks. Irregular on purpose: anything metronomic in
        /// the corner of the eye gets noticed as a metronome.
        public static readonly (double Min, double Max) Gaps = (3.5, 7);

        public double NextAt { get; private set; }
        private double _openAt = double.NegativeInfinity;

        public Blink(double firstAt) { NextAt = firstAt; }

        public bool Closed(double now, Func<double>? gap = null)
        {
            if (now < _openAt) return true;
            if (now < NextAt) return false;
            _openAt = now + Length;
            NextAt = now + (gap ?? RandomGap)();
            return true;
        }

        private static double RandomGap() => Gaps.Min + Random.Shared.NextDouble() * (Gaps.Max - Gaps.Min);
    }

    // MARK: - Celebration

    /// Whether a finish earns the pill's sparkle. Not every finish does, and that
    /// is the whole design: Claude Code enters `done` after every turn, so a
    /// fifty-turn conversation is fifty finishes, and a sparkle on each would be
    /// the 1.17.0 banner mistake drawn smaller (see CLAUDE.md, rule 2). Three
    /// conditions, all of them:
    ///
    /// - the turn was real work — `MinWork` from the first working tick to `done`.
    ///   A chat reply takes seconds; a task takes minutes. Waits on the user
    ///   (approval, a question) stay inside the turn, because the turn is what
    ///   finished.
    /// - this session has not had one for `PerSession`, so a run of long tasks in
    ///   one conversation still gets a handful an hour, not one each;
    /// - nothing else sparkled in the last `AnySession`, so two sessions ending
    ///   together make one sparkle, not a firework.
    ///
    /// The edge is the mascot's done-hop and the sound player's done cue,
    /// deliberately: working → done, reported rather than decayed by a watchdog, and
    /// never a file that first appears already done.
    public sealed class Celebrations
    {
        public readonly record struct Sample(string Id, MascotState State, bool Decayed = false);

        public const double MinWork = 90;
        public const double PerSession = 15 * 60;
        public const double AnySession = 20;

        private Dictionary<string, MascotState> _previous = new();
        private Dictionary<string, double> _workingSince = new();
        private Dictionary<string, double> _lastFor = new();
        private double _lastAny = double.NegativeInfinity;

        /// One store tick. True when the pill should sparkle now.
        public bool Observe(IEnumerable<Sample> samples, double now)
        {
            var list = samples.ToList();
            var fire = false;
            foreach (var s in list)
            {
                var hadPrev = _previous.TryGetValue(s.Id, out var prev);
                if (s.State.IsWorking() && !_workingSince.ContainsKey(s.Id)) _workingSince[s.Id] = now;
                if (s.State == MascotState.Done && hadPrev && prev.IsWorking() && !s.Decayed
                    && _workingSince.TryGetValue(s.Id, out var since) && now - since >= MinWork
                    && now - (_lastFor.TryGetValue(s.Id, out var lf) ? lf : double.NegativeInfinity) >= PerSession
                    && now - _lastAny >= AnySession)
                {
                    _lastFor[s.Id] = now;
                    _lastAny = now;
                    fire = true;
                }
                if (s.State.IsFinished()) _workingSince.Remove(s.Id);
                _previous[s.Id] = s.State;
            }
            // Forget sessions that are gone. The per-session cooldown goes with
            // them: a new session under an old id is a new conversation.
            var live = list.Select(s => s.Id).ToHashSet();
            _previous = _previous.Where(p => live.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value);
            _workingSince = _workingSince.Where(p => live.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value);
            _lastFor = _lastFor.Where(p => live.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value);
            return fire;
        }

        /// A celebration that earned itself some other way (a `Comeback`) asks the
        /// same throttle: once per session per `PerSession`, and never within
        /// `AnySession` of another. True when it may play now, and counted if so.
        public bool Allow(string id, double now)
        {
            if (now - (_lastFor.TryGetValue(id, out var lf) ? lf : double.NegativeInfinity) < PerSession
                || now - _lastAny < AnySession) return false;
            _lastFor[id] = now;
            _lastAny = now;
            return true;
        }
    }

    // MARK: - Pokes

    /// What a click on a mark in the open panel turns into. Purely cosmetic — the
    /// mark swallows the click and nothing is focused, answered or opened. One
    /// poke squishes; `DizzyAfter` pokes inside `Window` make it dizzy, and while
    /// it is dizzy further pokes do nothing, so hammering it is one dizzy beat and
    /// not a queue of them.
    public sealed class Pokes
    {
        public enum Reaction { Squish, Dizzy }

        public static double Length(Reaction r) => r == Reaction.Squish ? 0.35 : 1.0;

        public const double Window = 1.2;
        public const int DizzyAfter = 3;

        private List<double> _recent = new();
        private (Reaction Reaction, double Since)? _playing;

        /// A click landed. Null while a dizzy beat is still running.
        public Reaction? Poke(double now)
        {
            if (_playing is { } p && p.Reaction == Reaction.Dizzy && now - p.Since < Length(p.Reaction))
                return null;
            _recent = _recent.Where(t => now - t < Window).Append(now).ToList();
            var reaction = _recent.Count >= DizzyAfter ? Reaction.Dizzy : Reaction.Squish;
            if (reaction == Reaction.Dizzy) _recent = new();
            _playing = (reaction, now);
            return reaction;
        }

        /// What is still playing, and how far into it — so a row rebuilt by the
        /// next store tick picks the reaction up where the old row left it.
        public (Reaction Reaction, double Elapsed)? Current(double now)
        {
            if (_playing is not { } p || now - p.Since >= Length(p.Reaction)) return null;
            return (p.Reaction, now - p.Since);
        }
    }

    // MARK: - Greeting

    /// Clawd waves once when AgentBar starts — the one moment the pill appearing is
    /// news, because the user just launched it. Once per launch and only at that
    /// moment: if the pill is not there to wave from (hidden while nothing runs,
    /// hidden while away, the panel open, a flash on it, a session already
    /// working), the hello is skipped for the whole launch rather than saved up.
    /// A wave on some later peek would be a greeting nobody arrived for.
    public sealed class Greeting
    {
        /// The first chance decides, whichever way it goes.
        public bool Asked { get; private set; }

        public static bool ShouldGreet(bool pillVisible, bool collapsed, bool flashing, bool working, bool alreadyGreeted)
            => !alreadyGreeted && pillVisible && collapsed && !flashing && !working;

        /// The launch's one chance. True at most once, ever, for this value. `plays`
        /// is `MascotPersonality.Plays` — with the switch off or Reduce Motion on,
        /// the chance is spent all the same: switching it on later is not a launch.
        public bool Consider(bool plays, bool pillVisible, bool collapsed, bool flashing, bool working)
        {
            var result = plays && ShouldGreet(pillVisible, collapsed, flashing, working, Asked);
            Asked = true;
            return result;
        }

        /// Frame length: six frames of the wave, about a second.
        public const double FrameLength = 0.17;
    }
}
