using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Media;
using System.Windows.Media;
using AgentBar.Core.Extras;
using AgentBar.Core.Games;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;
using AgentBar.Games;

namespace AgentBar.Extras;

/// The sounds: synthesized retro-console cues (`SoundSynth`) for the moments a session
/// wants the person, or the person's own files (`SoundPack`). Off by default; silent while
/// the screen is locked; edges only (`SoundEdges`); a cooldown (`SoundGate`).
///
/// A synthesized cue is played as an in-memory WAV through `SoundPlayer` — one player, so
/// a new cue interrupts the last, as the macOS player node's `.interrupts` does. Nothing
/// holds the audio device between cues: `SoundPlayer` opens it per play and lets go. A
/// custom file plays through WPF's `MediaPlayer` (Media Foundation: wav, mp3, wma, m4a),
/// which is also what times a compressed file — one longer than three seconds is never
/// played, and the built-in cue plays instead.
public sealed class SoundCenter : ISounds, IDisposable
{
    private readonly IPrefsStore _prefs;
    private readonly Func<bool> _locked;
    private readonly SoundEdges _edges = new();
    private readonly SoundGate _gate = new();
    private readonly SoundPlayer _player = new();
    private readonly Dictionary<(object Key, int Volume), byte[]> _wavs = new();
    /// A user's file per cue, with the listing entry it was judged from — a file
    /// replaced, resized or removed no longer matches and is judged again. A refusal is
    /// remembered too, so a too-long `done.mp3` is judged once per change rather than
    /// on every turn.
    private readonly Dictionary<SoundCue, (SoundPack.Entry Entry, bool Playable)> _custom = new();
    private MediaPlayer? _media;

    public Func<string, bool> IsLookingAt { get; set; } = _ => false;

    public SoundCenter(IPrefsStore prefs, Func<bool> locked)
    {
        _prefs = prefs;
        _locked = locked;
        GameSounds.Requested += PlayGame;
    }

    public bool Enabled
    {
        get => ExtrasPrefs.Read(_prefs).SoundsEnabled;
        set => _prefs.SetBool(ExtrasPrefs.Keys.SoundsEnabled, value);
    }

    /// Edge detection over a fresh session snapshot, from the store's change.
    public void Observe(IReadOnlyList<Session> sessions)
    {
        if (_edges.Observe(sessions, IsLookingAt) is { } cue) Play(cue);
    }

    /// The Settings "Test" button and volume slider audition.
    public void Preview() => Play(SoundCue.Done, cooldown: 0, force: true);

    /// An answer from a surface actually reached disk. User-initiated, so no cooldown —
    /// but still silent when sounds are off or the screen is locked.
    public void PlayAck() => Play(SoundCue.Ack, cooldown: 0);

    /// A click that did not land. The system's own beep, like `NSSound.beep` — it is the
    /// one sound that plays with the cues switched off, because it is the only cue that
    /// the click failed, and the person made the click.
    public void Beep() => SystemSounds.Beep.Play();

    /// A game's blip. Silent unless sounds are on; no cooldown.
    private void PlayGame(GameSound sound)
    {
        var p = ExtrasPrefs.Read(_prefs);
        if (!p.SoundsEnabled || _locked()) return;
        PlayWav(sound, () => SoundSynth.Render(sound), p.SoundVolume * 0.6);
    }

    private void Play(SoundCue cue, double cooldown = 1.0, bool force = false)
    {
        var p = ExtrasPrefs.Read(_prefs);
        if (!_gate.ShouldPlay(cue, Environment.TickCount64 / 1000.0, p.SoundsEnabled, _locked(), cooldown, force)) return;
        var volume = p.SoundVolume * 0.9;
        if (CustomFile(cue) is { } path)
        {
            PlayFile(path, cue, volume);
            return;
        }
        PlayWav(cue, () => SoundSynth.Render(cue), volume);
    }

    private void PlayWav(object key, Func<float[]> render, double volume)
    {
        var v = (int)Math.Round(volume * 100);
        if (!_wavs.TryGetValue((key, v), out var wav)) _wavs[(key, v)] = wav = SoundSynth.Wav(render(), v / 100.0);
        try
        {
            _player.Stop();
            _player.Stream = new MemoryStream(wav, writable: false);
            _player.Play();
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or TimeoutException)
        {
            Debug.WriteLine("AgentBar: sound failed: " + e.Message);
        }
    }

    /// Per play, the user's file when there is one that may be played. Listing a folder
    /// of a handful of files is cheaper than any way of watching it, and cues are seconds
    /// apart at the very least.
    private string? CustomFile(SoundCue cue)
    {
        if (!SoundPack.Resolve(SoundPack.Listing()).TryGetValue(cue, out var choice) || choice.Refused is not null)
        {
            _custom.Remove(cue);
            return null;
        }
        var path = Path.Combine(SoundPack.Directory(), choice.Entry.Name);
        if (_custom.TryGetValue(cue, out var cached) && cached.Entry == choice.Entry)
            return cached.Playable ? path : null;
        // A WAV is judged from its header here; anything else when the player opens it.
        var playable = !path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) || SoundPack.ProbeWav(path) is null;
        _custom[cue] = (choice.Entry, playable);
        if (!playable) Debug.WriteLine($"AgentBar: not playing {choice.Entry.Name}; using the built-in cue");
        return playable ? path : null;
    }

    private void PlayFile(string path, SoundCue cue, double volume)
    {
        _media?.Close();
        var media = new MediaPlayer { Volume = volume };
        _media = media;
        media.MediaOpened += (_, _) =>
        {
            // The duration is known only once the file is open, and checked before a
            // sample is heard: a ten-minute song renamed done.mp3 is never played.
            if (!media.NaturalDuration.HasTimeSpan || media.NaturalDuration.TimeSpan.TotalSeconds > SoundPack.MaxSeconds)
            {
                media.Close();
                if (_custom.TryGetValue(cue, out var c)) _custom[cue] = (c.Entry, false);
                PlayWav(cue, () => SoundSynth.Render(cue), volume);
                return;
            }
            media.Play();
        };
        media.MediaFailed += (_, _) =>
        {
            if (_custom.TryGetValue(cue, out var c)) _custom[cue] = (c.Entry, false);
            PlayWav(cue, () => SoundSynth.Render(cue), volume);
        };
        media.MediaEnded += (_, _) => media.Close();
        media.Open(new Uri(path, UriKind.Absolute));
    }

    /// The line under "Your own sounds" in Settings.
    public static string Summary() => SoundPack.Summary(SoundPack.Listing(), e =>
        e.Name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)
            ? SoundPack.ProbeWav(Path.Combine(SoundPack.Directory(), e.Name)) : null);

    public void Dispose()
    {
        GameSounds.Requested -= PlayGame;
        _media?.Close();
        _player.Dispose();
    }
}
