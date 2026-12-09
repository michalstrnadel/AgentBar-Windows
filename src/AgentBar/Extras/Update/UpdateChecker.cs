using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using AgentBar.Awake;
using AgentBar.Core.Extras;
using AgentBar.Core.Home;
using AgentBar.Core.Requests;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;
using AgentBar.Stores;
using AgentBar.Surfaces;
using Microsoft.Win32;

namespace AgentBar.Extras;

/// In-app updates from GitHub Releases of AgentBar-Windows (macOS `UpdateChecker`). This
/// class is the network, the timers and the UI thread; every decision is `UpdateEngine`
/// in Core. All state surfaces as the single menu row (`AppMenuModel.UpdateEntry`) —
/// nothing appears on screen to announce an update, before or after. The one window is
/// `UpdatePrompt`, and only `CheckFromMenuClick` opens it.
public sealed class UpdateChecker
{
    public static UpdateChecker Shared { get; } = new();

    private static readonly HttpClient Http = CreateClient();
    private readonly Dispatcher dispatcher;
    private readonly UpdateEngine engine;
    private DispatcherTimer? timer;
    private DispatcherTimer? quietTimer;

    /// Fired on the UI thread whenever `Status` changes.
    public event Action? Changed;

    private UpdateChecker()
    {
        dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        // A sandbox (`AgentBarHome`) never installs by itself: the release it would swap
        // in starts without the variable, and would come back as the person's real
        // AgentBar running from a scratch folder.
        var supported = new Lazy<bool>(() =>
            !AgentBarHome.IsSandbox && UpdateSignature.AutoInstallSupported(UpdateSignatureNative.Running()));
        engine = new UpdateEngine(new UpdateDependencies
        {
            Download = Download,
            Stage = UpdateStaging.Stage,
            Verify = UpdateStaging.Verify,
            AutoInstallSupported = () => supported.Value,
            Install = work =>
            {
                UpdateStaging.Install(work);
                dispatcher.BeginInvoke(() => Application.Current?.Shutdown());
            },
            VersionOf = UpdateStaging.VersionOf,
            IdleSeconds = InputIdleClock.Seconds,
            Now = () => DateTimeOffset.Now,
            Main = a => dispatcher.BeginInvoke(a),
            StartQuietWatch = SetQuietWatch,
            Prefs = SurfacePrefs.Shared,
            CurrentVersion = ReadCurrentVersion(),
            Log = m => Debug.WriteLine(m),
        });
        engine.Changed += () =>
        {
            if (dispatcher.CheckAccess()) Changed?.Invoke();
            else dispatcher.BeginInvoke(() => Changed?.Invoke());
        };
    }

    public UpdateStatus Status => engine.Status;
    /// The version on offer (Available, Downloading or Ready), else null.
    public string? LatestVersion => engine.Status.Offered ? engine.Status.Value : null;
    public string CurrentVersion => engine.CurrentVersion;
    /// The newest release's notes as GitHub carries them, for What's New.
    public string? ReleaseBody => engine.ReleaseBody;

    /// Settings ▸ General ▸ Install updates automatically. On unless switched off.
    public bool AutoUpdate
    {
        get => engine.AutoUpdate;
        set => engine.AutoUpdate = value;
    }

    /// What is waiting on the human right now, from the live stores. Unset is unknown,
    /// and unknown is never a quiet moment.
    public Func<int>? PendingRequests { get => engine.PendingRequests; set => engine.PendingRequests = value; }
    public Func<int>? WaitingSessions { get => engine.WaitingSessions; set => engine.WaitingSessions = value; }

    private static string ReadCurrentVersion() =>
        // Test hook: lets an end-to-end run pretend to be older without a special build.
        Environment.GetEnvironmentVariable("AGENTBAR_VERSION_OVERRIDE")
        ?? Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3)
        ?? "0";

    /// First check shortly after launch (the network may still be waking), then whenever
    /// one is due — asked on a short tick and after every resume, because neither a
    /// sleeping PC nor a long-running timer keeps wall-clock time.
    public void StartPeriodicChecks()
    {
        // The Store checks and installs the Store build's updates; asking GitHub too would
        // offer a zip this copy cannot install into its read-only package folder.
        if (StorePackage.IsPackaged) return;
        if (timer is not null) return;
        After(UpdateSchedule.AfterLaunch, () => _ = Check(manual: false));
        timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = UpdateSchedule.Tick };
        timer.Tick += (_, _) => CheckIfDue();
        timer.Start();
        SystemEvents.PowerModeChanged += (_, e) =>
        {
            // The network is rarely back the instant the lid opens.
            if (e.Mode == PowerModes.Resume) dispatcher.BeginInvoke(() => After(UpdateSchedule.AfterResume, CheckIfDue));
        };
    }

    /// The launch-time half: an update staged before the app last quit installs now,
    /// before anything is on screen. True when the app is restarting and launch should
    /// go no further.
    public bool ResumeAtLaunch() => !StorePackage.IsPackaged &&
        engine.ResumeAtLaunch(() => RequestStore.PendingOnDisk(), () => SessionStore.WaitingOnDisk());

    public void CheckIfDue()
    {
        if (engine.CheckIsDue()) _ = Check(manual: false);
    }

    /// The menu rows' click on "Check for Updates…": check, and show it happening in the
    /// one window an update may open (`UpdatePrompt`). Nothing else opens it.
    public void CheckFromMenuClick()
    {
        if (StorePackage.IsPackaged) { OpenStoreUpdates(); return; }
        UpdatePrompt.Shared.Open(UpdateCheckOrigin.MenuClick);
    }

    /// The Store build's "Check for Updates…": the Store's own updates page, where its
    /// updates are found and installed.
    private static void OpenStoreUpdates()
    {
        try { Process.Start(new ProcessStartInfo(StorePackage.UpdatesUri) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { /* no Store */ }
    }

    /// A check. `manual` means a person asked (the menu row, the window's Try Again):
    /// it says "Up to date" or why it failed; an automatic one stays silent.
    public async Task Check(bool manual)
    {
        if (!dispatcher.CheckAccess())
        {
            await dispatcher.InvokeAsync(() => Check(manual)).Task.Unwrap();
            return;
        }
        if (StorePackage.IsPackaged)
        {
            if (manual) OpenStoreUpdates();
            return;
        }
        if (!engine.BeginCheck(manual)) return;
        int? http = null;
        // The check itself is small: fifteen seconds, as on macOS.
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            using var resp = await Http.GetAsync(UpdateRelease.LatestApi, cts.Token);
            http = (int)resp.StatusCode;
            var body = await resp.Content.ReadAsStringAsync(cts.Token);
            if (!resp.IsSuccessStatusCode || UpdateRelease.Parse(body, Arch()) is not { } release)
            {
                engine.CheckFailed(manual, resp.IsSuccessStatusCode ? null : http, "unreadable release payload");
                return;
            }
            var asset = release.Asset;
            if (asset is { Sha256: null } && release.ChecksumUrl is { } sumsUrl)
            {
                // The release carries its checksum in a file beside the zip. A file that
                // will not load leaves the asset without one; the install then needs a
                // signature to pass (`UpdateSignature.Decide`).
                try
                {
                    var sums = await Http.GetStringAsync(sumsUrl, cts.Token);
                    asset = asset with { Sha256 = UpdateRelease.DigestFromChecksumFile(sums, asset.Name) };
                }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
                {
                    Debug.WriteLine($"AgentBar update: checksum file did not load: {e.Message}");
                }
            }
            engine.Found(release.Version, asset, manual, release.Body);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
        {
            engine.CheckFailed(manual, http, e.Message);
        }
    }

    /// "Up to date" / "failed" are moment-in-time answers; forget them so the menu shows
    /// a fresh "Check for Updates…" next open.
    public void ClearTransient() => engine.ClearTransient();

    /// "Install & Restart" on an offer, "Restart now" on a staged update. A release
    /// without a zip for this PC can only be opened as a page.
    public Task InstallAvailable()
    {
        if (engine.Status.State == UpdateStatus.Kind.Available && !engine.HasAsset)
        {
            OpenReleasesPage();
            return Task.CompletedTask;
        }
        engine.InstallAvailable();
        return Task.CompletedTask;
    }

    public void OpenReleasesPage()
    {
        try { Process.Start(new ProcessStartInfo(UpdateRelease.PageFor(LatestVersion)) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { /* no browser */ }
    }

    private void Download(string url, Action<string?, string?> done)
    {
        Task.Run(async () =>
        {
            var file = Path.Combine(Path.GetTempPath(), "agentbar-download-" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
                resp.EnsureSuccessStatusCode();
                await using (var fs = File.Create(file))
                    await resp.Content.CopyToAsync(fs);
                done(file, null);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
            {
                try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                done(null, e.Message);
            }
        });
    }

    /// Checked once a minute, and only while an update is staged.
    private void SetQuietWatch(bool on)
    {
        if (!dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => SetQuietWatch(on));
            return;
        }
        quietTimer?.Stop();
        quietTimer = null;
        if (!on) return;
        quietTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = UpdateSchedule.QuietTick };
        quietTimer.Tick += (_, _) => engine.QuietTick();
        quietTimer.Start();
    }

    private void After(TimeSpan delay, Action action)
    {
        var once = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = delay };
        once.Tick += (_, _) =>
        {
            once.Stop();
            action();
        };
        once.Start();
    }

    private static string Arch() => RuntimeInformation.ProcessArchitecture switch
    {
        Architecture.Arm64 => "arm64",
        Architecture.X86 => "x86",
        _ => "x64",
    };

    private static HttpClient CreateClient()
    {
        // Downloads are tens of megabytes; the check is bounded by its own token instead.
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("AgentBar-Windows"); // GitHub rejects UA-less requests
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }
}
