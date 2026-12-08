using AgentBar.Core.Settings;
using AgentBar.Core.Wiring;

namespace AgentBar.Core.Tests.Settings;

/// The diff sheet's words: what is written, where the original went, and what the
/// buttons do — for the whole record and for one agent's switch.
public class ConfigChangesTests
{
    private static readonly ConfigChanges.Mode Wire = new ConfigChanges.Mode.Toggle("codex", "Codex", true);
    private static readonly ConfigChanges.Mode Unwire = new ConfigChanges.Mode.Toggle("codex", "Codex", false);

    private static ConfigBackup.Record Rec(string path, string? backup = null, double ts = 1_790_000_000) =>
        new() { Path = path, Backup = backup, Ts = ts, Diff = "" };

    [Fact]
    public void PendingComesFirst()
    {
        var e = ConfigChanges.Entries(new[] { Rec("/a") }, new[] { Rec("/b"), Rec("/c") });
        Assert.Equal(new[] { "/a", "/b", "/c" }, e.Select(x => x.Record.Path));
        Assert.Equal(new[] { true, false, false }, e.Select(x => x.Pending));
    }

    [Fact]
    public void TheCaptionSaysWhereTheOriginalWent()
    {
        var pending = new ConfigChanges.Entry(Rec("/h/.codex/hooks.json"), true);
        Assert.StartsWith("The next launch writes this.", ConfigChanges.Caption(pending, ConfigChanges.Mode.Everything, _ => true));
        Assert.Equal("Apply creates this file.", ConfigChanges.Caption(pending, Wire, _ => false));

        var created = new ConfigChanges.Entry(Rec("/x"), false);
        Assert.Equal("AgentBar created this file, so there was nothing to keep.",
            ConfigChanges.Caption(created, ConfigChanges.Mode.Everything));
        var kept = new ConfigChanges.Entry(Rec("/x", "/x.agentbar-backup-1"), false);
        Assert.StartsWith("The file as it was is kept as", ConfigChanges.Caption(kept, ConfigChanges.Mode.Everything, _ => true));
        Assert.Contains("since rotated away", ConfigChanges.Caption(kept, ConfigChanges.Mode.Everything, _ => false));
    }

    [Fact]
    public void TheHeadingAndButtonsFollowTheMode()
    {
        Assert.Equal("Wire AgentBar into Codex", ConfigChanges.Heading(Wire).Title);
        Assert.Equal("Leave Codex alone", ConfigChanges.Heading(Unwire).Title);
        Assert.StartsWith("What AgentBar changed", ConfigChanges.Heading(ConfigChanges.Mode.Everything).Title);
        Assert.Equal("Wire it", ConfigChanges.ApplyTitle((ConfigChanges.Mode.Toggle)Wire));
        Assert.Equal("Turning off…", ConfigChanges.ApplyTitle((ConfigChanges.Mode.Toggle)Unwire, busy: true));
        Assert.Contains("already there", ConfigChanges.EmptyText(Wire));

        var pending = new[] { new ConfigChanges.Entry(Rec("/a"), true) };
        Assert.True(ConfigChanges.ShowsWriteNow(ConfigChanges.Mode.Everything, pending));
        Assert.False(ConfigChanges.ShowsWriteNow(Wire, pending));
        Assert.False(ConfigChanges.ShowsWriteNow(ConfigChanges.Mode.Everything, new[] { new ConfigChanges.Entry(Rec("/a"), false) }));
    }

    [Fact]
    public void TheTitleIsATimeTodayAndADateBefore()
    {
        var utc = TimeZoneInfo.Utc;
        var now = DateTimeOffset.FromUnixTimeSeconds(1_790_000_000);
        var today = new ConfigChanges.Entry(Rec("/x", ts: 1_790_000_000 - 60), false);
        var before = new ConfigChanges.Entry(Rec("/x", ts: 1_790_000_000 - 3 * 86_400), false);
        Assert.Matches(@"^\d\d:\d\d · ", ConfigChanges.Title(today, now, utc));
        Assert.Matches(@"^\d{1,2} [A-Z][a-z]{2} \d\d:\d\d · ", ConfigChanges.Title(before, now, utc));
        Assert.StartsWith("Not written yet · ", ConfigChanges.Title(new ConfigChanges.Entry(Rec("/x"), true), now, utc));
    }

    [Fact]
    public void DiffLinesAreColouredTheWayTerminalsDo()
    {
        Assert.Equal(ConfigChanges.DiffTone.Header, ConfigChanges.Tone("--- a/settings.json"));
        Assert.Equal(ConfigChanges.DiffTone.Header, ConfigChanges.Tone("+++ b/settings.json"));
        Assert.Equal(ConfigChanges.DiffTone.Hunk, ConfigChanges.Tone("@@ -1,3 +1,4 @@"));
        Assert.Equal(ConfigChanges.DiffTone.Added, ConfigChanges.Tone("+  \"hooks\": {"));
        Assert.Equal(ConfigChanges.DiffTone.Removed, ConfigChanges.Tone("-  \"x\": 1"));
        Assert.Equal(ConfigChanges.DiffTone.Note, ConfigChanges.Tone("\\ No newline at end of file"));
        Assert.Equal(ConfigChanges.DiffTone.Context, ConfigChanges.Tone("   \"y\": 2"));
    }
}

/// Diagnostics shows only what needs attention, and never more rows than fit.
public class DiagnosticsTextTests
{
    private static Diagnostics.Check C(string id, Diagnostics.Status s) => new(id, id, s);

    [Fact]
    public void AllGreenIsOneLine()
    {
        var s = DiagnosticsText.Summarise(new[] { C("a", Diagnostics.Status.Ok), C("b", Diagnostics.Status.Ok) });
        Assert.Equal("2 checks, nothing wrong.", s.Text);
        Assert.Empty(s.Shown);
        Assert.False(s.Broken);
        Assert.Null(s.More);
    }

    [Fact]
    public void FailuresLeadAndTheRestAreInTheReport()
    {
        var found = new[]
        {
            C("w1", Diagnostics.Status.Warn), C("ok", Diagnostics.Status.Ok), C("f1", Diagnostics.Status.Fail),
            C("w2", Diagnostics.Status.Warn), C("w3", Diagnostics.Status.Warn), C("f2", Diagnostics.Status.Fail),
        };
        var s = DiagnosticsText.Summarise(found);
        Assert.Equal("2 broken · 3 worth a look", s.Text);
        Assert.True(s.Broken);
        Assert.Equal(new[] { "f1", "f2", "w1", "w2" }, s.Shown.Select(c => c.Id));
        Assert.StartsWith("…and 1 more", s.More);
    }
}
