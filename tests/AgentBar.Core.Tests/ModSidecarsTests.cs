using AgentBar.Core.Sessions;

namespace AgentBar.Core.Tests;

/// `mods.d` beside `state.d`: read cheaply, kept through a torn write, merged onto the
/// right row, and tidied once nobody needs it — all in a borrowed root.
public class ModSidecarsTests : IDisposable
{
    private readonly TempDir _root = new("agentbar-mods");
    private string Mods => _root.Sub("mods.d");
    private string State => _root.Sub("state.d");
    private static double Now => T.Now;

    public void Dispose() => _root.Dispose();

    private static HashSet<string> Ids(params string[] ids) => new(ids);

    private void WriteSidecar(string id, double? ts = null, bool ended = false, int percent = 40,
                              string[]? decisions = null, DateTime? mtime = null, object? held = null)
    {
        var o = new Dictionary<string, object?>
        {
            ["v"] = 1, ["agent"] = "claude", ["session_id"] = id, ["ts"] = ts ?? Now, ["ended"] = ended,
            ["cwd"] = "/work/proj", ["context"] = new { percent }, ["subagents"] = 1,
            ["rate_limits"] = new[] { new { kind = "five_hour", percent_used = 10 } },
            ["decisions"] = (decisions ?? Array.Empty<string>()).Select(d => new
            {
                id = d, ts = Now - 1, tool = "Bash", input = new { command = "git status" }, verdict = "allow", by = "mode",
            }).ToArray(),
        };
        if (held is not null) o["held"] = held;
        var path = T.WriteJson(Mods, $"{id}.json", o);
        if (mtime is { } m) File.SetLastWriteTimeUtc(path, m);
    }

    private void WriteRow(string id, string project = "proj", string state = "thinking", double? ts = null) =>
        T.WriteJson(State, $"{id}.json", new
        {
            agent = "claude", state, label = "Thinking…", project, cwd = "/work/proj", started = true, pid = 0, ts = ts ?? Now,
        });

    private bool Exists(string id) => File.Exists(Path.Combine(Mods, $"{id}.json"));

    [Fact]
    public void ASidecarIsReadOnceAndAgainOnlyWhenItChanges()
    {
        var sidecars = new ModSidecars(Mods);
        WriteSidecar("s1", percent: 40);
        var first = sidecars.Refresh(Ids("s1"));
        Assert.Equal(40, first.Reports["s1"].Context?.Percent);
        Assert.Equal(new[] { "s1" }, first.Changed.Select(r => r.SessionId));
        // Nothing moved: nothing to hand on.
        var second = sidecars.Refresh(Ids("s1"));
        Assert.Empty(second.Changed);
        Assert.Equal(40, second.Reports["s1"].Context?.Percent);
        WriteSidecar("s1", percent: 71, mtime: DateTime.UtcNow.AddSeconds(5));
        Assert.Equal(71, sidecars.Refresh(Ids("s1")).Changed.First().Context?.Percent);
    }

    /// The one file in the protocol that can be caught half-written: the last good
    /// report stands until the next whole one lands.
    [Fact]
    public void ATornWriteKeepsTheLastGoodReport()
    {
        var sidecars = new ModSidecars(Mods);
        WriteSidecar("s1", percent: 55);
        sidecars.Refresh(Ids("s1"));
        File.WriteAllText(Path.Combine(Mods, "s1.json"), "{\"v\":1,\"agent\":\"claude\",\"session_id\":\"s1\",\"ts\":17");
        File.SetLastWriteTimeUtc(Path.Combine(Mods, "s1.json"), DateTime.UtcNow.AddSeconds(1));
        var torn = sidecars.Refresh(Ids("s1"));
        Assert.Equal(55, torn.Reports["s1"].Context?.Percent);
        Assert.Empty(torn.Changed);
        WriteSidecar("s1", percent: 60, mtime: DateTime.UtcNow.AddSeconds(3));
        Assert.Equal(60, sidecars.Refresh(Ids("s1")).Reports["s1"].Context?.Percent);
    }

    /// The permission hook's prompt marker goes with its session's row.
    [Fact]
    public void APromptMarkerGoesWithItsRow()
    {
        File.WriteAllText(Path.Combine(Mods, ".prompted-s1"), "1");
        File.WriteAllText(Path.Combine(Mods, ".prompted-s2"), "1");
        new ModSidecars(Mods).Refresh(Ids("s1"));
        Assert.True(File.Exists(Path.Combine(Mods, ".prompted-s1")));
        Assert.False(File.Exists(Path.Combine(Mods, ".prompted-s2")));
    }

    [Fact]
    public void OurOwnMemoryFileIsNotASidecar()
    {
        File.WriteAllText(Path.Combine(Mods, ".ingested.json"), "{\"v\":1,\"sessions\":{}}");
        var pass = new ModSidecars(Mods).Refresh(Ids());
        Assert.Empty(pass.Reports);
        Assert.True(File.Exists(Path.Combine(Mods, ".ingested.json")));
    }

    [Fact]
    public void AnEndedSessionsSidecarGoesWithItsRow()
    {
        var sidecars = new ModSidecars(Mods);
        WriteSidecar("s1", ended: true);
        // The row is still there: the file stays, whatever it says.
        Assert.Empty(sidecars.Refresh(Ids("s1")).Pruned);
        Assert.True(Exists("s1"));
        var gone = sidecars.Refresh(Ids());
        Assert.Equal(new[] { "s1" }, gone.Pruned);
        Assert.False(Exists("s1"));
        Assert.False(gone.Reports.ContainsKey("s1"));
    }

    [Fact]
    public void AQuietDayOldSidecarGoesOnceItsRowIsGone()
    {
        var sidecars = new ModSidecars(Mods);
        WriteSidecar("old", ts: Now - 90_000);
        WriteSidecar("fresh");
        WriteSidecar("kept", ts: Now - 90_000);
        var pass = sidecars.Refresh(Ids("kept"));
        Assert.Equal(new[] { "old" }, pass.Pruned);
        Assert.False(Exists("old"));
        Assert.True(Exists("fresh"));   // not ended, not old: the row may not exist yet
        Assert.True(Exists("kept"));    // its row is still on disk
    }

    [Fact]
    public void JunkThatNeverParsedGoesByItsOwnAge()
    {
        var path = Path.Combine(Mods, "junk.json");
        File.WriteAllText(path, "not json");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(-90_000));
        Assert.Equal(new[] { "junk" }, new ModSidecars(Mods).Refresh(Ids()).Pruned);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void OrphanRule()
    {
        var r = new ModReport { SessionId = "s", Ts = 1_000 };
        Assert.False(ModSidecars.IsOrphan(r, 1_000, 1_000 + 3_600));
        Assert.True(ModSidecars.IsOrphan(r, 1_000, 1_000 + 86_401));
        Assert.True(ModSidecars.IsOrphan(r with { Ended = true }, 1_000, 1_001));
        Assert.False(ModSidecars.IsOrphan(null, 0, 1e9));
    }

    // MARK: - Onto the rows

    private SessionStore Store() => new(State, new ModSidecars(Mods), FixedProbe.AllAlive);

    [Fact]
    public void TheStoreMergesTheModsFiguresOntoTheirRow()
    {
        WriteRow("s1");
        WriteRow("s2", project: "other");
        WriteSidecar("s1", percent: 82);
        var s = Store();
        var seen = new List<IReadOnlyList<Session>>();
        s.Changed += seen.Add;
        s.Refresh();
        var one = seen[^1].First(x => x.Id == "s1");
        Assert.True(one.ModSeen);
        Assert.Equal(82, one.ContextPercent);
        Assert.Equal(1, one.Subagents);
        var two = seen[^1].First(x => x.Id == "s2");
        Assert.False(two.ModSeen);
        Assert.Null(two.ContextPercent);

        // A context figure that moves is a visible change on its own.
        WriteSidecar("s1", percent: 91, mtime: DateTime.UtcNow.AddSeconds(4));
        s.Refresh();
        Assert.Equal(2, seen.Count);
        Assert.Equal(91, seen[^1].First(x => x.Id == "s1").ContextPercent);
        // And one that does not, is not.
        s.Refresh();
        Assert.Equal(2, seen.Count);
    }

    private sealed class Recorder : IDecisionIngest
    {
        public readonly List<string> Ids = new();
        public void Ingest(IReadOnlyList<ModReport> changed, IReadOnlyDictionary<string, string> projects,
                           IReadOnlySet<string> onDisk) =>
            Ids.AddRange(changed.SelectMany(r => r.Decisions.Select(d => d.Id)));
    }

    [Fact]
    public void TheStoreHandsChangedReportsToTheLedgerIngest()
    {
        WriteRow("s1");
        WriteSidecar("s1", decisions: new[] { "toolu_a", "toolu_b" });
        var rec = new Recorder();
        var s = Store();
        s.Ingest = rec;
        var quota = 0;
        s.LiveQuota = reports => quota = reports.Count;
        s.Refresh();
        s.Refresh();   // nothing moved: nothing handed over
        Assert.Equal(new[] { "toolu_a", "toolu_b" }, rec.Ids);
        Assert.Equal(1, quota);
        WriteSidecar("s1", decisions: new[] { "toolu_a", "toolu_b", "toolu_c" }, mtime: DateTime.UtcNow.AddSeconds(4));
        s.Refresh();
        Assert.Equal(5, rec.Ids.Count);   // the whole changed report: once-per-id is the ingest's job
    }

    /// A call a mod is holding turns a working row into a waiting one that says so — and
    /// only while the row has not moved since the hold began.
    [Fact]
    public void AHeldCallTurnsAWorkingRowIntoAWaitingOne()
    {
        var ts = Math.Floor(Now) - 10;
        WriteRow("s1", ts: ts);
        WriteSidecar("s1", held: new { tool = "Bash", since = ts + 1, input = new { command = "rm -r build" } });
        var row = Store().Let(s => { s.Refresh(); return s.Sessions.Single(); });
        Assert.Equal(SessionState.Permission, row.State);
        Assert.True(row.HeldByMod);
        Assert.Equal("Held before it runs: rm -r build", row.Label);
        Assert.Equal("waiting on you", row.PermissionWord);

        // The row moved on after the hold began: no longer held.
        WriteRow("s1", ts: ts + 5);
        var moved = Store().Let(s => { s.Refresh(); return s.Sessions.Single(); });
        Assert.Equal(SessionState.Thinking, moved.State);
        Assert.False(moved.HeldByMod);
    }

    [Fact]
    public void AHeldLabelIsCut()
    {
        var label = SessionStore.HeldLabel(new ModReport.HeldCall { Tool = "Bash", Command = new string('x', 100), Since = 1 });
        Assert.Equal("Held before it runs: " + new string('x', 79) + "…", label);
        Assert.Equal("Held before it runs: Edit /a/b", SessionStore.HeldLabel(new ModReport.HeldCall { Tool = "Edit", FilePath = "/a/b", Since = 1 }));
    }
}

internal static class LetExtension
{
    public static R Let<TIn, R>(this TIn value, Func<TIn, R> f) => f(value);
}
