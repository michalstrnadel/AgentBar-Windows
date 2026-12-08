using AgentBar.Core.Extras;
using AgentBar.Core.Games;
using AgentBar.Core.Sessions;
using AgentBar.Core.Tests.Surfaces;
using Entry = AgentBar.Core.Extras.SoundPack.Entry;

namespace AgentBar.Core.Tests.Extras;

/// Your own sounds. What is tested is the choosing — a directory listing in, a file per
/// cue out — and the two ceilings, because a folder is where people drop whatever they
/// have and a ten-minute song must never become the "done" cue.
public class SoundPackTests
{
    private const long Small = 40_000;

    [Fact]
    public void EachCueIsFoundUnderItsOwnName()
    {
        var got = SoundPack.Resolve(new[] { new Entry("permission.wav", Small), new Entry("question.wav", Small),
                                            new Entry("done.mp3", Small), new Entry("ack.wma", Small) });
        Assert.Equal(new SoundPack.Choice(new Entry("permission.wav", Small)), got[SoundCue.Permission]);
        Assert.Equal(new SoundPack.Choice(new Entry("question.wav", Small)), got[SoundCue.Question]);
        Assert.Equal(new SoundPack.Choice(new Entry("done.mp3", Small)), got[SoundCue.Done]);
        Assert.Equal(new SoundPack.Choice(new Entry("ack.wma", Small)), got[SoundCue.Ack]);
    }

    /// The names are a contract somebody's folder depends on.
    [Fact]
    public void TheNamesAreTheCuesRawValues() =>
        Assert.Equal(new[] { "permission", "question", "done", "ack" }, SoundCues.All.Select(c => c.Raw()));

    [Fact]
    public void AnEmptyOrMissingFolderMeansEveryCueIsAgentBars()
    {
        Assert.Empty(SoundPack.Resolve(Array.Empty<Entry>()));
        Assert.Empty(SoundPack.Listing(Path.Combine(Path.GetTempPath(), $"agentbar-no-sounds-{Guid.NewGuid():N}")));
    }

    [Fact]
    public void CaseDoesNotMatter() =>
        Assert.Equal(new SoundPack.Choice(new Entry("Done.WAV", Small)), SoundPack.Resolve(new[] { new Entry("Done.WAV", Small) })[SoundCue.Done]);

    [Fact]
    public void AnythingElseInTheFolderIsIgnored()
    {
        var got = SoundPack.Resolve(new[] { "done.ogg", "done", ".done.wav", "done.wav.txt", "finished.wav", "README.md",
                                            "done copy.wav", "done.aiff", "done.caf" }.Select(n => new Entry(n, Small)));
        Assert.Empty(got);
    }

    [Fact]
    public void MoreThanOneFileForACuePicksByExtensionOrder() =>
        Assert.Equal("done.wav", SoundPack.Resolve(new[] { new Entry("done.m4a", Small), new Entry("done.wav", Small),
                                                           new Entry("done.mp3", Small) })[SoundCue.Done].Entry.Name);

    [Fact]
    public void AFileOverTheSizeCeilingIsNeverChosen()
    {
        Assert.Equal(new SoundPack.Choice(new Entry("done.mp3", 60_000_000), SoundPack.Refusal.TooLarge),
                     SoundPack.Resolve(new[] { new Entry("done.mp3", 60_000_000) })[SoundCue.Done]);
        // …but a smaller file for the same cue still is.
        Assert.Equal(new SoundPack.Choice(new Entry("done.m4a", Small)),
                     SoundPack.Resolve(new[] { new Entry("done.wav", SoundPack.MaxBytes + 1), new Entry("done.m4a", Small) })[SoundCue.Done]);
        Assert.Null(SoundPack.Resolve(new[] { new Entry("done.wav", SoundPack.MaxBytes) })[SoundCue.Done].Refused);
    }

    // MARK: - Duration, from a real file

    private static string Wav(double seconds, int channels = 1)
    {
        var path = Path.Combine(Path.GetTempPath(), $"agentbar-cue-{Guid.NewGuid():N}.wav");
        var samples = new float[(int)(8_000 * seconds) * channels];
        for (var i = 0; i < samples.Length; i++) samples[i] = MathF.Sin(i * 0.3f) * 0.2f;
        var bytes = SoundSynth.Wav(samples, 1, 8_000);
        if (channels == 2)
        {
            // Rewrite the header as stereo at the same sample rate: half the frames.
            BitConverter.GetBytes((short)2).CopyTo(bytes, 22);
            BitConverter.GetBytes(8_000 * 4).CopyTo(bytes, 28);
            BitConverter.GetBytes((short)4).CopyTo(bytes, 32);
        }
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void AShortFileIsAccepted()
    {
        var path = Wav(0.5, channels: 2);
        try { Assert.Null(SoundPack.ProbeWav(path)); }
        finally { File.Delete(path); }
    }

    /// The whole point of the second ceiling: small enough to pass the size check, far
    /// too long to be a cue.
    [Fact]
    public void AFileLongerThanTheCeilingIsNotPlayed()
    {
        var path = Wav(SoundPack.MaxSeconds + 1);
        try { Assert.Equal(SoundPack.Refusal.TooLong, SoundPack.ProbeWav(path)); }
        finally { File.Delete(path); }
    }

    [Fact]
    public void SomethingThatIsNotASoundIsRefused()
    {
        var path = Path.Combine(Path.GetTempPath(), $"agentbar-cue-{Guid.NewGuid():N}.wav");
        File.WriteAllText(path, "not audio at all");
        try { Assert.Equal(SoundPack.Refusal.Unreadable, SoundPack.ProbeWav(path)); }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ADozenChannelsIsNotACue()
    {
        var bytes = SoundSynth.Wav(new float[800], 1, 8_000);
        BitConverter.GetBytes((short)12).CopyTo(bytes, 22);
        Assert.Null(SoundPack.WavSeconds(bytes, bytes.Length));
    }

    // MARK: - What Settings says

    [Fact]
    public void TheLineNamesWhatIsYoursAndWhatWasPassedOver()
    {
        Assert.StartsWith("All four are AgentBar's.", SoundPack.Summary(Array.Empty<Entry>(), _ => null));
        var line = SoundPack.Summary(new[] { new Entry("done.wav", Small), new Entry("ack.wav", Small),
                                             new Entry("question.mp3", Small), new Entry("permission.wav", 9_000_000) },
                                     e => e.Name == "question.mp3" ? SoundPack.Refusal.TooLong : null);
        Assert.Contains("Yours: done and ack.", line);
        Assert.Contains("question.mp3 (longer than 3 s)", line);
        Assert.Contains("permission.wav (over 2 MB)", line);
    }
}

/// When a cue sounds: edges only, most urgent wins, never at launch, never for an error.
public class SoundCenterTests
{
    private static Session Row(string id, SessionState s, bool decayed = false) => S.Make(id, s) with { Decayed = decayed };

    [Fact]
    public void TheLaunchSnapshotIsSilent()
    {
        var e = new SoundEdges();
        Assert.Null(e.Observe(new[] { Row("a", SessionState.Permission) }));
    }

    [Fact]
    public void AnEdgeSoundsOnceAndTheMostUrgentWins()
    {
        var e = new SoundEdges();
        e.Observe(new[] { Row("a", SessionState.Thinking), Row("b", SessionState.Thinking) });
        Assert.Equal(SoundCue.Permission, e.Observe(new[] { Row("a", SessionState.Done), Row("b", SessionState.Permission) }));
        Assert.Null(e.Observe(new[] { Row("a", SessionState.Done), Row("b", SessionState.Permission) }));
    }

    [Fact]
    public void DoneOnlyAfterWorkAndNeverForAGuessOrAnError()
    {
        var e = new SoundEdges();
        e.Observe(new[] { Row("a", SessionState.Tool) });
        Assert.Equal(SoundCue.Done, e.Observe(new[] { Row("a", SessionState.Done) }));

        var g = new SoundEdges();
        g.Observe(new[] { Row("a", SessionState.Tool) });
        Assert.Null(g.Observe(new[] { Row("a", SessionState.Done, decayed: true) }));

        var f = new SoundEdges();
        f.Observe(new[] { Row("a", SessionState.Tool) });
        Assert.Null(f.Observe(new[] { Row("a", SessionState.Error) }));

        // A row appearing already done is not a finish anybody watched.
        var n = new SoundEdges();
        n.Observe(Array.Empty<Session>());
        Assert.Null(n.Observe(new[] { Row("a", SessionState.Done) }));
        // …but one appearing mid-permission is news.
        Assert.Equal(SoundCue.Permission, n.Observe(new[] { Row("a", SessionState.Done), Row("b", SessionState.Permission) }));
    }

    [Fact]
    public void TheSessionInFrontMakesNoSound()
    {
        var e = new SoundEdges();
        e.Observe(new[] { Row("a", SessionState.Thinking) });
        Assert.Null(e.Observe(new[] { Row("a", SessionState.Question) }, id => id == "a"));
    }

    [Fact]
    public void TheGateKeepsOffLockedAndCooldown()
    {
        var g = new SoundGate();
        Assert.False(g.ShouldPlay(SoundCue.Done, 10, enabled: false, locked: false));
        Assert.True(g.ShouldPlay(SoundCue.Done, 10, enabled: false, locked: false, force: true));
        Assert.False(g.ShouldPlay(SoundCue.Done, 10.5, enabled: true, locked: false));
        Assert.True(g.ShouldPlay(SoundCue.Done, 11.5, enabled: true, locked: false));
        Assert.False(g.ShouldPlay(SoundCue.Ack, 20, enabled: true, locked: true, cooldown: 0));
        Assert.True(g.ShouldPlay(SoundCue.Ack, 20, enabled: true, locked: false, cooldown: 0));
        Assert.True(g.ShouldPlay(SoundCue.Ack, 20, enabled: true, locked: false, cooldown: 0));
    }

    /// `--render-sounds` on macOS: every cue audible and unclipped, checked without a
    /// speaker.
    [Fact]
    public void EveryCueIsAudibleAndUnclipped()
    {
        foreach (var cue in SoundCues.All)
        {
            var s = SoundSynth.Render(cue);
            var peak = s.Max(MathF.Abs);
            var rms = Math.Sqrt(s.Sum(v => (double)v * v) / s.Length);
            Assert.InRange(peak, 0.10f, 0.95f);
            Assert.True(rms >= 0.005, $"{cue} rms {rms}");
            Assert.Equal(0f, s[0]); // the lead-in
        }
        foreach (var g in Enum.GetValues<GameSound>()) Assert.NotEmpty(SoundSynth.Render(g));
    }

    [Fact]
    public void TheWavCarriesTheVolume()
    {
        var samples = SoundSynth.Render(SoundCue.Ack);
        var loud = SoundSynth.Wav(samples, 1);
        var quiet = SoundSynth.Wav(samples, 0.25);
        Assert.Equal(44 + samples.Length * 2, loud.Length);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(loud, 0, 4));
        short Max(byte[] b) => Enumerable.Range(0, samples.Length).Max(i => Math.Abs(BitConverter.ToInt16(b, 44 + i * 2)));
        Assert.InRange(Max(quiet), Max(loud) / 4 - 2, Max(loud) / 4 + 2);
        var secs = SoundPack.WavSeconds(loud, loud.Length);
        Assert.NotNull(secs);
        Assert.InRange(secs!.Value, 0.05, 0.06);
    }

    [Fact]
    public void VolumeIsStoredAsAPercentAndClamped()
    {
        var p = new MemoryPrefs();
        Assert.Equal(0.5, ExtrasPrefs.Read(p).SoundVolume);
        ExtrasPrefs.SetSoundVolume(p, 1.7);
        Assert.Equal(1.0, ExtrasPrefs.Read(p).SoundVolume);
        ExtrasPrefs.SetSoundVolume(p, 0.33);
        Assert.Equal(0.33, ExtrasPrefs.Read(p).SoundVolume);
    }
}
