using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Threading;
using AgentBar.Core.Extras;
using Microsoft.Win32;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace AgentBar.Extras;

/// The toast half of `Notifier`: hands Windows a toast and hears what was pressed on it.
///
/// AgentBar draws nothing of its own here — the toast belongs to Windows, which decides
/// whether and where to show it under the person's own notification settings and Do Not
/// Disturb. No sound, deliberately: audio belongs to `SoundCenter`, which is its own
/// opt-in with its own volume, and two systems both deciding to make a noise would
/// double up on every approval.
///
/// An unpackaged app needs an AppUserModelID Windows knows before it may post. It is
/// registered per user under `HKCU\Software\Classes\AppUserModelId\AgentBar` (the
/// registration the Windows App SDK uses for unpackaged apps; no Start-menu shortcut is
/// needed on Windows 10 1903 and later), and only when a notification switch is first
/// turned on — registering at launch would be a footprint nobody asked for.
///
/// Presses arrive through `ToastNotification.Activated` while AgentBar runs. No COM
/// activator is registered, so a toast pressed in Notification Center after AgentBar
/// has quit does nothing at all — the safe direction: it answers nothing.
public sealed class WindowsToasts : IToastSink
{
    public const string AppId = "AgentBar";
    private const string Group = "agentbar";

    private readonly Dispatcher _dispatcher;
    /// Tag → the toast's id, and the toasts themselves so their `Activated` handlers stay
    /// alive while Windows keeps them in Notification Center.
    private readonly Dictionary<string, ToastNotification> _live = new(StringComparer.Ordinal);
    private ToastNotifier? _notifier;

    /// A press on a toast, on the UI thread.
    public event Action<ToastResponse>? Pressed;

    public WindowsToasts(Dispatcher dispatcher) => _dispatcher = dispatcher;

    /// Registers the AppUserModelID and makes the notifier. Called when a switch is on;
    /// false when Windows will not give AgentBar one (then `Problem` says why).
    public bool Ensure()
    {
        if (_notifier is not null) return true;
        try
        {
            if (AgentBar.Stores.StorePackage.IsPackaged)
            {
                // The Store build has the package's identity already; a registration of
                // its own would only land in the package's private hive.
                _notifier = ToastNotificationManager.CreateToastNotifier();
                return true;
            }
            using (var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\AppUserModelId\{AppId}"))
            {
                key.SetValue("DisplayName", "AgentBar");
                key.SetValue("ShowInSettings", 1, RegistryValueKind.DWord);
            }
            SetCurrentProcessExplicitAppUserModelID(AppId);
            _notifier = ToastNotificationManager.CreateToastNotifier(AppId);
            return true;
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException or SecurityException or ArgumentException)
        {
            Debug.WriteLine("AgentBar: toasts unavailable: " + e.Message);
            return false;
        }
    }

    /// One sentence for the Settings caption, or null when there is nothing wrong. Worded
    /// from what Windows says about AgentBar, so a ticked box that does nothing is
    /// explainable — and the way out is named.
    public string? Problem()
    {
        if (!Ensure()) return "Windows would not register AgentBar for notifications.";
        try
        {
            return _notifier!.Setting switch
            {
                NotificationSetting.Enabled => null,
                NotificationSetting.DisabledForApplication =>
                    "Windows has notifications switched off for AgentBar. Turn them on in Settings ▸ System ▸ Notifications ▸ AgentBar.",
                NotificationSetting.DisabledForUser =>
                    "Notifications are switched off for this Windows account (Settings ▸ System ▸ Notifications).",
                NotificationSetting.DisabledByGroupPolicy => "A group policy on this PC turns notifications off.",
                _ => "Windows did not allow notifications for AgentBar.",
            };
        }
        catch (COMException)
        {
            return null;
        }
    }

    public void Post(NotifierEvent e)
    {
        if (!Ensure()) return;
        var tag = Tag(e.Id);
        var xml = new XmlDocument();
        xml.LoadXml(Xml(e));
        var toast = new ToastNotification(xml) { Tag = tag, Group = Group };
        toast.Activated += (_, args) =>
        {
            if (args is not ToastActivatedEventArgs a) return;
            string? note = null;
            try
            {
                if (a.UserInput is { } input && input.TryGetValue("note", out var v)) note = v as string;
            }
            catch (COMException) { }
            var response = ToastResponse.Decode(a.Arguments, note);
            _dispatcher.BeginInvoke(() => Pressed?.Invoke(response));
        };
        toast.Dismissed += (_, _) => _dispatcher.BeginInvoke(() => _live.Remove(tag));
        try
        {
            _notifier!.Show(toast);
            _live[tag] = toast;
        }
        catch (COMException ex)
        {
            Debug.WriteLine("AgentBar: toast not shown: " + ex.Message);
        }
    }

    public void Withdraw(IReadOnlyCollection<string> ids)
    {
        if (_notifier is null) return;
        foreach (var id in ids)
        {
            var tag = Tag(id);
            _live.Remove(tag);
            try { ToastNotificationManager.History.Remove(tag, Group, AppId); }
            catch (COMException) { }
        }
    }

    /// Posts one harmless toast so "are these reaching me?" has an answer that is not
    /// "wait for an agent to need something" — a Do Not Disturb that files it straight
    /// into Notification Center looks, from the outside, exactly like broken.
    public void Preview() => Post(new NotifierEvent($"preview:{Guid.NewGuid():N}", NotifierEvent.Kinds.Quiet, "AgentBar",
        "This is what an agent notification looks like. Real ones carry Allow and Deny.", ""));

    /// A toast's tag is at most 64 characters; request file names can be longer. The
    /// hash keeps one id one tag.
    public static string Tag(string id) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..32];

    /// The toast's XML. Every string from a session or a request is escaped: they are
    /// written by agents and by whoever else writes the protocol's files.
    public static string Xml(NotifierEvent e)
    {
        static string X(string s) => SecurityElement.Escape(s) ?? "";
        var sb = new StringBuilder();
        sb.Append($"<toast launch=\"{X(ToastResponse.Encode("", e))}\" activationType=\"foreground\">");
        sb.Append("<visual><binding template=\"ToastGeneric\">");
        sb.Append($"<text>{X(e.Title)}</text>");
        if (e.Body.Length > 0) sb.Append($"<text>{X(e.Body)}</text>");
        sb.Append("</binding></visual>");
        // Questions get no buttons: their answer is a choice from a list or free text.
        if (e.Kind == NotifierEvent.Kinds.Approval)
        {
            // Deny carries what to do instead, typed on the toast itself — a refusal that
            // says why steers the agent rather than stopping it. Empty, it is a plain Deny.
            sb.Append("<actions>");
            sb.Append("<input id=\"note\" type=\"text\" placeHolderContent=\"Deny with a note: what should it do instead?\"/>");
            sb.Append($"<action content=\"Allow\" arguments=\"{X(ToastResponse.Encode(ToastResponse.Allow, e))}\" activationType=\"foreground\"/>");
            sb.Append($"<action content=\"Deny\" arguments=\"{X(ToastResponse.Encode(ToastResponse.DenyNote, e))}\" activationType=\"foreground\" hint-inputId=\"note\"/>");
            sb.Append("</actions>");
        }
        sb.Append("<audio silent=\"true\"/>");
        sb.Append("</toast>");
        return sb.ToString();
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SetCurrentProcessExplicitAppUserModelID(string appId);
}
