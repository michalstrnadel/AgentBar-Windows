using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Threading.Tasks;
using AgentBar.Core.Extras;
using AgentBar.Core.Home;
using AgentBar.Core.Integration;
using AgentBar.Core.Recap;
using AgentBar.Core.Usage;
using AgentBar.Core.Ledger;
using AgentBar.Core.Mascot;
using AgentBar.Core.Requests;
using AgentBar.Core.Settings;
using AgentBar.Core.Surfaces;
using AgentBar.Decisions;
using AgentBar.Recap;
using AgentBar.Settings;
using AgentBar.Extras;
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
    private AgentBar.Core.Watching.AntigravityWatcher? _antigravity;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // The closed-lid watcher is this same exe started elevated with its own argument
        // (`LidSleep`): it runs its loop and never becomes a second AgentBar.
        if (AgentBar.Awake.LidSleepWatcher.TryRun(e.Args)) { Shutdown(); return; }

        // One tray icon per user session; a second launch (e.g. a hook relaunch race) exits.
        // One Windows started for an `agentbar://` link hands the link to the running copy
        // first (a named pipe, `UrlProtocol`); a link only fills something in.
        _instanceLock = new Mutex(initiallyOwned: true, "AgentBar.SingleInstance", out var isNew);
        if (!isNew)
        {
            ExtrasHost.ForwardLinks(e.Args);
            Shutdown();
            return;
        }

        // Before any surface exists: an update staged before the last quit installs now,
        // while a relaunch is invisible. True means this copy is leaving.
        if (UpdateChecker.Shared.ResumeAtLaunch()) { Shutdown(); return; }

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
        // first decision never waits on it. The ledger is pruned and verified by the
        // housekeeping below, at launch and every six hours.
        LedgerSeal.Install(new DpapiLedgerKeyStore());
        LedgerSeal.Shared.WarmInBackground();

        // The decisions area behind the surfaces' seams, and the windows they ask for.
        DecisionWiring.PlugSeams(prefs);
        Seams.Windows = AppWindows.Shared;
        SettingsChoices.Apply(prefs);

        // The recap and usage units: what finished today, each provider's quota, Your Day
        // and Replay — all of it opened by a click or a link, never on a schedule.
        Seams.History = new HistoryDigestSeam();
        Seams.Usage = new UsageCenterSeam();
        Seams.Replay = RecapReplay.Shared;
        Seams.RunningOut = s => Handoff.RunningOut(s, UsageCenter.Shared.Readings);
        ClaudeQuota.Secrets = new DpapiClaudeSecretStore();
        // The ledger feeds Your Day: its decisions, the receipt's riskiest command
        // (`BlastRadius`) and the stamp of how the record verifies.
        RecapLedger.Wire();
        WrapWindow.LedgerSource = () => RecapLedger.Entries();
        WrapWindow.StampSource = RecapLedger.Stamp;
        RecapWiring.AppVersion = version;
        RecapWiring.StartHousekeeping();

        // Tell the hooks somebody can answer (watcher.json, every 15 s), and record where
        // we live so a hook can relaunch us (app-path; Windows has no `open -b`).
        // The Store build's own path changes with every version and cannot be started
        // from outside the package: hooks get its execution alias instead.
        _heartbeat = new AppHeartbeat(exePath: AgentBar.Stores.StorePackage.IsPackaged ? AgentBar.Stores.StorePackage.AliasPath : null);
        _heartbeat.Start();

        _surfaces = new SurfaceHub();

        // Toasts, sounds, the phone, the launcher, `agentbar://` links: every one off
        // until switched on, and every one shown only because something asked.
        var extras = ExtrasHost.Attach(prefs, AgentActions.Shared, Dispatcher);
        Seams.Sounds = extras.Sounds;
        Seams.Windows = extras.Windows(AppWindows.Shared);
        SettingsSeams.Extras = new ExtrasSettings(extras);
        // "All quiet" says what the burst was; the launcher offers recent projects.
        extras.BurstHeadline = BurstHeadline;
        extras.History = () => HistoryStore.Cached().Select(r => new Launcher.HistoryRecord(r.Project, r.Cwd, r.EndedAt));
        _surfaces.Extras = extras;

        _surfaces.Start();
        UsageCenter.Shared.Start();

        // Antigravity's chat-only turns and `agy` CLI sessions fire no hook: its turn
        // transcripts say when it works. Only where Antigravity is installed.
        _antigravity = new AgentBar.Core.Watching.AntigravityWatcher();
        _antigravity.Start();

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

        // A link this launch was started for. Held until the first poll lands
        // (`StoresReady`), so a session it names can be found.
        extras.HandleLinks(e.Args);
    }

    /// What finished in a burst, for "All quiet" — null when nothing was recorded, and
    /// then no toast is posted at all.
    private static string? BurstHeadline(double since, double until)
    {
        var (summary, _) = HistoryDigest.Digest(HistoryStore.Cached(), since, until);
        return summary.IsEmpty ? null : HistoryDigest.Headline(summary);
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
        UsageCenter.Shared.Stop();
        _antigravity?.Dispose();
        _surfaces?.Dispose();
        _instanceLock?.Dispose();
        base.OnExit(e);
    }
}
