using AgentBar.Core.Games;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Extras;

/// The raw values are also the file names a custom sound is found under — renaming a
/// case renames somebody's file out from under them. See `SoundPack`.
public enum SoundCue { Permission, Question, Done, Ack }

public static class SoundCues
{
    public static readonly IReadOnlyList<SoundCue> All = new[] { SoundCue.Permission, SoundCue.Question, SoundCue.Done, SoundCue.Ack };

    public static string Raw(this SoundCue c) => c switch
    {
        SoundCue.Permission => "permission",
        SoundCue.Question => "question",
        SoundCue.Done => "done",
        _ => "ack",
    };

    public static SoundCue? FromRaw(string raw) => All.Cast<SoundCue?>().FirstOrDefault(c => c!.Value.Raw() == raw);
}

/// Edge detection over a fresh session snapshot (`SoundCenter.observe` on macOS): which
/// cue, if any, this tick earns. Edges observed while sounds are off or the screen is
/// locked are swallowed by the player, not queued — no burst on unlock.
public sealed class SoundEdges
{
    /// Previous state per session id. `primed` guards the launch snapshot: sessions that
    /// already exist when the app starts are old news, not events.
    private Dictionary<string, SessionState> _last = new(StringComparer.Ordinal);
    private bool _primed;

    public SoundCue? Observe(IReadOnlyList<Session> sessions, Func<string, bool>? isLookingAt = null)
    {
        isLookingAt ??= _ => false;
        var now = new Dictionary<string, SessionState>(StringComparer.Ordinal);
        foreach (var s in sessions) now.TryAdd(s.Id, s.State);
        var last = _last;
        _last = now;
        if (!_primed)
        {
            _primed = true;
            return null;
        }
        var decayed = sessions.Where(s => s.Decayed).Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        var fired = new HashSet<SoundCue>();
        foreach (var (id, state) in now)
        {
            SessionState? prev = last.TryGetValue(id, out var p) ? p : null;
            // The person is looking at this session's own window: it already shows them.
            if (isLookingAt(id)) continue;
            // prev == null counts: a session appearing mid-permission is news.
            if (state == SessionState.Permission && prev != SessionState.Permission) fired.Add(SoundCue.Permission);
            if (state == SessionState.Question && prev != SessionState.Question) fired.Add(SoundCue.Question);
            // Same condition as the mascot's done-hop; a file appearing already done (or
            // question→done) stays silent, and so does a watchdog-decayed "done" — a
            // guess is not a finish. A deleted file is no cue.
            if (state == SessionState.Done && prev is { } was && was.IsWorking() && !decayed.Contains(id))
                fired.Add(SoundCue.Done);
            // A failed turn is finished, but it is not a "ta-da" — no cue at all rather
            // than a celebration over an error.
        }
        // One tick, one sound — most urgent wins.
        foreach (var cue in new[] { SoundCue.Permission, SoundCue.Question, SoundCue.Done })
            if (fired.Contains(cue)) return cue;
        return null;
    }
}

/// Whether a cue may sound now: the switch, the lock, the cooldown. Pure so it is tested.
public sealed class SoundGate
{
    private readonly Dictionary<SoundCue, double> _lastPlayed = new();

    /// `cooldown` coalesces sessions finishing on adjacent ticks (a file event and the
    /// 2 s poll can split one "everyone finished" moment) into a single cue. `force` is
    /// the Settings "Test" button, which plays with the switch off.
    public bool ShouldPlay(SoundCue cue, double now, bool enabled, bool locked, double cooldown = 1.0, bool force = false)
    {
        if (!force && !enabled) return false;
        if (locked) return false;
        if (cooldown > 0 && _lastPlayed.TryGetValue(cue, out var t) && now - t < cooldown) return false;
        _lastPlayed[cue] = now;
        return true;
    }
}

/// Synthesized retro-console cues for the moments a session wants the user: needs
/// approval, asks a question, finishes. No audio assets — four short C-major motifs are
/// rendered to PCM in code. Off by default (a status app must not start beeping after
/// an update); silent while the screen is locked; edges only, so a burst of ticks never
/// becomes a drum roll.
///
/// Windows plays them as in-memory WAVs (`System.Media.SoundPlayer` takes nothing
/// else), so the volume is baked into the samples rather than set on a player node.
public static class SoundSynth
{
    public const int SampleRate = 44_100;

    /// One note of a cue: band-limited square or triangle, linear attack, exponential
    /// decay, normalized to `Peak` so unit master gain cannot clip.
    public readonly record struct Note(double Freq, bool Square, bool Detune, double DurMs, double GapMs,
                                       double AttackMs, double DecayTauMs, float Peak);

    /// Four related motifs in C major. Permission and done share the square timbre (its
    /// C6→G5 is done's arpeggio top, reversed); question and ack share the triangle.
    /// Contours stay distinct: falling pair, rising pair, rising triple, single tick.
    public static IReadOnlyList<Note> Spec(SoundCue cue) => cue switch
    {
        SoundCue.Permission => new[] // "knock": descending fourth, firm
        {
            new Note(1046.50, true, true, 100, 40, 3, 60, 0.28f),
            new Note(783.99, true, true, 160, 0, 3, 90, 0.26f),
        },
        SoundCue.Question => new[] // "hm?": rising fourth, soft — rising reads as a question
        {
            new Note(659.25, false, false, 90, 30, 5, 55, 0.30f),
            new Note(880.00, false, false, 180, 0, 5, 110, 0.30f),
        },
        SoundCue.Done => new[] // "ta-da": rising C-major arpeggio
        {
            new Note(523.25, true, true, 70, 0, 3, 45, 0.20f),
            new Note(659.25, true, true, 70, 0, 3, 45, 0.20f),
            new Note(783.99, true, true, 190, 0, 3, 110, 0.24f),
        },
        _ => new[] // tiny confirm tick for an answer that reached disk
        {
            new Note(1046.50, false, false, 45, 0, 2, 18, 0.22f),
        },
    };

    private static Note Blip(double f, int ms, bool square = true, int gap = 0, float peak = 0.18f) =>
        new(f, square, false, ms, gap, 2, ms * 0.6, peak);

    /// The island games' blips. Quieter and shorter than the cues, and kept out of
    /// `SoundCue`: they are not about agents, and a sound pack has no business replacing
    /// them. Bug Hunt's are its own tunes, written here, not anyone else's jingles.
    public static IReadOnlyList<Note> Spec(GameSound sound) => sound switch
    {
        GameSound.Hit => new[] { new Note(1318.51, true, false, 40, 0, 1, 14, 0.16f) },
        GameSound.Token => new[]
        {
            new Note(1567.98, false, false, 50, 0, 2, 25, 0.20f),
            new Note(2093.00, false, false, 80, 0, 2, 40, 0.20f),
        },
        GameSound.Lost => new[]
        {
            new Note(392.00, true, true, 110, 0, 2, 70, 0.22f),
            new Note(261.63, true, true, 220, 0, 2, 140, 0.22f),
        },
        GameSound.Over => new[]
        {
            new Note(523.25, true, true, 130, 20, 3, 80, 0.20f),
            new Note(392.00, true, true, 130, 20, 3, 80, 0.20f),
            new Note(261.63, true, true, 320, 0, 3, 200, 0.22f),
        },
        GameSound.Shot => new[] { Blip(146.83, 30, peak: 0.2f), Blip(98.0, 60, peak: 0.16f) },
        // The hit, then the whistle down.
        GameSound.Fall => new[] { Blip(1318.51, 40, peak: 0.16f) }
            .Concat(Enumerable.Range(0, 9).Select(i => Blip(1760 * Math.Pow(0.86, i), 55, square: false, peak: 0.14f))).ToArray(),
        GameSound.Thump => new[] { Blip(110, 70, peak: 0.2f), Blip(82.41, 90, peak: 0.16f) },
        GameSound.FlyAway => new[] { Blip(523.25, 70), Blip(659.25, 70), Blip(783.99, 70), Blip(1046.5, 140) },
        GameSound.Laugh => new[]
        {
            Blip(392, 70, gap: 30), Blip(349.23, 70, gap: 30), Blip(392, 70, gap: 30),
            Blip(349.23, 70, gap: 30), Blip(329.63, 160),
        },
        GameSound.Retrieve => new[] { Blip(659.25, 80), Blip(783.99, 80), Blip(987.77, 160) },
        GameSound.RoundClear => new[]
        {
            Blip(523.25, 90), Blip(659.25, 90), Blip(783.99, 90), Blip(1046.5, 90), Blip(783.99, 90), Blip(1046.5, 240),
        },
        GameSound.Perfect => new[]
        {
            Blip(783.99, 80), Blip(1046.5, 80), Blip(1318.51, 80), Blip(1567.98, 160, gap: 40),
            Blip(1318.51, 80), Blip(1567.98, 80), Blip(2093.0, 280),
        },
        _ => Array.Empty<Note>(),
    };

    public static float[] Render(SoundCue cue) => Render(Spec(cue));
    public static float[] Render(GameSound sound) => Render(Spec(sound));

    /// Renders notes to mono float samples: 10 ms lead-in silence (absorbs the audio
    /// device spinning up and a Bluetooth route waking), then the notes back to back.
    public static float[] Render(IReadOnlyList<Note> notes)
    {
        var leadIn = (int)(SampleRate * 0.010);
        var total = leadIn + notes.Sum(n => (int)(SampleRate * (n.DurMs + n.GapMs) / 1000));
        var data = new float[total];
        var cursor = leadIn;
        foreach (var note in notes)
        {
            var n = (int)(SampleRate * note.DurMs / 1000);
            RenderNote(note, data, cursor, n);
            cursor += n + (int)(SampleRate * note.GapMs / 1000);
        }
        return data;
    }

    private static void RenderNote(Note note, float[] outp, int offset, int count)
    {
        var dur = (double)count / SampleRate;
        var attack = note.AttackMs / 1000;
        var tau = note.DecayTauMs / 1000;
        // Band-limited additive synthesis — harmonics stop at 12 kHz, which is what keeps
        // a square pleasant instead of aliased-harsh.
        double Raw(double f, double t)
        {
            var v = 0.0;
            var k = 1.0;
            if (note.Square)
            {
                while (k * f <= 12_000) { v += Math.Sin(2 * Math.PI * k * f * t) / k; k += 2; }
            }
            else
            {
                var sign = 1.0;
                while (k * f <= 12_000)
                {
                    v += sign * Math.Sin(2 * Math.PI * k * f * t) / (k * k);
                    sign = -sign;
                    k += 2;
                }
            }
            return v;
        }
        var fLow = note.Freq * Math.Pow(2, -3.0 / 1200);
        var fHigh = note.Freq * Math.Pow(2, 3.0 / 1200);
        float peak = 0;
        for (var i = 0; i < count && offset + i < outp.Length; i++)
        {
            var t = (double)i / SampleRate;
            var env = t < attack ? t / attack : Math.Exp(-(t - attack) / tau);
            var remaining = dur - t;
            if (remaining < 0.008) env *= Math.Max(0, remaining / 0.008); // declick fade
            var sample = note.Detune ? (Raw(fLow, t) + Raw(fHigh, t)) * 0.5 : Raw(note.Freq, t);
            var v = (float)(sample * env);
            outp[offset + i] = v;
            peak = Math.Max(peak, Math.Abs(v));
        }
        // Normalize to the spec'd peak: sets loudness and guarantees headroom.
        if (peak <= 0) return;
        var scale = note.Peak / peak;
        for (var i = 0; i < count && offset + i < outp.Length; i++) outp[offset + i] *= scale;
    }

    /// The samples as a 16-bit PCM mono WAV, scaled by `volume` (0…1).
    public static byte[] Wav(float[] samples, double volume, int sampleRate = SampleRate)
    {
        var gain = (float)Math.Clamp(volume, 0, 1);
        var dataBytes = samples.Length * 2;
        using var ms = new MemoryStream(44 + dataBytes);
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8.ToArray());
        w.Write(36 + dataBytes);
        w.Write("WAVE"u8.ToArray());
        w.Write("fmt "u8.ToArray());
        w.Write(16);
        w.Write((short)1);          // PCM
        w.Write((short)1);          // mono
        w.Write(sampleRate);
        w.Write(sampleRate * 2);    // byte rate
        w.Write((short)2);          // block align
        w.Write((short)16);         // bits
        w.Write("data"u8.ToArray());
        w.Write(dataBytes);
        foreach (var s in samples)
            w.Write((short)Math.Round(Math.Clamp(s * gain, -1f, 1f) * short.MaxValue));
        w.Flush();
        return ms.ToArray();
    }
}
