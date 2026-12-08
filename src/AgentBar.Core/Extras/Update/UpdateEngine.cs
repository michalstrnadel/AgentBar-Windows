using AgentBar.Core.Games;
using AgentBar.Core.Surfaces;

namespace AgentBar.Core.Extras;

/// The updater's state machine (macOS `UpdateChecker`, minus the network and the files):
/// in-app updates from GitHub Releases — no installer service, no windows, no daemons.
/// A quiet check every few hours plus a "Check for Updates…" menu row. With **Install
/// updates automatically** on (the default), a newer release is downloaded, checked and
/// staged in the background, and installed at the first quiet moment: nothing waiting on
/// the human, and nobody at the keyboard for five minutes. Installing swaps the files in
/// place and restarts. All state surfaces as that single menu row — nothing appears on
/// screen to announce an update, before or after. The one window is `UpdatePrompt`, and
/// only a click on "Check for Updates…" opens it (`UpdatePromptContent.MayOpen`).
///
/// `AgentBar.Extras.UpdateChecker` does the HTTP and owns the timers; everything that
/// decides lives here, behind `UpdateDependencies`, so tests drive it with fakes.
public sealed class UpdateEngine
{
    /// Five minutes without keyboard or mouse: long enough that a restart lands on
    /// nobody's half-finished click, short enough that a lunch break does it.
    public static readonly double QuietIdle = 5 * 60;
    /// A failed automatic download or verification is tried again at most once a day,
    /// however often the checks themselves run.
    public static readonly TimeSpan RetryAfter = TimeSpan.FromHours(23);

    private readonly UpdateDependencies deps;
    private UpdateAsset? asset;

    public UpdateEngine(UpdateDependencies deps) => this.deps = deps;

    public UpdateStatus Status { get; private set; } = UpdateStatus.Idle;
    /// Fired whenever `Status` changes, on whatever thread `Main` runs.
    public event Action? Changed;
    /// What is waiting on the human right now, supplied from the live stores. Unset means
    /// unknown, and unknown is never a quiet moment.
    public Func<int>? PendingRequests { get; set; }
    public Func<int>? WaitingSessions { get; set; }
    /// The staging directory while `Status` is Ready.
    public string? Staged { get; private set; }
    /// The newest release's notes as GitHub carries them, from the last check that found
    /// one — what What's New shows before anything is downloaded.
    public string? ReleaseBody { get; private set; }

    public string CurrentVersion => deps.CurrentVersion;

    /// Settings ▸ General ▸ Install updates automatically. On unless switched off.
    public bool AutoUpdate
    {
        get => UpdatePrefs.AutoUpdate(deps.Prefs);
        set
        {
            UpdatePrefs.SetAutoUpdate(deps.Prefs, value);
            if (value && Status.State == UpdateStatus.Kind.Available) AutoStageIfAllowed();
        }
    }

    /// The one decision behind an install nobody clicked. Everything must hold: a restart
    /// must never strand a hook that is waiting on an answer — it would fall back to the
    /// terminal prompt, but the person was looking at AgentBar's.
    public static bool MayInstallNow(int pendingRequests, int waitingSessions, double idleSeconds,
                                     bool autoUpdate, bool ready) =>
        autoUpdate && ready && pendingRequests == 0 && waitingSessions == 0 && idleSeconds >= QuietIdle;

    // MARK: - Checking

    /// Whether the wall clock says an automatic check is due.
    public bool CheckIsDue() => UpdateSchedule.IsDue(UpdatePrefs.Time(deps.Prefs, UpdatePrefs.LastCheckKey), deps.Now());

    /// The start of a check. True when the caller should go to the network; false when
    /// the state says there is nothing to ask (one in flight, an update already staged),
    /// or when an automatic check found an offer already on screen — which is also the
    /// once-a-day retry of an automatic download that failed (`RetryAfter` gates it).
    public bool BeginCheck(bool manual)
    {
        switch (Status.State)
        {
            case UpdateStatus.Kind.Checking or UpdateStatus.Kind.Downloading or UpdateStatus.Kind.Ready:
                return false;
            case UpdateStatus.Kind.Available when !manual:
                AutoStageIfAllowed();
                return false;
        }
        if (manual) SetStatus(UpdateStatus.Checking);
        UpdatePrefs.SetTime(deps.Prefs, UpdatePrefs.LastCheckKey, deps.Now());
        return true;
    }

    /// The check could not be read. Silent when automatic: a laptop that is offline is
    /// not an error. A refusal from GitHub is worth naming when asked: a rate limit
    /// passes, and "failed" alone reads as broken. The reason goes to the log either way,
    /// or a bug report has nothing to go on.
    public void CheckFailed(bool manual, int? httpStatus, string detail)
    {
        deps.Log($"AgentBar update: check failed: {detail}" + (httpStatus is { } h ? $" (HTTP {h})" : ""));
        // 404 from /releases/latest: the repository has no release yet, which is not
        // a failure of this PC — "failed" sent people looking for a broken network.
        var why = httpStatus switch
        {
            403 or 429 => "GitHub is limiting requests",
            404 => "No release has been published yet",
            _ => "Update check failed",
        };
        SetStatus(manual ? UpdateStatus.Failed(why) : UpdateStatus.Idle);
    }

    /// What a check learned. Split from the request so tests can drive it.
    public void Found(string latest, UpdateAsset? zip, bool manual, string? notes = null)
    {
        if (!UpdateRelease.IsNewer(latest, deps.CurrentVersion))
        {
            SetStatus(manual ? UpdateStatus.UpToDate : UpdateStatus.Idle);
            return;
        }
        asset = zip;
        ReleaseBody = notes;
        SetStatus(UpdateStatus.Available(latest));
        // A click on "Check for Updates…" is the person asking, so it is not held to the
        // once-a-day retry; the timer is.
        if (!manual) AutoStageIfAllowed();
        else if (AutoUpdate && deps.AutoInstallSupported()) Stage(latest, auto: true);
    }

    /// Whether there is anything to download. A release without a zip for this PC can
    /// only be offered as a page to open.
    public bool HasAsset => asset is not null;

    /// Start the background download for an Available version, if the preference, the
    /// running signature and the retry budget all allow it.
    private void AutoStageIfAllowed()
    {
        if (Status.State != UpdateStatus.Kind.Available || !AutoUpdate || !deps.AutoInstallSupported()) return;
        if (UpdatePrefs.Time(deps.Prefs, UpdatePrefs.LastFailureKey) is { } last && deps.Now() - last < RetryAfter) return;
        Stage(Status.Value, auto: true);
    }

    /// "Up to date" / "failed" are moment-in-time answers; forget them once the menu
    /// closes so the row is a fresh "Check for Updates…" next open.
    public void ClearTransient()
    {
        if (Status.State is UpdateStatus.Kind.UpToDate or UpdateStatus.Kind.Failed) SetStatus(UpdateStatus.Idle);
    }

    // MARK: - Installing

    /// The menu row's click: "Install & Restart" on Available, "Restart now" on Ready.
    /// Either way it installs immediately, quiet or not.
    public void InstallAvailable()
    {
        switch (Status.State)
        {
            case UpdateStatus.Kind.Available: Stage(Status.Value, auto: false); break;
            case UpdateStatus.Kind.Ready: InstallStaged(); break;
        }
    }

    /// Download, stage and verify; then wait for a quiet moment (`auto`) or install
    /// straight away (a click).
    private void Stage(string v, bool auto)
    {
        if (asset is not { } zip) return;
        SetStatus(UpdateStatus.Downloading(v));
        deps.Download(zip.Url, (file, error) =>
        {
            if (file is null || error is not null)
            {
                deps.Log($"AgentBar update: download failed: {error ?? "no file on disk"}");
                deps.Main(() => Fail("Download failed"));
                return;
            }
            // Still on the download's own thread: unzipping does not belong on the UI one.
            string work;
            try { work = deps.Stage(file, v); }
            catch (Exception e)
            {
                deps.Log($"AgentBar update: stage failed: {e.Message}");
                deps.Main(() => Fail("Install failed"));
                return;
            }
            if (deps.Verify(work, zip.Sha256) is { } reason)
            {
                deps.Log($"AgentBar update: {v} rejected: {reason}");
                RemoveDir(work);
                deps.Main(() => Fail("Update could not be verified"));
                return;
            }
            deps.Main(() =>
            {
                Staged = work;
                UpdatePrefs.SetText(deps.Prefs, UpdatePrefs.StagedPathKey, work);
                UpdatePrefs.SetText(deps.Prefs, UpdatePrefs.StagedVersionKey, v);
                UpdatePrefs.SetText(deps.Prefs, UpdatePrefs.StagedSha256Key, zip.Sha256);
                SetStatus(UpdateStatus.Ready(v));
                if (auto) deps.StartQuietWatch(true);
                else InstallStaged();
            });
        });
    }

    /// Every failure is recorded, so the timer does not try again within the day and a
    /// release that will not verify cannot become a loop.
    private void Fail(string reason)
    {
        UpdatePrefs.SetTime(deps.Prefs, UpdatePrefs.LastFailureKey, deps.Now());
        SetStatus(UpdateStatus.Failed(reason));
    }

    /// One look at whether now is the moment, once a minute and only while an update is
    /// staged: there is nothing to decide otherwise, so nothing runs.
    public void QuietTick()
    {
        if (Status.State != UpdateStatus.Kind.Ready || Staged is null)
        {
            deps.StartQuietWatch(false);
            return;
        }
        var idle = deps.IdleSeconds();
        if (!MayInstallNow(PendingRequests?.Invoke() ?? 1, WaitingSessions?.Invoke() ?? 1, idle,
                           AutoUpdate && deps.AutoInstallSupported(), ready: true)) return;
        deps.Log($"AgentBar update: nothing waiting and idle {(int)idle}s, installing {Status.Value} automatically");
        InstallStaged();
    }

    /// The launch-time half: an update staged before the app last quit is installed now,
    /// before anything is on screen — the one moment a restart is invisible, so it does
    /// not wait for five idle minutes. Anything waiting on the human (read from disk; the
    /// stores have not started) still defers it to the quiet-moment timer. No network
    /// here: a fresh check would hold up the launch, and the scheduled check finds the
    /// next release anyway. Returns true when the app is restarting and launch should go
    /// no further.
    public bool ResumeAtLaunch(Func<int> pendingRequests, Func<int> waitingSessions)
    {
        var d = deps.Prefs;
        // The last install named a version this copy is not: the swap script put the old
        // files back. Count it as a failure so the timer waits a day.
        if (UpdatePrefs.Text(d, UpdatePrefs.AttemptKey) is { } attempt)
        {
            UpdatePrefs.Remove(d, UpdatePrefs.AttemptKey);
            if (UpdateRelease.IsNewer(attempt, deps.CurrentVersion))
            {
                deps.Log($"AgentBar update: {attempt} did not start, still on {deps.CurrentVersion}");
                UpdatePrefs.SetTime(d, UpdatePrefs.LastFailureKey, deps.Now());
            }
        }
        if (UpdatePrefs.Text(d, UpdatePrefs.StagedPathKey) is not { } path
            || UpdatePrefs.Text(d, UpdatePrefs.StagedVersionKey) is not { } version) return false;
        var onDisk = deps.VersionOf(path);
        if (onDisk is null || !UpdateRelease.SameVersion(onDisk, version) || !UpdateRelease.IsNewer(version, deps.CurrentVersion))
        {
            // Swept from the temp dir, or overtaken by an install from elsewhere.
            ForgetStaged(path);
            return false;
        }
        Staged = path;
        asset = null;
        SetStatus(UpdateStatus.Ready(version));
        if (!AutoUpdate || !deps.AutoInstallSupported() || pendingRequests() != 0 || waitingSessions() != 0)
        {
            deps.StartQuietWatch(true);
            return false;
        }
        deps.Log($"AgentBar update: installing {version}, staged before the last quit");
        return InstallStaged();
    }

    /// Verify once more right before the swap — the staged copy sat in a temp dir since —
    /// then hand over. Returns true when the app is on its way out.
    private bool InstallStaged()
    {
        if (Status.State != UpdateStatus.Kind.Ready || Staged is not { } work) return false;
        var v = Status.Value;
        deps.StartQuietWatch(false);
        var sha = UpdatePrefs.Text(deps.Prefs, UpdatePrefs.StagedSha256Key);
        if (deps.Verify(work, sha) is { } reason)
        {
            deps.Log($"AgentBar update: {v} rejected before install: {reason}");
            ForgetStaged(work);
            Fail("Update could not be verified");
            return false;
        }
        // Forgotten before the swap: the files are about to move, and a restart must never
        // find a record pointing at them and try again.
        ForgetStaged(null);
        UpdatePrefs.SetText(deps.Prefs, UpdatePrefs.AttemptKey, v);
        try
        {
            deps.Install(work);
            return true;
        }
        catch (Exception e)
        {
            deps.Log($"AgentBar update: swap failed: {e.Message}");
            UpdatePrefs.Remove(deps.Prefs, UpdatePrefs.AttemptKey);
            RemoveDir(work);
            Fail("Install failed");
            return false;
        }
    }

    private void ForgetStaged(string? removing)
    {
        Staged = null;
        UpdatePrefs.Remove(deps.Prefs, UpdatePrefs.StagedPathKey);
        UpdatePrefs.Remove(deps.Prefs, UpdatePrefs.StagedVersionKey);
        UpdatePrefs.Remove(deps.Prefs, UpdatePrefs.StagedSha256Key);
        if (removing is not null) RemoveDir(removing);
    }

    /// A rejected staging dir holds a full copy of the app; it must not outlive the attempt.
    private static void RemoveDir(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void SetStatus(UpdateStatus s)
    {
        if (s == Status) return;
        Status = s;
        Changed?.Invoke();
    }
}

/// Everything that reaches outside the process, so the state machine can be driven by
/// tests with fakes and never touch the network, the real install or the registry.
public sealed class UpdateDependencies
{
    /// Download `url` to a file; `done(path, error)` on any thread.
    public required Action<string, Action<string?, string?>> Download { get; init; }
    /// Downloaded zip + the version it must contain → the staging (work) directory.
    /// Throws when the zip is not that version of AgentBar.
    public required Func<string, string, string> Stage { get; init; }
    /// The staging dir and the SHA-256 the release listed → null when it may be
    /// installed, otherwise the reason (`UpdateSignature.Decide`).
    public required Func<string, string?, string?> Verify { get; init; }
    /// False for an unsigned running copy, or a sandbox — see `UpdateSignature.AutoInstallSupported`.
    public required Func<bool> AutoInstallSupported { get; init; }
    /// Hand the staging dir to the swap and exit. Throws when the swap could not start.
    public required Action<string> Install { get; init; }
    /// The version of the app in a staging dir, or null when there is none.
    public required Func<string, string?> VersionOf { get; init; }
    public required Func<double> IdleSeconds { get; init; }
    public required Func<DateTimeOffset> Now { get; init; }
    /// Where download completions hop back to; inline under test.
    public required Action<Action> Main { get; init; }
    /// Start (true) or stop (false) the once-a-minute quiet-moment watch.
    public required Action<bool> StartQuietWatch { get; init; }
    public required IPrefsStore Prefs { get; init; }
    public required string CurrentVersion { get; init; }
    public Action<string> Log { get; init; } = _ => { };
}
