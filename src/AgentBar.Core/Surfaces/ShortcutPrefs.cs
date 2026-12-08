using AgentBar.Core.Games;

namespace AgentBar.Core.Surfaces;

/// The global shortcuts, each off until the person switches it on in Settings: a key that
/// answers a request, opens the queue or changes how the PC sleeps — from anywhere, with
/// no window in front — is something to choose, never something to discover.
///
/// Keep Awake's own switch lives with its other preferences (`KeepAwakePrefs.Shortcut`).
public static class ShortcutPrefs
{
    /// Allow / Deny the newest pending request (the tray's "Global Allow / Deny Shortcut…").
    public const string ApprovalKey = "globalApprovalShortcut";
    /// Open the island's approval queue on the keyboard.
    public const string QueueKey = "approvalQueueShortcut";
    /// Open the launcher (`LauncherPanel`) from anywhere.
    public const string LauncherKey = "launcherShortcut";

    public static bool Approval(IPrefsStore d) => d.GetBool(ApprovalKey) ?? false;
    public static bool Queue(IPrefsStore d) => d.GetBool(QueueKey) ?? false;
    public static bool Launcher(IPrefsStore d) => d.GetBool(LauncherKey) ?? false;
}
