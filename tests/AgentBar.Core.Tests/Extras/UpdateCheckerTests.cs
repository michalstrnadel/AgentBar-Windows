using AgentBar.Core.Extras;
using AgentBar.Core.Games;
using AgentBar.Core.Surfaces;

namespace AgentBar.Core.Tests.Extras;

/// The updater installs without a click, so what decides *when* — and whether a download
/// is fit to install at all — has to be provable without a network, a real install or
/// the registry. Everything outside the process is a fake here: the download hands back
/// a temp file, staging builds a throwaway directory, the install only records that it
/// was asked.
public sealed class UpdateCheckerTests : IDisposable
{
    private readonly TempDir root = new("agentbar-update-tests");
    public void Dispose() => root.Dispose();

    private const string Newer = "999.0.0";
    private static readonly UpdateAsset Zip = new("AgentBar-win-x64.zip", "https://example.invalid/AgentBar-win-x64.zip");

    /// The fakes and what they saw.
    private sealed class Rig
    {
        public int Downloads;
        public bool DownloadFails;
        public string? VerifyReason;
        public bool Supported = true;
        public readonly List<string> Installed = new();
        public double Idle;
        public DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_000_000);
        public readonly List<UpdateStatus> Statuses = new();
        public bool? Watching;
        public readonly MemoryPrefs Defaults = new();
        private readonly string root;

        public Rig(string root) => this.root = root;

        public UpdateEngine Checker()
        {
            var deps = new UpdateDependencies
            {
                Download = (_, done) =>
                {
                    Downloads++;
                    if (DownloadFails) { done(null, "offline"); return; }
                    var zip = Path.Combine(root, $"dl-{Guid.NewGuid():N}.zip");
                    File.WriteAllBytes(zip, Array.Empty<byte>());
                    done(zip, null);
                },
                Stage = (_, version) => MakeApp(version),
                Verify = (_, _) => VerifyReason,
                AutoInstallSupported = () => Supported,
                Install = app => Installed.Add(app),
                VersionOf = dir => File.Exists(Path.Combine(dir, "version")) ? File.ReadAllText(Path.Combine(dir, "version")) : null,
                IdleSeconds = () => Idle,
                Now = () => Now,
                Main = a => a(),
                StartQuietWatch = on => Watching = on,
                Prefs = Defaults,
                CurrentVersion = "1.0.0",
            };
            var c = new UpdateEngine(deps);
            c.Changed += () => Statuses.Add(c.Status);
            return c;
        }

        /// A staging dir as `Stage` leaves one, its version written beside the app.
        public string MakeApp(string version)
        {
            var dir = Path.Combine(root, $"staging-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path.Combine(dir, "app"));
            File.WriteAllText(Path.Combine(dir, "version"), version);
            return dir;
        }
    }

    // MARK: - The decision

    [Theory]
    [InlineData(0, 0)] [InlineData(0, 2)] [InlineData(1, 0)] [InlineData(1, 2)]
    public void MayInstallOnlyWhenNothingWaits(int pending, int waiting)
    {
        var quiet = pending == 0 && waiting == 0;
        Assert.Equal(quiet, UpdateEngine.MayInstallNow(pending, waiting, 600, autoUpdate: true, ready: true));
    }

    [Theory]
    [InlineData(0.0, false)] [InlineData(299.0, false)] [InlineData(300.0, true)] [InlineData(3600.0, true)]
    public void MayInstallOnlyAfterFiveIdleMinutes(double idle, bool expected) =>
        Assert.Equal(expected, UpdateEngine.MayInstallNow(0, 0, idle, autoUpdate: true, ready: true));

    [Theory]
    [InlineData(true, true, true)] [InlineData(false, true, false)] [InlineData(true, false, false)] [InlineData(false, false, false)]
    public void MayInstallNeedsThePreferenceAndAStagedBundle(bool auto, bool ready, bool expected) =>
        Assert.Equal(expected, UpdateEngine.MayInstallNow(0, 0, 600, auto, ready));

    [Fact]
    public void UnsignedCopiesNeverInstallByThemselves()
    {
        Assert.False(UpdateSignature.AutoInstallSupported(new RunningSignature.Unsigned()));
        Assert.False(UpdateSignature.AutoInstallSupported(UpdateSignature.Running(SignatureCheck.Unsigned)));
        Assert.False(UpdateSignature.AutoInstallSupported(UpdateSignature.Running(new SignatureCheck(Authenticode.Untrusted, "CN=X"))));
        Assert.True(UpdateSignature.AutoInstallSupported(UpdateSignature.Running(new SignatureCheck(Authenticode.Valid, "CN=X"))));
    }

    [Fact]
    public void AutoUpdateIsOnUntilSwitchedOff()
    {
        var rig = new Rig(root.Path);
        var c = rig.Checker();
        Assert.True(c.AutoUpdate);
        c.AutoUpdate = false;
        Assert.False(c.AutoUpdate);
        Assert.False(rig.Defaults.GetBool("autoUpdate"));
    }

    // MARK: - Transitions

    [Fact]
    public void NewerVersionIsStagedThenWaitsForQuiet()
    {
        var rig = new Rig(root.Path);
        var c = rig.Checker();
        c.Found(Newer, Zip, manual: false);

        Assert.Equal(new[] { UpdateStatus.Available(Newer), UpdateStatus.Downloading(Newer), UpdateStatus.Ready(Newer) }, rig.Statuses);
        var staged = Assert.IsType<string>(c.Staged);
        Assert.True(Directory.Exists(staged));
        Assert.Empty(rig.Installed);
        Assert.Equal(Newer, rig.Defaults.GetString("updateStagedVersion"));
        Assert.True(rig.Watching);
    }

    [Fact]
    public void OlderOrSameVersionIsUpToDateOnlyWhenAsked()
    {
        var rig = new Rig(root.Path);
        var c = rig.Checker();
        c.Found("1.0.0", Zip, manual: false);
        Assert.Equal(UpdateStatus.Idle, c.Status);
        c.Found("0.9.0", Zip, manual: true);
        Assert.Equal(UpdateStatus.UpToDate, c.Status);
        Assert.Equal(0, rig.Downloads);
    }

    [Fact]
    public void QuietTickInstallsOnlyAtAQuietMoment()
    {
        var rig = new Rig(root.Path);
        var c = rig.Checker();
        c.Found(Newer, Zip, manual: false);

        // Nobody said what is waiting: unknown is never quiet.
        rig.Idle = 600;
        c.QuietTick();
        Assert.Empty(rig.Installed);

        var pending = 1;
        c.PendingRequests = () => pending;
        c.WaitingSessions = () => 0;
        c.QuietTick();
        Assert.Empty(rig.Installed);

        pending = 0;
        rig.Idle = 120;
        c.QuietTick();
        Assert.Empty(rig.Installed);

        rig.Idle = 301;
        var staged = c.Staged!;
        c.QuietTick();
        Assert.Equal(new[] { staged }, rig.Installed);
        // The record is gone before the swap, so a restart cannot install twice.
        Assert.Null(UpdatePrefs.Text(rig.Defaults, "updateStagedPath"));
        Assert.Equal(Newer, rig.Defaults.GetString("updateInstallAttempt"));
    }

    [Fact]
    public void SwitchedOffItOnlyOffers()
    {
        var rig = new Rig(root.Path);
        var c = rig.Checker();
        c.AutoUpdate = false;
        c.Found(Newer, Zip, manual: false);
        Assert.Equal(UpdateStatus.Available(Newer), c.Status);
        Assert.Equal(0, rig.Downloads);

        // Switching it back on picks the waiting offer up.
        c.AutoUpdate = true;
        Assert.Equal(UpdateStatus.Ready(Newer), c.Status);
    }

    [Fact]
    public void UnsignedBuildOnlyOffersButAClickStillInstalls()
    {
        var rig = new Rig(root.Path) { Supported = false };
        var c = rig.Checker();
        c.Found(Newer, Zip, manual: false);
        Assert.Equal(UpdateStatus.Available(Newer), c.Status);
        Assert.Equal(0, rig.Downloads);

        c.InstallAvailable();
        Assert.Equal(1, rig.Downloads);
        Assert.Single(rig.Installed);
    }

    [Fact]
    public void ManualCheckStagesStraightAwayWhenSupported()
    {
        var rig = new Rig(root.Path);
        var c = rig.Checker();
        c.Found(Newer, Zip, manual: true);
        Assert.Equal(UpdateStatus.Ready(Newer), c.Status);
        Assert.Empty(rig.Installed);
    }

    [Fact]
    public void ReadyRowRelaunchesOnAClick()
    {
        var rig = new Rig(root.Path);
        var c = rig.Checker();
        c.Found(Newer, Zip, manual: false);
        c.InstallAvailable(); // nothing quiet about it; the person asked
        Assert.Single(rig.Installed);
    }

    [Fact]
    public void UnverifiedBundleIsRemovedAndRetriedOnlyNextDay()
    {
        var rig = new Rig(root.Path) { VerifyReason = "wrong publisher" };
        var c = rig.Checker();
        c.Found(Newer, Zip, manual: false);

        Assert.Equal(UpdateStatus.Failed("Update could not be verified"), c.Status);
        Assert.Null(c.Staged);
        Assert.Empty(Directory.GetDirectories(root.Path, "staging-*"));
        Assert.Empty(rig.Installed);

        // Menu closed, the next timer check finds the same release: no second try today.
        c.ClearTransient();
        rig.Now += TimeSpan.FromHours(1);
        c.Found(Newer, Zip, manual: false);
        Assert.Equal(UpdateStatus.Available(Newer), c.Status);
        Assert.Equal(1, rig.Downloads);

        // The tick a day later tries once more.
        rig.Now += TimeSpan.FromHours(23);
        Assert.False(c.BeginCheck(manual: false)); // Available short-circuits to the retry, no network
        Assert.Equal(2, rig.Downloads);
        Assert.Equal(UpdateStatus.Failed("Update could not be verified"), c.Status);
    }

    [Fact]
    public void FailedDownloadDoesNotLoop()
    {
        var rig = new Rig(root.Path) { DownloadFails = true };
        var c = rig.Checker();
        c.Found(Newer, Zip, manual: false);
        Assert.Equal(UpdateStatus.Failed("Download failed"), c.Status);
        c.ClearTransient();
        c.Found(Newer, Zip, manual: false);
        c.BeginCheck(manual: false);
        Assert.Equal(1, rig.Downloads);
    }

    [Fact]
    public void AReleaseWithoutAZipIsOnlyOffered()
    {
        var rig = new Rig(root.Path);
        var c = rig.Checker();
        c.Found(Newer, null, manual: false);
        Assert.Equal(UpdateStatus.Available(Newer), c.Status);
        Assert.False(c.HasAsset);
        c.InstallAvailable();
        Assert.Equal(0, rig.Downloads);
    }

    [Fact]
    public void BeginCheckRecordsTheWallClockAndRefusesWhileBusy()
    {
        var rig = new Rig(root.Path);
        var c = rig.Checker();
        Assert.True(c.CheckIsDue());
        Assert.True(c.BeginCheck(manual: true));
        Assert.Equal(UpdateStatus.Checking, c.Status);
        Assert.False(c.CheckIsDue());
        Assert.False(c.BeginCheck(manual: true)); // one in flight
        rig.Now += UpdateSchedule.CheckEvery;
        Assert.True(c.CheckIsDue());
    }

    [Fact]
    public void ARateLimitIsNamedOnlyWhenAsked()
    {
        var rig = new Rig(root.Path);
        var c = rig.Checker();
        c.BeginCheck(manual: true);
        c.CheckFailed(manual: true, 403, "forbidden");
        Assert.Equal(UpdateStatus.Failed("GitHub is limiting requests"), c.Status);
        c.ClearTransient();
        c.BeginCheck(manual: true);
        c.CheckFailed(manual: true, null, "offline");
        Assert.Equal(UpdateStatus.Failed("Update check failed"), c.Status);
        c.ClearTransient();
        c.BeginCheck(manual: false);
        c.CheckFailed(manual: false, 429, "slow down");
        Assert.Equal(UpdateStatus.Idle, c.Status);
    }

    [Fact]
    public void ARepositoryWithNoReleaseSaysSoInsteadOfFailed()
    {
        var rig = new Rig(root.Path);
        var c = rig.Checker();
        c.BeginCheck(manual: true);
        c.CheckFailed(manual: true, 404, "not found");
        Assert.Equal(UpdateStatus.Failed("No release has been published yet"), c.Status);
    }

    [Fact]
    public void TheListedChecksumReachesVerifyAndIsKeptForTheSwap()
    {
        var rig = new Rig(root.Path);
        var seen = new List<string?>();
        var sha = new string('a', 64);
        var deps = new UpdateDependencies
        {
            Download = (_, done) => { var f = Path.Combine(root.Path, "z.zip"); File.WriteAllBytes(f, Array.Empty<byte>()); done(f, null); },
            Stage = (_, v) => rig.MakeApp(v),
            Verify = (_, expected) => { seen.Add(expected); return null; },
            AutoInstallSupported = () => true,
            Install = _ => { },
            VersionOf = _ => null,
            IdleSeconds = () => 0,
            Now = () => rig.Now,
            Main = a => a(),
            StartQuietWatch = _ => { },
            Prefs = rig.Defaults,
            CurrentVersion = "1.0.0",
        };
        var c = new UpdateEngine(deps);
        c.Found(Newer, Zip with { Sha256 = sha }, manual: false);
        Assert.Equal(sha, rig.Defaults.GetString("updateStagedSha256"));
        c.InstallAvailable();
        Assert.Equal(new[] { sha, sha }, seen);
    }

    [Fact]
    public void AVerifyThatFailsRightBeforeTheSwapInstallsNothing()
    {
        var rig = new Rig(root.Path);
        var c = rig.Checker();
        c.Found(Newer, Zip, manual: false);
        var staged = c.Staged!;
        rig.VerifyReason = "tampered since";
        c.InstallAvailable();
        Assert.Empty(rig.Installed);
        Assert.False(Directory.Exists(staged));
        Assert.Equal(UpdateStatus.Failed("Update could not be verified"), c.Status);
    }

    // MARK: - Launch

    private string PersistStaged(Rig rig, string version)
    {
        var app = rig.MakeApp(version);
        rig.Defaults.SetString("updateStagedPath", app);
        rig.Defaults.SetString("updateStagedVersion", version);
        return app;
    }

    [Fact]
    public void StagedBeforeQuitInstallsAtLaunch()
    {
        var rig = new Rig(root.Path);
        var app = PersistStaged(rig, Newer);
        var c = rig.Checker();
        Assert.True(c.ResumeAtLaunch(() => 0, () => 0));
        Assert.Equal(new[] { app }, rig.Installed);
    }

    [Fact]
    public void LaunchWithSomethingWaitingDefersToTheQuietTimer()
    {
        var rig = new Rig(root.Path);
        PersistStaged(rig, Newer);
        var c = rig.Checker();
        Assert.False(c.ResumeAtLaunch(() => 1, () => 0));
        Assert.Equal(UpdateStatus.Ready(Newer), c.Status);
        Assert.Empty(rig.Installed);
        Assert.True(rig.Watching);
    }

    /// The record says one version, the files on disk another: whatever sits at that
    /// path now is not what was verified, so it is dropped, not installed.
    [Fact]
    public void LaunchForgetsAStagedBundleThatIsNotWhatWasRecorded()
    {
        var rig = new Rig(root.Path);
        var app = rig.MakeApp("998.0.0");
        rig.Defaults.SetString("updateStagedPath", app);
        rig.Defaults.SetString("updateStagedVersion", Newer);
        var c = rig.Checker();
        Assert.False(c.ResumeAtLaunch(() => 0, () => 0));
        Assert.Equal(UpdateStatus.Idle, c.Status);
        Assert.Empty(rig.Installed);
        Assert.False(Directory.Exists(app));
        Assert.Null(UpdatePrefs.Text(rig.Defaults, "updateStagedPath"));
    }

    [Fact]
    public void LaunchForgetsARecordWhoseBundleIsGone()
    {
        var rig = new Rig(root.Path);
        rig.Defaults.SetString("updateStagedPath", Path.Combine(root.Path, "swept"));
        rig.Defaults.SetString("updateStagedVersion", Newer);
        var c = rig.Checker();
        Assert.False(c.ResumeAtLaunch(() => 0, () => 0));
        Assert.Equal(UpdateStatus.Idle, c.Status);
        Assert.Null(UpdatePrefs.Text(rig.Defaults, "updateStagedVersion"));
    }

    /// The swap script put the old files back: that counts as a failure, so the timer
    /// does not download the same release again the same day.
    [Fact]
    public void AnInstallThatDidNotStartWaitsADay()
    {
        var rig = new Rig(root.Path);
        rig.Defaults.SetString("updateInstallAttempt", Newer);
        var c = rig.Checker();
        Assert.False(c.ResumeAtLaunch(() => 0, () => 0));
        Assert.Null(UpdatePrefs.Text(rig.Defaults, "updateInstallAttempt"));
        c.Found(Newer, Zip, manual: false);
        Assert.Equal(0, rig.Downloads);
        Assert.Equal(UpdateStatus.Available(Newer), c.Status);
    }

    [Fact]
    public void AnInstallThatDidStartIsNotAFailure()
    {
        var rig = new Rig(root.Path);
        rig.Defaults.SetString("updateInstallAttempt", "1.0.0");
        var c = rig.Checker();
        Assert.False(c.ResumeAtLaunch(() => 0, () => 0));
        c.Found(Newer, Zip, manual: false);
        Assert.Equal(1, rig.Downloads);
    }
}

/// When an automatic check is due. A day on a timer stopped while the PC slept, and a
/// laptop asleep every night ran a day of releases behind.
public sealed class UpdateCadenceTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    [Fact]
    public void NeverCheckedIsDue() => Assert.True(UpdateSchedule.IsDue(null, T0));

    [Fact]
    public void DueOnTheWallClockAfterFourHours()
    {
        Assert.False(UpdateSchedule.IsDue(T0, T0.AddHours(3)));
        Assert.True(UpdateSchedule.IsDue(T0, T0 + UpdateSchedule.CheckEvery));
        // A night asleep counts: the wall clock moved even though no timer ran.
        Assert.True(UpdateSchedule.IsDue(T0, T0.AddHours(10)));
    }

    [Fact]
    public void AClockThatWentBackwardsDoesNotHoldChecksOff() =>
        Assert.True(UpdateSchedule.IsDue(T0, T0.AddSeconds(-60)));

    [Fact]
    public void TheIntervalsAreTheMacOnes()
    {
        Assert.Equal(TimeSpan.FromHours(4), UpdateSchedule.CheckEvery);
        Assert.Equal(TimeSpan.FromMinutes(15), UpdateSchedule.Tick);
        Assert.Equal(300, UpdateEngine.QuietIdle);
        Assert.Equal(TimeSpan.FromHours(23), UpdateEngine.RetryAfter);
    }

    [Fact]
    public void PrefsTimesRoundTripAndEmptyReadsAsAbsent()
    {
        var d = new MemoryPrefs();
        UpdatePrefs.SetTime(d, UpdatePrefs.LastCheckKey, T0);
        Assert.Equal(T0, UpdatePrefs.Time(d, UpdatePrefs.LastCheckKey));
        UpdatePrefs.Remove(d, UpdatePrefs.LastCheckKey);
        Assert.Null(UpdatePrefs.Time(d, UpdatePrefs.LastCheckKey));
        d.SetString(UpdatePrefs.LastCheckKey, "not a date");
        Assert.Null(UpdatePrefs.Time(d, UpdatePrefs.LastCheckKey));
    }
}
