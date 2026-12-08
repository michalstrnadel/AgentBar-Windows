using System.Text;
using AgentBar.Core.Home;
using AgentBar.Core.Journal;
using AgentBar.Core.Json;
using AgentBar.Core.Text;

namespace AgentBar.Core.Tests;

/// The lock the app and the CLI share around `history.jsonl` and `decisions.jsonl`
/// (docs/protocol.md, "Locking the journals"). Another open of the sidecar without
/// sharing stands in for the other writer: it conflicts even inside one process, on
/// Windows as a share-mode lock and elsewhere as `flock`.
public class JournalLockTests : IDisposable
{
    private readonly TempDir _dir = new("agentbar-journal-lock");
    public void Dispose() => _dir.Dispose();

    private FileStream HoldSidecar(string journal) =>
        new(JournalLock.Sidecar(journal), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    [Fact]
    public void TheSidecarSitsBesideTheJournal()
    {
        var journal = Path.Combine(_dir.Path, "decisions.jsonl");
        Assert.Equal(journal + ".lock", JournalLock.Sidecar(journal));
    }

    [Fact]
    public void AHolderElsewhereMakesItBusyAndLettingGoMakesItHeld()
    {
        var journal = Path.Combine(_dir.Path, "history.jsonl");
        var holder = HoldSidecar(journal);
        var started = DateTime.UtcNow;
        Assert.Equal(JournalLock.Outcome.Busy, JournalLock.Around(journal, new object(), o => o, TimeSpan.FromMilliseconds(200)));
        // Bounded: nothing in the app may hang on a CLI stopped while holding it.
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(1.5));
        holder.Dispose();
        Assert.Equal(JournalLock.Outcome.Held, JournalLock.Around(journal, new object(), o => o, TimeSpan.FromMilliseconds(200)));
    }

    /// While the body runs, nobody else gets the sidecar.
    [Fact]
    public void TheLockIsHeldForTheWholeBody()
    {
        var journal = Path.Combine(_dir.Path, "decisions.jsonl");
        JournalLock.Around(journal, new object(), outcome =>
        {
            Assert.Equal(JournalLock.Outcome.Held, outcome);
            Assert.ThrowsAny<IOException>(() => HoldSidecar(journal).Dispose());
        });
        HoldSidecar(journal).Dispose();   // and it is let go after
    }

    [Fact]
    public void ASidecarThatCannotBeOpenedIsUnavailable()
    {
        // The journal's folder is a file: no sidecar can exist there.
        var notADir = Path.Combine(_dir.Path, "file");
        File.WriteAllText(notADir, "x");
        var outcome = JournalLock.Around(Path.Combine(notADir, "history.jsonl"), new object(), o => o, TimeSpan.FromMilliseconds(100));
        Assert.NotEqual(JournalLock.Outcome.Held, outcome);
    }
}

/// The Windows heartbeat the hooks read to know somebody can answer.
public class AppHeartbeatTests : IDisposable
{
    private readonly TempDir _root = new("agentbar-heartbeat");
    public void Dispose() => _root.Dispose();

    [Fact]
    public void ABeatIsWhatTheHooksRead()
    {
        var hb = new AppHeartbeat(_root.Path, pid: 4242, exePath: @"C:\Program Files\AgentBar\AgentBar.exe", clock: () => 1_784_844_796.7);
        Assert.True(hb.Beat());
        Assert.Equal("{\"pid\":4242,\"ts\":1784844796}", File.ReadAllText(hb.WatcherFile));
        // The hooks' own test: fresher than 60 s.
        Assert.True(AppHeartbeat.IsFresh(_root.Path, 1_784_844_796 + 59));
        Assert.False(AppHeartbeat.IsFresh(_root.Path, 1_784_844_796 + 60));
        Assert.Empty(Directory.GetFiles(_root.Path, "*.tmp"));
    }

    [Fact]
    public void StartRecordsTheAppPathAndBeats()
    {
        var hb = new AppHeartbeat(Path.Combine(_root.Path, "fresh-root"), pid: 7, exePath: "/opt/AgentBar.exe",
                                  interval: TimeSpan.FromHours(1));
        hb.Start();
        try
        {
            Assert.Equal("/opt/AgentBar.exe", File.ReadAllText(hb.AppPathFile));
            Assert.True(AppHeartbeat.IsFresh(hb.Root, T.Now));
            Assert.True(hb.OwnsHeartbeat());
        }
        finally { hb.Stop(); }
        Assert.False(File.Exists(hb.WatcherFile));   // a clean exit takes it away
        Assert.True(File.Exists(hb.AppPathFile));     // the path stays for the next relaunch
    }

    /// A CLI `watch` that took the heartbeat over keeps it: only our own pid is removed.
    [Fact]
    public void AnotherProcessesHeartbeatIsLeftAlone()
    {
        var ours = new AppHeartbeat(_root.Path, pid: 7, exePath: "x", interval: TimeSpan.FromHours(1));
        ours.Start();
        File.WriteAllText(ours.WatcherFile, "{\"pid\":8,\"ts\":1}");
        ours.Stop();
        Assert.True(File.Exists(ours.WatcherFile));
        Assert.False(ours.OwnsHeartbeat());
    }

    [Fact]
    public void TheTimerKeepsBeating()
    {
        var clock = 1_000.0;
        var hb = new AppHeartbeat(_root.Path, pid: 7, exePath: "x", clock: () => Interlocked.CompareExchange(ref clock, 0, 0),
                                  interval: TimeSpan.FromMilliseconds(50));
        hb.Start();
        try
        {
            Interlocked.Exchange(ref clock, 2_000.0);
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && !SafeRead(hb.WatcherFile).Contains("2000")) Thread.Sleep(20);
            Assert.Contains("\"ts\":2000", SafeRead(hb.WatcherFile));
        }
        finally { hb.Stop(); }
    }

    private static string SafeRead(string path)
    {
        try { return File.ReadAllText(path); }
        catch (IOException) { return ""; }
    }
}

/// What a lenient reader lets through that JSON does not.
public class StrictJSONTests
{
    private static ReadOnlySpan<byte> B(string s) => Encoding.UTF8.GetBytes(s);

    [Fact]
    public void ATrailingCommaIsFoundOutsideStringsOnly()
    {
        Assert.True(StrictJSON.HasTrailingComma(B("{\"v\":1,}")));
        Assert.True(StrictJSON.HasTrailingComma(B("[1, 2 ,\n ]")));
        Assert.False(StrictJSON.HasTrailingComma(B("{\"v\":\",}\"}")));
        Assert.False(StrictJSON.HasTrailingComma(B("{\"v\":[1,2]}")));
    }

    [Fact]
    public void ARepeatedKeyIsFoundDecoded()
    {
        Assert.Equal("a", StrictJSON.RepeatedKey(B("{\"a\":1,\"a\":2}")));
        Assert.Equal("a", StrictJSON.RepeatedKey(B("{\"a\":1,\"\\u0061\":2}")));
        Assert.Equal("a", StrictJSON.RepeatedKey(B("{\"a\":1,\"\uFEFFa\":2}")));
        Assert.Null(StrictJSON.RepeatedKey(B("{\"a\":{\"a\":1},\"b\":[{\"a\":2}]}")));
        Assert.Null(StrictJSON.RepeatedKey(B("{\"a\":\"a\",\"b\":\"a\"}")));
    }
}

/// Swift's string semantics, where the port depends on them.
public class CharsTests
{
    [Fact]
    public void CharactersNotCodeUnitsAreCounted()
    {
        Assert.Equal(1, Chars.Count("🚀"));
        Assert.Equal("é🚀", Chars.Prefix("é🚀x", 2));
        Assert.Equal(1, Chars.Count("\r\n"));
        Assert.Equal("ab", Chars.Prefix("ab", 5));
    }

    [Fact]
    public void ControlAndFormatCharactersGo()
    {
        Assert.Equal("zerowidth", Chars.DropControls("zero\u200Bwidth\u200E"));
        Assert.Equal("a b", Chars.ReplaceControls("a\u0007b", " "));
        Assert.True(Chars.ContainsControl("a\nb"));
        Assert.False(Chars.ContainsControl("plain"));
    }

    [Fact]
    public void AByteOrderMarkInFrontOfAFileIsSkipped()
    {
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("{\"a\":1}")).ToArray();
        using var doc = JsonRead.Parse(bytes);
        Assert.NotNull(doc);
    }

    [Fact]
    public void SwiftCastsAreReproduced()
    {
        Assert.Equal(1, JsonRead.AsInt(T.El("true")));
        Assert.Null(JsonRead.AsInt(T.El("1.5")));
        Assert.Equal(3, JsonRead.AsInt(T.El("3.0")));
        Assert.False(JsonRead.AsBool(T.El("0")));
        Assert.Null(JsonRead.AsBool(T.El("2")));
        Assert.Null(JsonRead.AsNumberNotBool(T.El("true")));
        Assert.Null(JsonRead.ObjectArray(T.El("[{},1]")));
    }
}
