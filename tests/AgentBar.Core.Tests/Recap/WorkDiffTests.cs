using System.Diagnostics;
using AgentBar.Core.Recap;

namespace AgentBar.Core.Tests.Recap;

/// The arithmetic behind "7 files +210 −80". Most of this is the pure part, because
/// what can go wrong is the subtraction, not the shelling out; the few tests that run
/// a real `git` create their own repository and skip when git is not installed.
public sealed class WorkDiffTests
{
    private static Dictionary<string, WorkDiff.Stat> Stats(params (string Path, int Added, int Removed)[] pairs) =>
        pairs.ToDictionary(p => p.Path, p => new WorkDiff.Stat(p.Added, p.Removed), StringComparer.Ordinal);

    // MARK: - Parsing

    [Fact]
    public void NumstatIsReadPerFile()
    {
        var outp = WorkDiff.Numstat("10\t2\tSources/A.swift\n0\t5\tREADME.md\n");
        Assert.Equal(new WorkDiff.Stat(10, 2), outp["Sources/A.swift"]);
        Assert.Equal(new WorkDiff.Stat(0, 5), outp["README.md"]);
    }

    /// `--numstat` prints `-` in both numeric columns for a binary file. Reading that
    /// as zero would make a replaced image look like nothing happened.
    [Fact]
    public void ABinaryFileIsAFileWithNoLines()
    {
        var outp = WorkDiff.Numstat("-\t-\tSources/Sprites/clawd.png\n");
        Assert.True(outp["Sources/Sprites/clawd.png"].Binary);
        var change = WorkDiff.Delta(new Dictionary<string, WorkDiff.Stat>(), outp);
        Assert.Equal(1, change.Files);
        Assert.Equal(0, change.Added);
        Assert.Equal(0, change.Removed);
    }

    /// Paths with tabs are not a thing git emits unquoted, but a path with spaces is,
    /// and splitting on the wrong number of fields would silently drop it.
    [Fact]
    public void APathWithSpacesSurvives()
    {
        var outp = WorkDiff.Numstat("3\t1\tMacbook M3/Warp/A File.swift\n");
        Assert.Equal(new WorkDiff.Stat(3, 1), outp["Macbook M3/Warp/A File.swift"]);
    }

    /// A CRLF from a shim git must not leave a `\r` on the path.
    [Fact]
    public void CrlfOutputReadsTheSame()
    {
        var outp = WorkDiff.Numstat("3\t1\tA.cs\r\n");
        Assert.Equal(new WorkDiff.Stat(3, 1), outp["A.cs"]);
    }

    // MARK: - The subtraction

    /// The whole point. Work already uncommitted when the session opened is not the
    /// session's work, and crediting it is how a number becomes a lie.
    [Fact]
    public void WorkAlreadyThereWhenTheSessionStartedIsNotCounted()
    {
        var before = Stats(("A.swift", 100, 0));
        var after = Stats(("A.swift", 130, 10), ("B.swift", 5, 0));
        var change = WorkDiff.Delta(before, after);
        Assert.Equal(2, change.Files);
        Assert.Equal(35, change.Added);   // 30 on A, 5 on B
        Assert.Equal(10, change.Removed);
    }

    /// A session that reverted pre-existing edits leaves a smaller diff than the
    /// baseline. "−20 lines added" is not a thing anyone can read.
    [Fact]
    public void UndoingEarlierWorkFloorsAtZeroRatherThanGoingNegative()
    {
        var change = WorkDiff.Delta(Stats(("A.swift", 100, 50)), Stats(("A.swift", 10, 5)));
        Assert.Equal(new RepoChange(), change);
    }

    /// "7 files" has to mean seven files that actually differ.
    [Fact]
    public void AFileThatEndedWhereItStartedIsNotCounted()
    {
        var same = Stats(("A.swift", 12, 3));
        Assert.Equal(0, WorkDiff.Delta(same, same).Files);
    }

    [Fact]
    public void ACleanTreeThatStayedCleanIsNoChangeAtAll()
    {
        Assert.True(WorkDiff.Delta(Stats(), Stats()).IsEmpty);
    }

    /// A binary that was already modified before the session cannot be attributed
    /// either way — there are no line counts to compare — so it is left alone.
    [Fact]
    public void ABinaryThatWasAlreadyDirtyIsNotClaimed()
    {
        var binary = WorkDiff.Numstat("-\t-\ticon.png\n");
        Assert.Equal(0, WorkDiff.Delta(binary, binary).Files);
    }

    // MARK: - Wording

    [Theory]
    [InlineData(1, 3, 0, "1 file +3")]
    [InlineData(7, 210, 80, "7 files +210 −80")]
    [InlineData(2, 0, 0, "2 files")]
    public void TheTailReadsTheWayARowNeedsIt(int files, int added, int removed, string want)
    {
        Assert.Equal(want, WorkDiff.Describe(new RepoChange(files, added, removed)));
    }

    // MARK: - Refusing

    /// A session AgentBar was not running for has no baseline, and inventing one from
    /// "whatever is uncommitted right now" would report a week of work as a morning's.
    [Fact]
    public void NoBaselineMeansNoNumbers()
    {
        Assert.Null(WorkDiff.Shared.Change("never-seen", Path.GetTempPath()));
    }

    [Fact]
    public void AnEmptyCwdIsNotAskedAbout()
    {
        Assert.Null(WorkDiff.Shared.Change("x", ""));
    }

    /// Not a repository — the overwhelmingly common case for a session started in a
    /// home directory or a scratch folder.
    [Fact]
    public void SomewhereThatIsNotARepositoryHasNoBaseline()
    {
        using var tmp = new TempDir("agentbar-norepo");
        Assert.Null(WorkDiff.BaselineAt(tmp.Path));
    }

    [Fact]
    public void ADirectoryThatDoesNotExistIsNoAnswer()
    {
        Assert.Null(WorkDiff.BaselineAt(Path.Combine(Path.GetTempPath(), "agentbar-gone-" + Guid.NewGuid().ToString("N"))));
    }

    // MARK: - The record

    [Fact]
    public void ChangeRoundTripsThroughJSON()
    {
        var change = new RepoChange(7, 210, 80, "3a30264");
        var back = RepoChange.FromJson(T.El(change.Json()));
        Assert.Equal(change, back);
    }

    [Fact]
    public void AbsentIsNotZero()
    {
        Assert.Null(RepoChange.FromJson(null));
        Assert.Null(RepoChange.FromJson(T.El("\"not an object\"")));
    }

    [Fact]
    public void ADefaultChangeHasAnEmptyBaseNotNull()
    {
        Assert.Equal("", default(RepoChange).Base);
        Assert.Equal(new RepoChange(), default(RepoChange));
    }

    // MARK: - The runner

    private static (string Tool, string[] Args)? Sleeper(int seconds)
    {
        if (OperatingSystem.IsWindows())
            return ("powershell.exe", new[] { "-NoProfile", "-Command", $"Start-Sleep -Seconds {seconds}" });
        return File.Exists("/bin/sleep") ? ("/bin/sleep", new[] { seconds.ToString() }) : null;
    }

    private static (string Tool, string[] Args)? Echo()
    {
        if (OperatingSystem.IsWindows())
            return (Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe", new[] { "/d", "/c", "echo hello" });
        return File.Exists("/bin/echo") ? ("/bin/echo", new[] { "hello" }) : null;
    }

    /// The runner used to promise in a comment that a slow repository "must not pin
    /// a queue forever" and then waited with nothing to end it. A child that never
    /// returns has to come back as no answer, not as a hung queue. Tested with a sleep
    /// rather than a git command, because no git invocation hangs reliably enough to be
    /// a test.
    [Fact]
    public void AChildThatNeverReturnsGivesUp()
    {
        if (Sleeper(30) is not { } s) return;
        var watch = Stopwatch.StartNew();
        var result = WorkDiff.Run(s.Tool, s.Args, Path.GetTempPath(), timeout: 1);
        Assert.Null(result);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));   // gave up, did not hang
    }

    /// And the ordinary path still returns what the child wrote.
    [Fact]
    public void AChildThatAnswersIsRead()
    {
        if (Echo() is not { } e) return;
        var outp = WorkDiff.Run(e.Tool, e.Args, Path.GetTempPath());
        Assert.Equal("hello", outp?.Trim());
    }

    /// The reader must not wait for a free worker thread. macOS CI caught it: with the
    /// suite's other tests blocking threads in parallel, a reader queued on a shared
    /// pool sat behind them, and `echo` came back as a timeout. Here the thread pool
    /// is filled with work that blocks until the child has answered.
    [Fact]
    public void AChildIsReadEvenWhenEveryWorkerIsBusy()
    {
        if (Echo() is not { } e) return;
        // Never disposed: blockers still queued when the test ends wait on it later.
        var release = new ManualResetEventSlim(false);
        const int blockers = 64;
        try
        {
            for (var i = 0; i < blockers; i++) ThreadPool.QueueUserWorkItem(_ => release.Wait());
            var outp = WorkDiff.Run(e.Tool, e.Args, Path.GetTempPath(), timeout: 3);
            Assert.Equal("hello", outp?.Trim());
        }
        finally
        {
            release.Set();
        }
    }

    /// A missing program is no answer, never an exception.
    [Fact]
    public void AMissingProgramIsNoAnswer()
    {
        Assert.Null(WorkDiff.Run(Path.Combine(Path.GetTempPath(), "no-such-tool-" + Guid.NewGuid().ToString("N")),
                                 Array.Empty<string>(), Path.GetTempPath()));
    }

    // MARK: - A real repository

    private static string? Git(string dir, params string[] args) =>
        WorkDiff.Tool is { } tool ? WorkDiff.Run(tool, new[] { "-C", dir }.Concat(args).ToList(), dir) : null;

    /// End to end against a repository made for the test: a dirty file at the
    /// baseline is not credited, a commit and a new file afterwards are.
    [Fact]
    public void ARealRepositoryIsMeasuredFromItsBaseline()
    {
        if (WorkDiff.Tool is null) return;   // no git here: nothing to measure
        using var tmp = new TempDir("agentbar-repo");
        var d = tmp.Path;
        if (Git(d, "init", "-q") is null) return;
        Git(d, "config", "user.email", "test@example.invalid");
        Git(d, "config", "user.name", "Test");
        Git(d, "config", "commit.gpgsign", "false");
        File.WriteAllText(Path.Combine(d, "a.txt"), "one\ntwo\n");
        Git(d, "add", "a.txt");
        Assert.NotNull(Git(d, "commit", "-q", "-m", "first"));

        // Half-finished work already there when the session opened.
        File.WriteAllText(Path.Combine(d, "a.txt"), "one\ntwo\nthree\n");
        var baseline = WorkDiff.BaselineAt(d);
        Assert.NotNull(baseline);
        Assert.Equal(new WorkDiff.Stat(1, 0), baseline!.Dirt["a.txt"]);

        // The session: one more line in a.txt, committed, and a new file.
        File.WriteAllText(Path.Combine(d, "a.txt"), "one\ntwo\nthree\nfour\n");
        File.WriteAllText(Path.Combine(d, "b.txt"), "x\ny\n");
        Git(d, "add", "a.txt", "b.txt");
        Assert.NotNull(Git(d, "commit", "-q", "-m", "second"));

        var change = WorkDiff.ChangeAt(d, baseline);
        Assert.Equal(new RepoChange(2, 3, 0, baseline.Head[..7]), change);
    }

    /// A repository with no commits has no HEAD, so no baseline.
    [Fact]
    public void ARepositoryWithNoCommitsHasNoBaseline()
    {
        if (WorkDiff.Tool is null) return;
        using var tmp = new TempDir("agentbar-empty-repo");
        if (Git(tmp.Path, "init", "-q") is null) return;
        Assert.Null(WorkDiff.BaselineAt(tmp.Path));
    }

    /// `Observe` claims a baseline once per session and `Change` answers from it.
    [Fact]
    public async Task ObserveTakesABaselineThatChangeAnswersFrom()
    {
        if (WorkDiff.Tool is null) return;
        using var tmp = new TempDir("agentbar-observe-repo");
        var d = tmp.Path;
        if (Git(d, "init", "-q") is null) return;
        Git(d, "config", "user.email", "test@example.invalid");
        Git(d, "config", "user.name", "Test");
        Git(d, "config", "commit.gpgsign", "false");
        File.WriteAllText(Path.Combine(d, "a.txt"), "one\n");
        Git(d, "add", "a.txt");
        Assert.NotNull(Git(d, "commit", "-q", "-m", "first"));

        var diff = new WorkDiff();
        var s = T.Row(new { agent = "codex", state = "thinking", started = true, cwd = d }, "obs");
        await diff.Observe(new[] { s }, now: 1_000);
        Assert.Null(diff.Change("obs", d));   // nothing moved yet

        File.WriteAllText(Path.Combine(d, "a.txt"), "one\ntwo\n");
        Assert.Equal(1, diff.Change("obs", d)?.Added);

        // Gone for longer than the grace period: forgotten.
        await diff.Observe(Array.Empty<AgentBar.Core.Sessions.Session>(), now: 1_000 + 601);
        Assert.Null(diff.Change("obs", d));
    }
}
