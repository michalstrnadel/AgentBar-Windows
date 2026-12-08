using AgentBar.Core.Extras;
using AgentBar.Core.Sessions;
using AgentBar.Core.Tests.Surfaces;

namespace AgentBar.Core.Tests.Extras;

/// The one place AgentBar puts text into somebody's terminal: only the dropped paths,
/// quoted, one line, never a Return, and only into a verified tab.
public class DropToAgentTests
{
    private static Session Row(string entrypoint = "cli", int pid = 4242, string id = "s") =>
        S.Make(id, SessionState.Thinking, entrypoint: entrypoint) with { Pid = pid };

    [Fact]
    public void PathsAreQuotedTheWayWindowsTerminalQuotesADrag()
    {
        Assert.Equal("C:\\repo\\a.txt", DropToAgent.Escape("C:\\repo\\a.txt"));
        Assert.Equal("\"C:\\My Files\\a b.png\"", DropToAgent.Escape("C:\\My Files\\a b.png"));
        Assert.Equal("\"C:\\x\\it's & (1).txt\"", DropToAgent.Escape("C:\\x\\it's & (1).txt"));
        Assert.Equal("\"C:\\x\\$env;100%.txt\"", DropToAgent.Escape("C:\\x\\$env;100%.txt"));
    }

    [Fact]
    public void TheTextIsOneLineWithATrailingSpaceAndNoReturn()
    {
        var text = DropToAgent.Text(new[] { "C:\\a.txt", "C:\\b c.txt" });
        Assert.Equal("C:\\a.txt \"C:\\b c.txt\" ", text);
        Assert.DoesNotContain('\r', text!);
        Assert.DoesNotContain('\n', text!);
    }

    /// A path carrying a line break would be a Return; one carrying a quote would end the
    /// quoting. Neither is a real Windows file, and neither is typed.
    [Fact]
    public void WhatCouldBecomeAReturnOrBreakTheQuotingIsLeftOut()
    {
        Assert.Equal("C:\\ok.txt ", DropToAgent.Text(new[] { "C:\\a\nrm -rf.txt", "C:\\ok.txt", "C:\\b\r.txt", "C:\\\"q\".txt",
                                                            "C:\\ls\u2028x", "", "C:\\nul\0x" }));
        Assert.Null(DropToAgent.Text(new[] { "C:\\a\n" }));
        Assert.Null(DropToAgent.Text(Array.Empty<string>()));
    }

    [Fact]
    public void ASessionWithNowhereForAPathToGoRefuses()
    {
        Assert.Contains("cloud", DropToAgent.Refusal(Row("cloud")));
        Assert.Contains("Claude app", DropToAgent.Refusal(Row("claude-desktop")));
        Assert.Contains("Antigravity", DropToAgent.Refusal(Row("antigravity-app")));
        Assert.Contains("demo", DropToAgent.Refusal(Row(id: Collisions.DemoSessionId)));
        Assert.Contains("no terminal", DropToAgent.Refusal(Row(pid: 0)));
        Assert.Null(DropToAgent.Refusal(Row()));
    }

    /// No Windows host can verify its front tab, so every drop today is clipboard + focus.
    [Fact]
    public void AnUnverifiedTabGetsTheClipboardNeverAPaste()
    {
        Assert.Equal(new DropToAgent.Plan.Copy("C:\\a.txt ", "Windows Terminal"),
                     DropToAgent.Decide(Row(), new[] { "C:\\a.txt" }, canTargetTab: false, "Windows Terminal"));
        Assert.Equal(new DropToAgent.Plan.Paste("C:\\a.txt ", "X"), DropToAgent.Decide(Row(), new[] { "C:\\a.txt" }, true, "X"));
        Assert.IsType<DropToAgent.Plan.Refuse>(DropToAgent.Decide(Row("cloud"), new[] { "C:\\a.txt" }, true, "X"));
        Assert.Equal(new DropToAgent.Plan.Refuse("nothing to hand over"), DropToAgent.Decide(Row(), new[] { "C:\\a\n" }, true, "X"));
    }

    [Fact]
    public void TheRowSaysWhatHappened()
    {
        Assert.Equal("Copied — press Ctrl+V in Windows Terminal", DropToAgent.Say(new DropToAgent.Outcome.Copied("Windows Terminal")));
        Assert.StartsWith("Handed over", DropToAgent.Say(new DropToAgent.Outcome.Pasted()));
    }

    [Fact]
    public void ADroppedImageGetsAPlainNameAndOldOnesArePruned()
    {
        Assert.Equal("Dropped 2026-12-08 at 14.03.22.png", DropToAgent.DroppedName(new DateTime(2026, 12, 8, 14, 3, 22)));
        using var dir = new TempDir("agentbar-drops");
        var old = dir.File("old.png", "x");
        var fresh = dir.File("fresh.png", "x");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-8));
        DropToAgent.Prune(dir.Path);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(fresh));
    }
}

public class ScreenshotShelfTests
{
    private static readonly DateTime Now = new(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void TheNewestImageWithinThreeMinutesIsOffered()
    {
        var files = new[]
        {
            new ScreenshotShelf.File("C:\\s\\old.png", Now.AddMinutes(-4)),
            new ScreenshotShelf.File("C:\\s\\a.png", Now.AddMinutes(-2)),
            new ScreenshotShelf.File("C:\\s\\b.PNG", Now.AddMinutes(-1)),
            new ScreenshotShelf.File("C:\\s\\newer.txt", Now),
            new ScreenshotShelf.File("C:\\s\\future.png", Now.AddMinutes(10)),
        };
        Assert.Equal("C:\\s\\b.PNG", ScreenshotShelf.Latest(files, Now));
        Assert.Null(ScreenshotShelf.Latest(files.Take(1), Now));
    }

    /// Off means the folder is not even looked at.
    [Fact]
    public void OffMeansTheFolderIsNotRead()
    {
        var cache = new ScreenshotShelf.Cache();
        Assert.Null(cache.Current(enabled: false, "C:\\does-not-matter", DateTime.UtcNow));
        Assert.False(ExtrasPrefsReadsShelfOn());
        static bool ExtrasPrefsReadsShelfOn() => ExtrasPrefs.Read(new AgentBar.Core.Games.MemoryPrefs()).ScreenshotShelf;
    }

    [Fact]
    public void TheCacheFindsAFreshShotOnDisk()
    {
        using var dir = new TempDir("agentbar-shots");
        var shot = dir.File("Screenshot 2026-12-08 120000.png", "png");
        var cache = new ScreenshotShelf.Cache();
        Assert.Equal(shot, cache.Current(true, dir.Path, DateTime.UtcNow));
        Assert.Equal(shot, cache.Current(true, dir.Path, DateTime.UtcNow));
        File.SetLastWriteTimeUtc(shot, DateTime.UtcNow.AddMinutes(-10));
        Assert.Null(new ScreenshotShelf.Cache().Current(true, dir.Path, DateTime.UtcNow));
    }
}

public class LookingAtTests
{
    private static Session Row(string id, int pid = 1, SessionState state = SessionState.Thinking) =>
        S.Make(id, state) with { Pid = pid };

    [Fact]
    public void OnlyAPlainWindowInFrontWhileAtTheKeyboard()
    {
        var a = Row("a");
        var b = Row("b", 2);
        LookingAt.Window? Of(Session s) => s.Id == "a" ? new LookingAt.Window(10, false) : new LookingAt.Window(20, true);
        Assert.Equal(new[] { "a" }, LookingAt.Ids(new[] { a, b }, true, 5, 10, Of));
        // A tabbed host is unknown, and unknown is "not looking".
        Assert.Empty(LookingAt.Ids(new[] { a, b }, true, 5, 20, Of));
        // Away from the keyboard, or switched off: nobody is looking.
        Assert.Empty(LookingAt.Ids(new[] { a }, true, 31, 10, Of));
        Assert.Empty(LookingAt.Ids(new[] { a }, false, 5, 10, Of));
    }

    [Fact]
    public void TwoSessionsInOneWindowAreAGuess()
    {
        var a = Row("a");
        var b = Row("b", 2);
        Assert.Empty(LookingAt.Ids(new[] { a, b }, true, 0, 10, _ => new LookingAt.Window(10, false)));
        // An idle row is not a candidate, so the other one is known.
        var idle = Row("b", 2, SessionState.Idle);
        Assert.Equal(new[] { "a" }, LookingAt.Ids(new[] { a, idle }, true, 0, 10, _ => new LookingAt.Window(10, false)));
    }
}
