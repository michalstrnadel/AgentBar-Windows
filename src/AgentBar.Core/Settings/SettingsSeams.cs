namespace AgentBar.Core.Settings;

// The extras' preferences themselves are one record, `AgentBar.Core.Extras.ExtrasPrefs`
// (with `PhoneRelayPrefs` and `UpdatePrefs`): the engines read them, so the Settings
// pages write exactly those keys and nothing of their own. What is left here is what a
// page needs from the engines beyond a stored value.

/// What the Settings pages ask of the extras' engines, plugged in at launch
/// (`SettingsSeams.Extras`, the app's `ExtrasSettings`). Without it the pages still show
/// and store every preference, and the buttons that need an engine say it is not there.
public interface IExtrasSettings
{
    /// Whether the engines are in this build; false greys out the test buttons.
    bool Available { get; }
    /// The phone's access token is kept (Credential Manager), never in settings.json.
    bool PhoneHasToken { get; }
    bool SetPhoneToken(string? value);
    /// Prefs changed under the relay: push or stop pushing now.
    void PhoneRequestsChanged();
    /// One notification with a single button; `done` gets the sentence to show.
    void PhoneSendTest(Action<string> done);
    /// A sample notification, so "is this reaching me?" has an answer.
    void NotifyPreview();
    /// A banner on screen must not outlive the setting that allowed it.
    void NotifyWithdrawAll();
    /// Why Windows is not showing AgentBar's notifications, when it is not; else null.
    string? NotifyProblem();
    /// Which cues are the person's and which files were passed over (`SoundPack.summary`).
    string SoundPackSummary();
}

public static class SettingsSeams
{
    public static IExtrasSettings Extras { get; set; } = new NoExtras();

    private sealed class NoExtras : IExtrasSettings
    {
        public bool Available => false;
        public bool PhoneHasToken => false;
        public bool SetPhoneToken(string? value) => false;
        public void PhoneRequestsChanged() { }
        public void PhoneSendTest(Action<string> done) => done("Phone approvals are not in this build yet.");
        public void NotifyPreview() { }
        public void NotifyWithdrawAll() { }
        public string? NotifyProblem() => null;
        public string SoundPackSummary() => "";
    }
}
