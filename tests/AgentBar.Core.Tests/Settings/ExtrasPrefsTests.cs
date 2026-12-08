using AgentBar.Core.Extras;
using AgentBar.Core.Games;
using AgentBar.Core.Settings;

namespace AgentBar.Core.Tests.Settings;

/// The extras' preferences as the Settings pages store them. There is one record
/// (`Core.Extras.ExtrasPrefs`, with `PhoneRelayPrefs` and `UpdatePrefs`): a page writes
/// the key the engine reads, or its switch is a control that does nothing.
public class ExtrasPrefsTests
{
    /// Minted once and kept: a topic that changed under a subscribed phone would stop
    /// delivering without saying so.
    [Fact]
    public void TheTopicIsMintedOnceAndKept()
    {
        var d = new MemoryPrefs();
        var t = PhoneRelayPrefs.Topic(d);
        Assert.Matches("^agentbar-[a-z2-7]{26}$", t);
        Assert.True(PhoneRelay.ValidTopic(t));
        Assert.Equal(t, PhoneRelayPrefs.Topic(d));
        PhoneRelayPrefs.RegenerateTopic(d);
        Assert.NotEqual(t, PhoneRelayPrefs.Topic(d));
        d.SetString(PhoneRelayPrefs.TopicKey, "Short");
        Assert.NotEqual("Short", PhoneRelayPrefs.Topic(d));
    }

    /// https anywhere; plain http only to this machine or a private network.
    [Fact]
    public void OnlyASafeServerIsAccepted()
    {
        Assert.NotNull(PhoneRelay.ServerUrl("https://ntfy.sh/"));
        Assert.NotNull(PhoneRelay.ServerUrl("http://192.168.1.10:8080"));
        Assert.NotNull(PhoneRelay.ServerUrl("http://box.tail1234.ts.net"));
        Assert.NotNull(PhoneRelay.ServerUrl("http://100.64.0.1"));
        Assert.Null(PhoneRelay.ServerUrl("http://ntfy.sh"));
        Assert.Null(PhoneRelay.ServerUrl("http://172.32.0.1"));
        Assert.Null(PhoneRelay.ServerUrl("ftp://192.168.1.1"));
        Assert.Null(PhoneRelay.ServerUrl("https://user:pw@ntfy.sh"));
        Assert.Null(PhoneRelay.ServerUrl("https://ntfy.sh/?x=1"));
        Assert.Null(PhoneRelay.ServerUrl("not a url"));
        Assert.Equal(PhoneRelay.DefaultServer, PhoneRelayPrefs.Server(new MemoryPrefs()));
    }

    [Fact]
    public void TheSubscribeLinkIsWhatTheNtfyAppOpens()
    {
        Assert.Equal("ntfy://ntfy.sh/agentbar-x", PhoneRelay.SubscribeLink("https://ntfy.sh", "agentbar-x"));
        Assert.Equal("ntfy://10.0.0.2:8080/ntfy/agentbar-x?secure=false",
            PhoneRelay.SubscribeLink("http://10.0.0.2:8080/ntfy/", "agentbar-x"));
        Assert.Equal("", PhoneRelay.SubscribeLink("http://ntfy.sh", "agentbar-x"));
    }

    /// Off until switched on; away by default; the command goes along by default.
    [Fact]
    public void ThePhoneStartsOffAndAway()
    {
        var d = new MemoryPrefs();
        Assert.False(PhoneRelayPrefs.Enabled(d));
        Assert.Equal(PhoneRelay.When.Away, PhoneRelayPrefs.When(d));
        Assert.Equal(PhoneRelay.Detail.Full, PhoneRelayPrefs.Detail(d));
        PhoneRelayPrefs.SetEnabled(d, true);
        PhoneRelayPrefs.SetWhen(d, PhoneRelay.When.Always);
        PhoneRelayPrefs.SetDetail(d, PhoneRelay.Detail.Private);
        Assert.True(PhoneRelayPrefs.Enabled(d));
        Assert.Equal("always", d.GetString(PhoneRelayPrefs.WhenKey));
        Assert.Equal("private", d.GetString(PhoneRelayPrefs.DetailKey));
    }

    /// `notifyDone` is gone: whoever ticked it gets both switches that replaced it, once.
    [Fact]
    public void TheOldDoneSwitchMigratesOnce()
    {
        var d = new MemoryPrefs();
        d.SetBool(ExtrasPrefs.NotifyDoneKey, true);
        ExtrasPrefs.MigrateNotifications(d);
        Assert.True(ExtrasPrefs.Read(d).NotifyFailures);
        Assert.True(ExtrasPrefs.Read(d).NotifyQuiet);
        d.SetBool(ExtrasPrefs.Keys.NotifyQuiet, false);
        ExtrasPrefs.MigrateNotifications(d);
        Assert.False(ExtrasPrefs.Read(d).NotifyQuiet);

        var fresh = new MemoryPrefs();
        ExtrasPrefs.MigrateNotifications(fresh);
        Assert.False(ExtrasPrefs.Read(fresh).AnyNotification);
    }

    /// The slider writes the percent the sound engine reads, clamped.
    [Fact]
    public void TheVolumeIsTheEnginesPercentAndClamped()
    {
        var d = new MemoryPrefs();
        ExtrasPrefs.SetSoundVolume(d, 0.25);
        Assert.Equal(0.25, ExtrasPrefs.Read(d).SoundVolume);
        Assert.Equal(25, d.GetInt(ExtrasPrefs.Keys.SoundVolumePercent));
        ExtrasPrefs.SetSoundVolume(d, 7);
        Assert.Equal(1.0, ExtrasPrefs.Read(d).SoundVolume);
        ExtrasPrefs.SetSoundVolume(d, double.NaN);
        Assert.Equal(0.5, ExtrasPrefs.Read(d).SoundVolume);
    }

    /// Every switch on the Sounds, Updates and Notifications cards writes a key an
    /// engine reads: flipping it changes what the engine sees.
    [Fact]
    public void EveryExtrasSwitchReachesItsEngine()
    {
        foreach (var t in SettingsToggles.Sounds.Concat(SettingsToggles.Notifications).Concat(SettingsToggles.Updates))
            Assert.Contains(t.Id, ExtrasPrefs.AllKeys);

        var d = new MemoryPrefs();
        foreach (var t in SettingsToggles.Sounds.Concat(SettingsToggles.Notifications)) t.Set(d, true);
        var p = ExtrasPrefs.Read(d);
        Assert.True(p.SoundsEnabled && p.QuietWhenLooking);
        Assert.True(p.NotifyApprovals && p.NotifyFailures && p.NotifyQuiet && p.NotifyCollisions);
        SettingsToggles.Updates.Single().Set(d, false);
        Assert.False(UpdatePrefs.AutoUpdate(d));
    }
}
