using AgentBar.Core.Games;
using AgentBar.Core.Settings;

namespace AgentBar.Core.Tests.Settings;

/// The extras' preferences as the Settings pages store them: the keys and defaults the
/// extras port's engines read.
public class ExtrasPrefsTests
{
    /// Minted once and kept: a topic that changed under a subscribed phone would stop
    /// delivering without saying so.
    [Fact]
    public void TheTopicIsMintedOnceAndKept()
    {
        var d = new MemoryPrefs();
        var t = ExtrasPrefs.PhoneTopic(d);
        Assert.Matches("^agentbar-[a-z2-7]{26}$", t);
        Assert.True(ExtrasPrefs.ValidTopic(t));
        Assert.Equal(t, ExtrasPrefs.PhoneTopic(d));
        ExtrasPrefs.RegenerateTopic(d);
        Assert.NotEqual(t, ExtrasPrefs.PhoneTopic(d));
        d.SetString(ExtrasPrefs.PhoneTopicKey, "Short");
        Assert.NotEqual("Short", ExtrasPrefs.PhoneTopic(d));
    }

    [Fact]
    public void Base32IsTheRfcAlphabetInLowerCase()
    {
        Assert.Equal("my", ExtrasPrefs.Base32(new byte[] { 0x66 }));
        Assert.Equal("mzxw6ytboi", ExtrasPrefs.Base32("foobar"u8.ToArray()));
    }

    /// https anywhere; plain http only to this machine or a private network.
    [Fact]
    public void OnlyASafeServerIsAccepted()
    {
        Assert.NotNull(ExtrasPrefs.ServerUrl("https://ntfy.sh/"));
        Assert.NotNull(ExtrasPrefs.ServerUrl("http://192.168.1.10:8080"));
        Assert.NotNull(ExtrasPrefs.ServerUrl("http://box.tail1234.ts.net"));
        Assert.NotNull(ExtrasPrefs.ServerUrl("http://100.64.0.1"));
        Assert.Null(ExtrasPrefs.ServerUrl("http://ntfy.sh"));
        Assert.Null(ExtrasPrefs.ServerUrl("http://172.32.0.1"));
        Assert.Null(ExtrasPrefs.ServerUrl("ftp://192.168.1.1"));
        Assert.Null(ExtrasPrefs.ServerUrl("https://user:pw@ntfy.sh"));
        Assert.Null(ExtrasPrefs.ServerUrl("https://ntfy.sh/?x=1"));
        Assert.Null(ExtrasPrefs.ServerUrl("not a url"));

        var d = new MemoryPrefs();
        Assert.Equal(ExtrasPrefs.DefaultServer, ExtrasPrefs.PhoneServer(d));
        Assert.False(ExtrasPrefs.SetPhoneServer(d, "http://example.com"));
        Assert.Equal(ExtrasPrefs.DefaultServer, ExtrasPrefs.PhoneServer(d));
        Assert.True(ExtrasPrefs.SetPhoneServer(d, "https://ntfy.example.com"));
        Assert.Equal("https://ntfy.example.com", ExtrasPrefs.PhoneServer(d));
    }

    [Fact]
    public void TheSubscribeLinkIsWhatTheNtfyAppOpens()
    {
        Assert.Equal("ntfy://ntfy.sh/agentbar-x", ExtrasPrefs.SubscribeLink("https://ntfy.sh", "agentbar-x"));
        Assert.Equal("ntfy://10.0.0.2:8080/ntfy/agentbar-x?secure=false",
            ExtrasPrefs.SubscribeLink("http://10.0.0.2:8080/ntfy/", "agentbar-x"));
        Assert.Equal("", ExtrasPrefs.SubscribeLink("http://ntfy.sh", "agentbar-x"));
    }

    /// Off until switched on; away by default; the command goes along by default.
    [Fact]
    public void ThePhoneStartsOffAndAway()
    {
        var d = new MemoryPrefs();
        Assert.False(ExtrasPrefs.PhoneEnabled(d));
        Assert.Equal(ExtrasPrefs.PhoneWhen.Away, ExtrasPrefs.GetPhoneWhen(d));
        Assert.Equal(ExtrasPrefs.PhoneDetail.Full, ExtrasPrefs.GetPhoneDetail(d));
        ExtrasPrefs.SetPhoneEnabled(d, true);
        ExtrasPrefs.SetPhoneWhen(d, ExtrasPrefs.PhoneWhen.Always);
        ExtrasPrefs.SetPhoneDetail(d, ExtrasPrefs.PhoneDetail.Private);
        Assert.True(ExtrasPrefs.PhoneEnabled(d));
        Assert.Equal("always", d.GetString(ExtrasPrefs.PhoneWhenKey));
        Assert.Equal("private", d.GetString(ExtrasPrefs.PhoneDetailKey));
    }

    /// `notifyDone` is gone: whoever ticked it gets both switches that replaced it, once.
    [Fact]
    public void TheOldDoneSwitchMigratesOnce()
    {
        var d = new MemoryPrefs();
        d.SetBool(ExtrasPrefs.NotifyDoneKey, true);
        ExtrasPrefs.MigrateNotifications(d);
        Assert.True(ExtrasPrefs.NotifyFailures(d));
        Assert.True(ExtrasPrefs.NotifyQuiet(d));
        d.SetBool(ExtrasPrefs.NotifyQuietKey, false);
        ExtrasPrefs.MigrateNotifications(d);
        Assert.False(ExtrasPrefs.NotifyQuiet(d));

        var fresh = new MemoryPrefs();
        ExtrasPrefs.MigrateNotifications(fresh);
        Assert.False(ExtrasPrefs.NotifyAny(fresh));
    }

    [Fact]
    public void TheVolumeIsKeptAsInvariantTextAndClamped()
    {
        var d = new MemoryPrefs();
        ExtrasPrefs.SetSoundVolume(d, 0.25);
        Assert.Equal(0.25, ExtrasPrefs.SoundVolume(d));
        Assert.DoesNotContain(",", d.GetString(ExtrasPrefs.SoundVolumeKey));
        ExtrasPrefs.SetSoundVolume(d, 7);
        Assert.InRange(ExtrasPrefs.SoundVolume(d), 0, 1);
    }
}
