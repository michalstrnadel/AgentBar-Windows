using System.Globalization;
using AgentBar.Core.Recap;
using Xunit;
using Item = AgentBar.Core.Recap.LiveFeed.Item;
using Phase = AgentBar.Core.Recap.SessionTimeline.Phase;

namespace AgentBar.Core.Tests.Recap;

/// What was it doing then: a point on the hour strip, answered from the transcript.
public class TimelinePeekTests
{
    private const double Base = 1_790_000_000; // 2026-09-21T14:13:20Z (the Swift test's comment says 13:33:20Z; it is not)

    private static string Iso(double t) =>
        DateTimeOffset.FromUnixTimeMilliseconds((long)(t * 1000)).UtcDateTime
            .ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private static string Read(double t, string file) =>
        ("{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"tool_use\",\"name\":\"Read\",\"input\":{\"file_path\":\"/x/" + (file) + "\"}}]},\"timestamp\":\"" + (Iso(t)) + "\"}");

    private static DateTimeOffset At(double t) => DateTimeOffset.FromUnixTimeMilliseconds((long)(t * 1000));

    [Fact]
    public void XMapsAcrossTheHourAndClampsAtTheEdges()
    {
        var now = Base;
        Assert.Equal(now - 3600, TimelinePeek.Time(0, 300, now));
        Assert.Equal(now, TimelinePeek.Time(300, 300, now));
        Assert.Equal(now - 1800, TimelinePeek.Time(150, 300, now));
        Assert.Equal(now - 3600, TimelinePeek.Time(-20, 300, now));
        Assert.Equal(now, TimelinePeek.Time(999, 300, now));
        Assert.Equal(now, TimelinePeek.Time(10, 0, now));
        Assert.Equal(now, TimelinePeek.Time(double.NaN, 300, now));
    }

    [Fact]
    public void OnlyStepsWithinTheWindowCount()
    {
        var lines = new[] { Read(Base - 61, "Early.swift"), Read(Base - 59, "Near.swift"),
                            Read(Base + 60, "Edge.swift"), Read(Base + 90, "Late.swift") };
        var got = TimelinePeek.Items(lines, At(Base));
        Assert.Equal(new Item[] { new Item.Tool("Read", "Near.swift"), new Item.Tool("Read", "Edge.swift") }, got);
    }

    [Fact]
    public void BadTimestampsAreSkippedNotGuessed()
    {
        var lines = new[]
        {
            """{"type":"assistant","message":{"content":[{"type":"tool_use","name":"Read","input":{"file_path":"/x/NoStamp.swift"}}]}}""",
            """{"type":"assistant","message":{"content":[{"type":"tool_use","name":"Read","input":{"file_path":"/x/Junk.swift"}}]},"timestamp":"yesterday"}""",
            // A tool input's own `timestamp` is not the line's.
            ("{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"tool_use\",\"name\":\"Bash\",\"input\":{\"command\":\"date\",\"timestamp\":\"" + (Iso(Base)) + "\"}}]},\"timestamp\":\"" + (Iso(Base - 600)) + "\"}"),
            ("{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"Looks right.\"}]},\"timestamp\":\"" + (Iso(Base + 5)) + "\"}"),
            """{"type":"assistant","message":""",
        };
        Assert.Equal(new Item[] { new Item.Said("Looks right.") }, TimelinePeek.Items(lines, At(Base)));
    }

    [Fact]
    public void AtMostThreeTheClosestInTheOrderTheyHappened()
    {
        var lines = new[] { Read(Base - 50, "A.swift"), Read(Base - 10, "B.swift"), Read(Base - 2, "C.swift"),
                            Read(Base + 4, "D.swift"), Read(Base + 40, "E.swift") };
        Assert.Equal(new Item[] { new Item.Tool("Read", "B.swift"), new Item.Tool("Read", "C.swift"), new Item.Tool("Read", "D.swift") },
            TimelinePeek.Items(lines, At(Base)));
    }

    [Fact]
    public void UserLinesAndSubagentsAreLeftOut()
    {
        var lines = new[]
        {
            ("{\"type\":\"user\",\"message\":{\"content\":\"hi\"},\"timestamp\":\"" + (Iso(Base)) + "\"}"),
            ("{\"type\":\"assistant\",\"isSidechain\":true,\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"sub\"}]},\"timestamp\":\"" + (Iso(Base)) + "\"}"),
            Read(Base, "Main.swift"),
        };
        Assert.Equal(new Item[] { new Item.Tool("Read", "Main.swift") }, TimelinePeek.Items(lines, At(Base)));
    }

    [Fact]
    public void SinceSkipsEarlierLines()
    {
        var lines = new[] { Read(Base - 100, "Old.swift"), Read(Base, "New.swift") };
        Assert.Equal(new[] { Base }, TimelinePeek.Entries(lines, since: Base - 10).Select(e => e.At));
    }

    [Fact]
    public void PhaseAtAMomentAndItsWord()
    {
        var segs = new List<SessionTimeline.Segment> { new(Phase.Working, 0, 100), new(Phase.Waiting, 100, 160) };
        Assert.Equal(Phase.Working, TimelinePeek.PhaseAt(50, segs));
        Assert.Equal(Phase.Waiting, TimelinePeek.PhaseAt(100, segs));
        Assert.Null(TimelinePeek.PhaseAt(500, segs));
        Assert.Equal("not seen", TimelinePeek.Word(null));
        Assert.Equal("worked", TimelinePeek.Word(Phase.Working));
    }

    [Fact]
    public void TheHeadingIsTheShortTimeAndTheWord()
    {
        var h = TimelinePeek.Heading(Base, Phase.Working, TimeZoneInfo.Utc, CultureInfo.GetCultureInfo("en-GB"));
        Assert.Equal("14:13 · worked", h);
        Assert.Equal(10 + 4 * 15, TimelinePeek.CardHeight(3));
    }

    [Fact]
    public async Task ALoadReadsTheTranscriptAndRemembersIt()
    {
        using var dir = new TempDir("peek");
        var cwd = "/work/peek-" + Guid.NewGuid().ToString("N")[..8];
        var projects = Path.Combine(dir.Path, ".claude", "projects", AgentBar.Core.Sessions.WeightReader.Slugify(cwd));
        Directory.CreateDirectory(projects);
        var id = "peek-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(Path.Combine(projects, id + ".jsonl"), Read(Base, "Main.swift") + "\n");
        var s = T.Row(new { agent = "claude", state = "tool", cwd, ts = Base }, id);
        var got = await TimelinePeek.LoadAsync(s, dir.Path, now: Base);
        Assert.NotNull(got);
        Assert.Single(got!);
        Assert.Equal(got, TimelinePeek.CachedFor(s));
        Assert.Null(await TimelinePeek.LoadAsync(T.Row(new { agent = "codex", state = "tool" }, "c"), dir.Path));
    }
}
