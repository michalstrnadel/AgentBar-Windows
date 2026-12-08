using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using AgentBar.Awake;
using AgentBar.Core.Awake;
using AgentBar.Core.Home;
using AgentBar.Core.Surfaces;
using AgentBar.Games;
using AgentBar.Stores;

namespace AgentBar.Surfaces;

/// The surfaces' preferences (macOS `UserDefaults.standard`): the same `settings.json`
/// the global-shortcut switch has always lived in, through the games' JSON store.
public static class SurfacePrefs
{
    public static GamePrefs Shared { get; } = new(AgentBarHome.PathOf("settings.json"));

    /// A Settings control changed something the surfaces render from.
    public static event Action? Changed;
    public static void NotifyChanged() => Changed?.Invoke();
}

/// The shared app section's live inputs and its clicks — the one place both the tray
/// menu and the island's ⋯ menu go through, so they cannot drift (`AppMenuModel`).
public static class AppMenuActions
{
    public static AppMenuModel.Inputs Inputs()
    {
        var uc = UpdateChecker.Shared;
        var update = uc.Status switch
        {
            UpdateChecker.State.Checking => UpdateStatus.Checking,
            UpdateChecker.State.UpToDate => UpdateStatus.UpToDate,
            UpdateChecker.State.Available => UpdateStatus.Available(uc.LatestVersion ?? ""),
            UpdateChecker.State.Downloading => UpdateStatus.Downloading(uc.LatestVersion ?? ""),
            UpdateChecker.State.Failed => UpdateStatus.Failed("check failed"),
            _ => UpdateStatus.Idle,
        };
        return new AppMenuModel.Inputs
        {
            Update = update,
            AppVersion = uc.CurrentVersion,
            SystemColor = IconColor.System(SurfacePrefs.Shared),
            SoundsOn = Seams.Sounds.Enabled,
            OsVersion = Environment.OSVersion.Version.ToString(),
            KeepAwake = KeepAwakeMenuNow(),
        };
    }

    public static KeepAwakeMenu KeepAwakeMenuNow()
    {
        var k = KeepAwake.Shared;
        var lid = LidSleep.Shared;
        var settings = KeepAwakePrefs.Settings();
        return new KeepAwakeMenu
        {
            Current = k.IsOn ? k.CurrentChoice : null,
            UntilMinutes = KeepAwakePrefs.UntilMinutes(),
            Reason = k.Decision.Reason,
            Status = k.StatusLine,
            Badge = k.Badge,
            Display = settings.KeepDisplayOn,
            Lid = KeepAwakePrefs.Lid(),
            HasLid = LidSleep.IsAvailable,
            LidLeftover = lid.HasLeftover,
            SleepOffElsewhere = lid.SleepOffElsewhere,
            LidInterrupted = lid.Interrupted,
            Held = k.Decision.Trigger is not null,
            SleepWhenDone = settings.SleepWhenDone,
            LidEndsAt = k.LidEndsAt,
        };
    }

    /// One row's click, from either surface.
    public static void Perform(AppMenuAction action)
    {
        var k = KeepAwake.Shared;
        switch (action)
        {
            case AppMenuAction.ChooseColor c:
                if (IconColor.SetSystem(SurfacePrefs.Shared, c.System)) SurfacePrefs.NotifyChanged();
                break;
            case AppMenuAction.ToggleSounds:
                Seams.Sounds.Enabled = !Seams.Sounds.Enabled;
                if (Seams.Sounds.Enabled) Seams.Sounds.Preview();
                break;
            case AppMenuAction.OpenAppearance: Seams.Windows.ShowSettings("appearance"); break;
            case AppMenuAction.OpenDiagnostics: Seams.Windows.ShowSettings("diagnostics"); break;
            case AppMenuAction.OpenSettings: Seams.Windows.ShowSettings(); break;
            case AppMenuAction.OpenKeepAwakeSettings: Seams.Windows.ShowSettings("awake"); break;
            case AppMenuAction.CheckForUpdates: _ = UpdateChecker.Shared.Check(manual: true); break;
            case AppMenuAction.InstallUpdate: _ = UpdateChecker.Shared.InstallAvailable(); break;
            case AppMenuAction.OpenWhatsNew: UpdateChecker.Shared.OpenReleasesPage(); break;
            case AppMenuAction.SendFeedback:
                var url = AppMenuModel.FeedbackUrl(UpdateChecker.Shared.CurrentVersion, Environment.OSVersion.Version.ToString());
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
                break;
            case AppMenuAction.Quit: Application.Current.Shutdown(); break;
            case AppMenuAction.KeepAwake a: k.Pick(a.Choice); break;
            case AppMenuAction.KeepAwakeOff: k.Stop(); break;
            case AppMenuAction.KeepAwakeExtend: k.Extend(); break;
            case AppMenuAction.KeepAwakeToggleDisplay: k.SetKeepDisplayOn(!KeepAwakePrefs.Settings().KeepDisplayOn); break;
            case AppMenuAction.KeepAwakeToggleLid: k.SetLid(!KeepAwakePrefs.Lid()); break;
            case AppMenuAction.KeepAwakeToggleSleepWhenDone:
                KeepAwakePrefs.SetSleepWhenDone(!KeepAwakePrefs.Settings().SleepWhenDone);
                k.SettingsChanged();
                break;
            case AppMenuAction.KeepAwakeRestoreLid:
                LidSleep.Shared.RestoreLeftover(_ => k.Reevaluate());
                break;
        }
    }
}
