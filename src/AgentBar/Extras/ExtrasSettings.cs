using System;
using System.Globalization;
using AgentBar.Core.Extras;
using AgentBar.Core.Settings;

namespace AgentBar.Extras;

/// What the Settings pages ask of the extras' engines (`SettingsSeams.Extras`): the
/// phone's token and test, the notification preview and its trouble, the sound pack's
/// summary. Each member answers a click on a page; none of them turns anything on.
public sealed class ExtrasSettings : IExtrasSettings
{
    private readonly ExtrasHost _host;

    public ExtrasSettings(ExtrasHost host) => _host = host;

    public bool Available => true;
    public bool PhoneHasToken => _host.Phone.HasToken;
    public bool SetPhoneToken(string? value) => _host.Phone.SetToken(value);
    public void PhoneRequestsChanged() => _host.Phone.SettingsChanged();

    /// "It works — back in 4 s.", or the sentence the relay failed with.
    public async void PhoneSendTest(Action<string> done)
    {
        try
        {
            var took = await _host.Phone.SendTest();
            done(string.Format(CultureInfo.InvariantCulture, "It works — back in {0:0} s.", Math.Max(1, took.TotalSeconds)));
        }
        catch (PhoneRelayEngine.TestFailed e) { done(e.Message); }
        catch (Exception e) when (e is System.Net.Http.HttpRequestException or System.Threading.Tasks.TaskCanceledException or InvalidOperationException)
        {
            done(PhoneRelayEngine.TestFailed.NotSent);
        }
    }

    public void NotifyPreview() => _host.NotifyPreview();
    public void NotifyWithdrawAll() => _host.WithdrawNotifications();
    public string? NotifyProblem() => _host.NotifyProblem();
    public string SoundPackSummary() => SoundCenter.Summary();
}
