using System;
using System.IO;
using System.Threading;
using System.Windows;
using AgentBar.Core.Home;
using AgentBar.Core.Requests;
using AgentBar.Stores;
using AgentBar.Tray;

namespace AgentBar;

/// Tray-only application entry point: no main window, no taskbar button, lives entirely
/// in the notification area.
public partial class App : Application
{
    private static Mutex? _instanceLock;
    private TrayController? _tray;
    private AppHeartbeat? _heartbeat;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // One tray icon per user session; a second launch (e.g. a hook relaunch race) exits.
        _instanceLock = new Mutex(initiallyOwned: true, "AgentBar.SingleInstance", out var isNew);
        if (!isNew) { Shutdown(); return; }

        EnsureDirectories();

        // Tell the hooks somebody can answer (watcher.json, every 15 s), and record where
        // we live so a hook can relaunch us (app-path; Windows has no `open -b`).
        _heartbeat = new AppHeartbeat();
        _heartbeat.Start();

        _tray = new TrayController();
        _tray.Start();

        // Idempotent: refresh the bundled hook scripts and wire them into each agent's
        // config. Runs on a background thread; failures retry next launch.
        _ = AgentBar.Core.Wiring.HookInstaller.InstallIfNeeded();
    }

    private static void EnsureDirectories()
    {
        try { Directory.CreateDirectory(AgentBarHome.StateDir()); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        RequestStore.EnsurePrivateDirectory(AgentBarHome.RequestsDir());
        RequestStore.EnsurePrivateDirectory(AgentBarHome.AnswersDir());
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Only while it is still ours: a CLI `watch` may have taken the heartbeat over.
        _heartbeat?.Stop();
        _tray?.Dispose();
        _instanceLock?.Dispose();
        base.OnExit(e);
    }
}
