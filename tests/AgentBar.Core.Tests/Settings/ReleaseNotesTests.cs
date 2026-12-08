using AgentBar.Core.Games;
using AgentBar.Core.Settings;
using static AgentBar.Core.Settings.ReleaseNotes;

namespace AgentBar.Core.Tests.Settings;

/// What Settings ▸ What's New and the menu say after an update. The notes are the
/// changelog, so the changelog is held to the shape the app can read.
public class ReleaseNotesTests
{
    private const string Sample = """
        # Changelog

        Intro that is not a release.

        ## Unreleased

        - Work in progress.

        ## 1.39.0 - 2026-10-06

        A paragraph that wraps
        onto a second line.

        <p align="center"><img src="x.gif"></p>

        ### Added

        - **Release notes** in Settings — with `code`, a [link](https://example.com)
          and a continuation line.
          - A nested point
            that wraps too.
        - Another.

        ### Fixed

        * Star bullets count.

        ## 1.38.0 - 2026-10-05

        - Older.

        ## 1.37.1

        - Undated.
        """;

    private const double T0 = 1_790_000_000;

    [Fact]
    public void TheChangelogParsesIntoReleases()
    {
        var r = Parse(Sample);
        Assert.Equal(new[] { "1.39.0", "1.38.0", "1.37.1" }, r.Select(x => x.Version));
        Assert.Equal("2026-10-06", r[0].Date);
        Assert.Null(r[2].Date);
        Assert.Equal(new Block[]
        {
            new Block.Paragraph("A paragraph that wraps onto a second line."),
            new Block.Heading("Added"),
            new Block.Bullet("**Release notes** in Settings — with `code`, a [link](https://example.com) and a continuation line.", 0),
            new Block.Bullet("A nested point that wraps too.", 1),
            new Block.Bullet("Another.", 0),
            new Block.Heading("Fixed"),
            new Block.Bullet("Star bullets count.", 0),
        }, r[0].Blocks);
    }

    [Fact]
    public void CrlfAndJunkHeadingsAreHandled()
    {
        var r = Parse("## 2.0.0 - 2027-01-01\r\n\r\n- One.\r\n## Notes\r\n- Not a release.\r\n## 2.0\r\n");
        Assert.Equal(new[] { "2.0.0" }, r.Select(x => x.Version));
        Assert.Equal(new Block[] { new Block.Bullet("One.", 0) }, r[0].Blocks);
        Assert.Equal(("1.2.3", "2026-01-02"), VersionHeader("## 1.2.3 — 2026-01-02"));
        Assert.Null(VersionHeader("## 1..3"));
    }

    [Fact]
    public void BetweenIsExclusiveBelowAndInclusiveAbove()
    {
        var r = Parse(Sample);
        Assert.Equal(new[] { "1.39.0", "1.38.0" }, Between(r, "1.37.1", "1.39.0").Select(x => x.Version));
        Assert.Equal(new[] { "1.38.0", "1.37.1" }, Between(r, null, "1.38.0").Select(x => x.Version));
        Assert.Equal("1.38.0", Previous("1.39.0", r));
        Assert.Null(Previous("1.37.1", r));
    }

    /// A fresh install has read everything; an install from before the bookkeeping has
    /// read all but the newest release.
    [Fact]
    public void AFreshInstallHasNothingUnread()
    {
        var d = new MemoryPrefs();
        var r = Parse(Sample);
        NoteLaunch("1.39.0", false, r, d, T0);
        Assert.Empty(Unseen("1.39.0", r, d));
        Assert.Null(MenuOfferVersion("1.39.0", r, d, T0));
    }

    [Fact]
    public void AnUpgradeFromBeforeTrackingShowsOnlyTheNewest()
    {
        var d = new MemoryPrefs();
        var r = Parse(Sample);
        NoteLaunch("1.39.0", true, r, d, T0);
        Assert.Equal(new[] { "1.39.0" }, Unseen("1.39.0", r, d).Select(x => x.Version));
        Assert.Equal("1.39.0", MenuOfferVersion("1.39.0", r, d, T0));
    }

    /// Two updates while nobody looked: both are unread, and opening the page reads both.
    [Fact]
    public void UnreadReleasesAccumulateUntilOpened()
    {
        var d = new MemoryPrefs();
        var r = Parse(Sample);
        NoteLaunch("1.37.1", false, r, d, T0);
        NoteLaunch("1.38.0", true, r, d, T0);
        NoteLaunch("1.39.0", true, r, d, T0 + 86_400);
        Assert.Equal(new[] { "1.39.0", "1.38.0" }, Unseen("1.39.0", r, d).Select(x => x.Version));
        // The menu's two weeks run from the first unread update, not the latest.
        Assert.Equal("1.39.0", MenuOfferVersion("1.39.0", r, d, T0 + 13 * 86_400));
        Assert.Null(MenuOfferVersion("1.39.0", r, d, T0 + 15 * 86_400));
        MarkSeen("1.39.0", d);
        Assert.Empty(Unseen("1.39.0", r, d));
        Assert.Null(MenuOfferVersion("1.39.0", r, d, T0));
    }

    /// Going back to an older copy is not news, and does not forget what was read.
    [Fact]
    public void ADowngradeOffersNothing()
    {
        var d = new MemoryPrefs();
        var r = Parse(Sample);
        NoteLaunch("1.39.0", false, r, d, T0);
        NoteLaunch("1.38.0", true, r, d, T0);
        Assert.Empty(Unseen("1.38.0", r, d));
        MarkSeen("1.38.0", d);
        Assert.Equal("1.39.0", Seen(d));
    }

    [Fact]
    public void ThePageListsUnreadThenAFewBefore()
    {
        var r = Parse(Sample);
        var none = WhatsNewPage.Shown(r, "1.39.0", new HashSet<string>(), 1);
        Assert.Empty(none.Unread);
        Assert.Equal(new[] { "1.39.0", "1.38.0" }, none.Older.Select(x => x.Version));
        var some = WhatsNewPage.Shown(r, "1.38.0", new HashSet<string> { "1.38.0" }, 1);
        Assert.Equal(new[] { "1.38.0" }, some.Unread.Select(x => x.Version));
        Assert.Equal(new[] { "1.37.1" }, some.Older.Select(x => x.Version));
        Assert.Equal("New since you last looked — 2 releases", WhatsNewPage.InstalledHeader(2));
        Assert.Equal("Relaunch now", WhatsNewPage.ButtonTitle(UpdatePhase.Ready));
        Assert.False(WhatsNewPage.ButtonEnabled(UpdatePhase.Downloading));
        Assert.True(WhatsNewPage.ButtonInstalls(UpdatePhase.Available));
        Assert.False(WhatsNewPage.ButtonInstalls(UpdatePhase.Idle));
        Assert.Contains("Settings ▸ General", WhatsNewPage.StatusLine(UpdatePhase.Idle, "2.0.0", autoUpdate: false));
        Assert.Equal("Timed out.", WhatsNewPage.StatusLine(UpdatePhase.Failed, "2.0.0", true, "Timed out"));
    }

    [Fact]
    public void DatesReadAsDates()
    {
        Assert.Equal("5 October 2026", DisplayDate("2026-10-05"));
        Assert.Equal("soon", DisplayDate("soon"));
    }

    /// A changelog that is missing or unreadable is no notes, not a crash.
    [Fact]
    public void AMissingChangelogIsEmpty()
    {
        using var dir = new TempDir("agentbar-notes");
        Assert.Empty(Load(Path.Combine(dir.Path, "CHANGELOG.md")));
        Assert.Equal(3, Load(dir.File("CHANGELOG.md", Sample)).Count);
    }

    [Fact]
    public void AnExistingInstallIsRecognised()
    {
        using var dir = new TempDir("agentbar-notes");
        Assert.False(LooksLikeExistingInstall(null, dir.Path));
        Assert.True(LooksLikeExistingInstall(new[] { "presentationMode" }, dir.Path));
        dir.Sub("hooks");
        Assert.True(LooksLikeExistingInstall(Array.Empty<string>(), dir.Path));
    }

    /// The repository's own CHANGELOG — the file the build ships beside the exe — reads,
    /// and its `[Unreleased]` section is never presented as something that shipped.
    [Fact]
    public void TheShippedChangelogReadsAndHidesUnreleased()
    {
        var path = Path.Combine(AgentBar.Core.Tests.Games.ArtFiles.RepoRoot, "CHANGELOG.md");
        Assert.True(File.Exists(path));
        var text = File.ReadAllText(path);
        Assert.Contains("## [Unreleased]", text);
        Assert.All(Load(path), r => Assert.Matches(@"^\d+\.\d+\.\d+$", r.Version));
        Assert.Empty(Parse("## [Unreleased]\n\n- Work in progress.\n"));
    }
}
