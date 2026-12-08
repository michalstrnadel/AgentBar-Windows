using System.Globalization;
using System.Text;
using System.Text.Json;
using AgentBar.Core.Wiring;

namespace AgentBar.Core.Tests.Wiring;

/// The copy AgentBar keeps before it writes into an agent's settings, and the diff it
/// records. The promises worth a test are the ones a person would only find broken
/// after they needed them: the original really is kept, a launch that changes nothing
/// leaves no trace, and rotation never takes a file that is not AgentBar's own.
public class ConfigBackupTests : IDisposable
{
    private readonly TempHome _dir = new("agentbar-backup");
    private string Log => _dir.At("changes.json");

    public void Dispose() => _dir.Dispose();

    private List<string> Names() =>
        Directory.EnumerateFileSystemEntries(_dir.Path).Select(Path.GetFileName).OfType<string>()
            .OrderBy(n => n, StringComparer.Ordinal).ToList();

    private static DateTimeOffset Date(string s) =>
        new(DateTime.ParseExact(s, "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal));

    private static byte[] B(string s) => Encoding.UTF8.GetBytes(s);

    // MARK: - Names

    [Fact]
    public void TheNameSaysWhoseItIsAndWhen() =>
        Assert.Equal("settings.json.agentbar-bak-20261001-142233", ConfigBackup.BackupName("settings.json", Date("20261001-142233")));

    /// Two writes inside one second: the earlier copy is the person's original, and it
    /// must not be the one overwritten.
    [Fact]
    public void ASecondInTheSameSecondGetsACounter()
    {
        const string first = "settings.json.agentbar-bak-20261001-142233";
        Assert.Equal(first + "-1", ConfigBackup.BackupName("settings.json", Date("20261001-142233"), new HashSet<string> { first }));
        Assert.Equal(first + "-2", ConfigBackup.BackupName("settings.json", Date("20261001-142233"), new HashSet<string> { first, first + "-1" }));
    }

    /// Rotation deletes, so what it counts as "ours" is the whole safety of it.
    [Fact]
    public void OnlyAgentBarsOwnBackupsOfThatFileCount()
    {
        var listing = new[]
        {
            "settings.json",
            "settings.json.agentbar-bak-20261001-142233",
            "settings.json.agentbar-bak-mine",
            "settings.json.bak",
            "settings.local.json.agentbar-bak-20261001-142233",
        };
        Assert.Equal(new[] { "settings.json.agentbar-bak-20261001-142233" }, ConfigBackup.Backups("settings.json", listing));
    }

    [Fact]
    public void RotationKeepsTheNewestAndOrdersCountersAsNumbers()
    {
        const string b = "hooks.json.agentbar-bak-";
        var listing = new[] { b + "20261001-120000", b + "20260930-120000", b + "20261001-120000-10",
                              b + "20261001-120000-9", b + "20261002-080000", "hooks.json" };
        Assert.Equal(new[] { b + "20260930-120000", b + "20261001-120000" }, ConfigBackup.Expired("hooks.json", listing, keep: 3));
    }

    // MARK: - Writing

    [Fact]
    public void TheOriginalIsKeptBesideTheFile()
    {
        var path = _dir.At("settings.json");
        File.WriteAllBytes(path, B("{\"theme\":\"dark\"}\n"));
        var record = ConfigBackup.Write(B("{\"hooks\":{}}\n"), path, Date("20261001-142233"), Log);
        var backup = _dir.At("settings.json.agentbar-bak-20261001-142233");
        Assert.Equal(backup, record?.Backup);
        Assert.Equal("{\"theme\":\"dark\"}\n", _dir.Read("settings.json.agentbar-bak-20261001-142233"));
        Assert.Equal("{\"hooks\":{}}\n", _dir.Read("settings.json"));
        Assert.Contains("-{\"theme\":\"dark\"}", record!.Diff);
        Assert.Contains("+{\"hooks\":{}}", record.Diff);
        Assert.Equal(new[] { record }, ConfigBackup.Recent(Log));
    }

    /// A dotfiles setup: the settings file is a (relative) link into a repo. The write
    /// must land in the repo's file and leave the link a link; the backup sits next to
    /// the link, not in the repo, and keeps the target's permissions.
    [Fact]
    public void ASymlinkedSettingsFileStaysALink()
    {
        var repo = _dir.At("dotfiles");
        Directory.CreateDirectory(repo);
        var real = Path.Combine(repo, "settings.json");
        File.WriteAllBytes(real, B("{\"theme\":\"dark\"}\n"));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(real, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var link = _dir.At("settings.json");
        try { File.CreateSymbolicLink(link, Path.Combine("dotfiles", "settings.json")); }
        catch (IOException) { return; }                // no right to make links (Windows without Developer Mode)
        catch (UnauthorizedAccessException) { return; }

        var record = ConfigBackup.Write(B("{\"hooks\":{}}\n"), link, Date("20261001-142233"), Log);

        Assert.Equal(Path.Combine("dotfiles", "settings.json"), new FileInfo(link).LinkTarget);
        Assert.Equal("{\"hooks\":{}}\n", File.ReadAllText(real));
        var backup = _dir.At("settings.json.agentbar-bak-20261001-142233");
        Assert.Equal(backup, record?.Backup);
        Assert.Equal("{\"theme\":\"dark\"}\n", File.ReadAllText(backup));
        Assert.Null(new FileInfo(backup).LinkTarget);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(real));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(backup));
        }
        Assert.Equal(new[] { "settings.json" }, Directory.GetFileSystemEntries(repo).Select(Path.GetFileName));
    }

    /// The launch that finds everything already wired. Every launch is one, so any
    /// trace here would be a backup directory full of identical copies.
    [Fact]
    public void ANoOpWritesNothingKeepsNothingRecordsNothing()
    {
        var path = _dir.At("settings.json");
        var same = B("{\"hooks\":{}}\n");
        File.WriteAllBytes(path, same);
        var stamp = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, stamp);
        Assert.Null(ConfigBackup.Write(same, path, log: Log));
        Assert.Equal(new[] { "settings.json" }, Names());
        Assert.Empty(ConfigBackup.Recent(Log));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(path));
        Assert.Null(ConfigBackup.Preview(same, path));
    }

    [Fact]
    public void ANewFileHasNoBackupButIsStillRecorded()
    {
        var path = _dir.At("agentbar.json");
        var record = ConfigBackup.Write(B("{}\n"), path, log: Log);
        Assert.Null(record?.Backup);
        Assert.StartsWith($"--- /dev/null\n+++ {path}\n@@ -0,0 +1 @@\n+{{}}\n", record!.Diff);
        Assert.Equal(new[] { "agentbar.json", "changes.json" }, Names());
    }

    [Fact]
    public void OnlyTheLastFewBackupsStay()
    {
        var path = _dir.At("hooks.json");
        File.WriteAllBytes(path, B("v0\n"));
        File.WriteAllBytes(_dir.At("hooks.json.agentbar-bak-mine"), B("theirs"));
        for (var i = 1; i <= 5; i++)
            ConfigBackup.Write(B($"v{i}\n"), path, Date($"2026100{i}-120000"), Log, keep: 3);
        Assert.Equal(new[]
        {
            "changes.json", "hooks.json",
            "hooks.json.agentbar-bak-20261003-120000",
            "hooks.json.agentbar-bak-20261004-120000",
            "hooks.json.agentbar-bak-20261005-120000",
            "hooks.json.agentbar-bak-mine",
        }, Names());
        // Each copy is the version that write replaced.
        Assert.Equal("v4\n", _dir.Read("hooks.json.agentbar-bak-20261005-120000"));
        Assert.Equal(new[] { false, false, false, false, false }, ConfigBackup.Recent(Log).Select(r => r.Diff.Length == 0));
    }

    /// A preview is a question, not an answer: it must leave the disk alone.
    [Fact]
    public void APreviewTouchesNothing()
    {
        var path = _dir.At("settings.json");
        File.WriteAllBytes(path, B("a\n"));
        var record = ConfigBackup.Preview(B("b\n"), path);
        Assert.Null(record?.Backup);
        Assert.Contains("-a\n+b\n", record!.Diff);
        Assert.Equal(new[] { "settings.json" }, Names());
        Assert.Equal("a\n", _dir.Read("settings.json"));
    }

    /// A record that does not decode is set aside, not written over.
    [Fact]
    public void ACorruptRecordIsSetAsideBeforeItIsReplaced()
    {
        File.WriteAllText(Log, "[{\"path\":");
        ConfigBackup.Write(B("{}\n"), _dir.At("a.json"), log: Log);
        Assert.Single(ConfigBackup.Recent(Log));
        Assert.Contains(Names(), n => n.StartsWith("changes.corrupt-", StringComparison.Ordinal));
    }

    // MARK: - The diff

    [Fact]
    public void UnifiedDiffNumbersItsHunksTheWayDiffDoes()
    {
        var old = string.Join("\n", Enumerable.Range(1, 10).Select(i => $"line {i}")) + "\n";
        var @new = old.Replace("line 5\n", "line five\n");
        Assert.Equal("--- a\n+++ b\n@@ -2,7 +2,7 @@\n line 2\n line 3\n line 4\n-line 5\n+line five\n line 6\n line 7\n line 8\n",
                     UnifiedDiff.Unified(old, @new, "a", "b"));
    }

    [Fact]
    public void TwoDistantChangesAreTwoHunks()
    {
        var old = string.Join("\n", Enumerable.Range(1, 20).Select(i => $"l{i}")) + "\n";
        var @new = old.Replace("l2\n", "L2\n").Replace("l19\n", "L19\n");
        var diff = UnifiedDiff.Unified(old, @new, "a", "b");
        Assert.Equal(2, diff.Split("\n@@ ").Length - 1);
        Assert.Contains("@@ -1,5 +1,5 @@", diff);
        Assert.Contains("@@ -16,5 +16,5 @@", diff);
    }

    /// Codex's config gaining only a trailing newline is still a write.
    [Fact]
    public void AMissingFinalNewlineIsAChange() =>
        Assert.Contains("-model = \"o3\"\n\\ No newline at end of file\n+model = \"o3\"\n",
                        UnifiedDiff.Unified("model = \"o3\"", "model = \"o3\"\n", "a", "b"));

    [Fact]
    public void IdenticalTextsHaveNoDiff() => Assert.Empty(UnifiedDiff.Unified("x\n", "x\n", "a", "b"));

    /// A block appended to a long file costs a small table, not the file squared — and
    /// one too big for the table still comes out right, if plainer.
    [Fact]
    public void ALargeFileIsDiffedFromItsChangedMiddle()
    {
        var old = Enumerable.Range(1, 3000).Select(i => $"k{i} = 1").ToList();
        var @new = old.Concat(new[] { "# >>> agentbar >>>", "x = 1", "# <<< agentbar <<<" }).ToList();
        var rows = UnifiedDiff.AlignLarge(old, @new);
        Assert.Equal(3, rows.Count(r => r.Kind == UnifiedDiff.Kind.Add));
        Assert.Equal(3000, rows.Count(r => r.Kind == UnifiedDiff.Kind.Same));

        var fallback = UnifiedDiff.AlignLarge(new[] { "a", "b", "c" }, new[] { "x", "b", "y" }, maxCells: 1);
        Assert.Equal(new[] { UnifiedDiff.Kind.Del, UnifiedDiff.Kind.Del, UnifiedDiff.Kind.Del,
                             UnifiedDiff.Kind.Add, UnifiedDiff.Kind.Add, UnifiedDiff.Kind.Add }, fallback.Select(r => r.Kind));
    }

    // MARK: - Whose file it was

    /// Records written before the agent was named have no `agent` key; they must still
    /// read, and a record without an agent must not grow a `null`.
    [Fact]
    public void TheAgentFieldIsAdditive()
    {
        File.WriteAllText(Log, "[{\"path\":\"/h/.claude/settings.json\",\"ts\":1,\"diff\":\"x\"}]");
        var rows = ConfigBackup.Recent(Log);
        Assert.Null(rows.Single().Agent);
        var plain = JsonSerializer.Serialize(rows, new JsonSerializerOptions
        {
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        });
        Assert.DoesNotContain("agent", plain);
        Assert.DoesNotContain("isRemoval", plain, StringComparison.OrdinalIgnoreCase);

        File.Delete(Log);
        var r = ConfigBackup.Write(B("{}\n"), _dir.At("settings.json"), log: Log, agent: "gemini");
        Assert.Equal("gemini", r?.Agent);
        Assert.Equal("gemini", ConfigBackup.Recent(Log).First().Agent);
        Assert.DoesNotContain("\"backup\"", File.ReadAllText(Log));
    }

    /// A file AgentBar owns is removed the way a settings file is rewritten: the copy
    /// first, then the change, then the record — and nothing at all when there is no file.
    [Fact]
    public void RemovingKeepsACopyAndRecordsADeletion()
    {
        var path = _dir.At("agentbar.json");
        Assert.Null(ConfigBackup.Remove(path, log: Log));
        File.WriteAllBytes(path, B("{\"version\":1}\n"));
        Assert.Equal("copilot", ConfigBackup.PreviewRemoval(path, agent: "copilot")?.Agent);

        var r = ConfigBackup.Remove(path, Date("20261001-142233"), Log, agent: "copilot")!;
        Assert.False(File.Exists(path));
        Assert.Equal("{\"version\":1}\n", File.ReadAllText(r.Backup!));
        Assert.Contains("+++ /dev/null", r.Diff);
        Assert.Contains("-{\"version\":1}", r.Diff);
        Assert.True(r.IsRemoval);
        Assert.Equal(r, ConfigBackup.Recent(Log).First());
    }
}
