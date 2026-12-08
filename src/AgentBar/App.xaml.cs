using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Threading.Tasks;
using AgentBar.Core.Home;
using AgentBar.Core.Integration;
using AgentBar.Core.Ledger;
using AgentBar.Core.Mascot;
using AgentBar.Core.Requests;
using AgentBar.Core.Settings;
using AgentBar.Core.Surfaces;
using AgentBar.Decisions;
using AgentBar.Settings;
using AgentBar.Stores;
using AgentBar.Surfaces;
using AgentBar.Welcome;

namespace AgentBar;

/// Application entry point: no main window, no taskbar button. What shows is the tray
/// icon, the island, or both — the person's choice (`Presentation`, `SurfaceHub`).
public partial class App : Application
{
    private static Mutex? _instanceLock;
    private SurfaceHub? _surfaces;
    private AppHeartbeat? _heartbeat;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // The closed-lid watcher is this same exe started elevated with its own argument
        // (`LidSleep`): it runs its loop and never becomes a second AgentBar.
        if (AgentBar.Awake.LidSleepWatcher.TryRun(e.Args)) { Shutdown(); return; }

        // One tray icon per user session; a second launch (e.g. a hook relaunch race) exits.
        _instanceLock = new Mutex(initiallyOwned: true, "AgentBar.SingleInstance", out var isNew);
        if (!isNew) { Shutdown(); return; }

        // The keys settings.json held before this launch wrote any: an empty or missing
        // file is a copy that has never run on this account. Read first, or the launch's
        // own writes would make every install look like an old one.
        var domain = WelcomeFlow.Domain(AgentBarHome.PathOf("settings.json"));
        var prefs = SurfacePrefs.Shared;
        var existing = domain is { Count: > 0 };
        WelcomeFlow.SeedForExistingInstall(domain, prefs);
        MascotPersonality.Prefs.SeedForNewInstall(prefs, domain);
        ExtrasPrefs.MigrateNotifications(prefs);
        var version = UpdateChecker.Shared.CurrentVersion;
        ReleaseNotes.NoteLaunch(version, existing, ReleaseNotes.Bundled, prefs,
                                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0);

        EnsureDirectories();

        // The ledger's seal key lives under DPAPI; it is fetched off the UI thread so the
        // first decision never waits on it, and the whole ledger is verified once.
        LedgerSeal.Install(new DpapiLedgerKeyStore());
        LedgerSeal.Shared.WarmInBackground();
        _ = Task.Run(() => LedgerSeal.Shared.VerifyAndRecord(DecisionLedger.FileUrl, version));

        // The decisions area behind the surfaces' seams, and the windows they ask for.
        DecisionWiring.PlugSeams(prefs);
        Seams.Windows = AppWindows.Shared;
        SettingsChoices.Apply(prefs);

        // Tell the hooks somebody can answer (watcher.json, every 15 s), and record where
        // we live so a hook can relaunch us (app-path; Windows has no `open -b`).
        _heartbeat = new AppHeartbeat();
        _heartbeat.Start();

        _surfaces = new SurfaceHub();
        _surfaces.Start();

        // Idempotent: refresh the bundled hook scripts and wire them into each agent's
        // config. Runs on a background thread; failures retry next launch.
        _ = AgentBar.Core.Wiring.HookInstaller.InstallIfNeeded();

        // Never on `--background` (a hook relaunching the app): a window unfolding
        // because an agent started is exactly what rule 2 forbids.
        if (WelcomeFlow.ShowsOnLaunch(e.Args, prefs))
        {
            WelcomeWindow.Shared.ShowWindow(firstRun: true);
            WelcomeFlow.MarkShownOnce(prefs);
        }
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
        _surfaces?.Dispose();
        _instanceLock?.Dispose();
        base.OnExit(e);
    }
}
