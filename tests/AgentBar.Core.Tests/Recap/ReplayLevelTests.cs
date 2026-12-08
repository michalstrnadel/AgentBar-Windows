using AgentBar.Core.Mascot;
using AgentBar.Core.Recap;
using Xunit;
using Kind = AgentBar.Core.Recap.ReplayLevel.Kind;
using Phase = AgentBar.Core.Recap.SessionTimeline.Phase;
using Segment = AgentBar.Core.Recap.SessionTimeline.Segment;

namespace AgentBar.Core.Tests.Recap;

/// A turn as a level: each tool is its scene, errors are pits, waits are gates,
/// long gaps are a longer walk rather than a longer clip, and nothing the agent
/// said goes in unless names may be shown.
public sealed class ReplayLevelTests
{
    private const double T0 = 1_790_000_000;

    private static TimelinePeek.Entry Tool(double dt, string name, string arg = "x") =>
        new(T0 + dt, new LiveFeed.Item.Tool(name, arg));

    private static List<Kind.Station> Stations(ReplayLevel.Level l) => l.Beats.Select(b => b.Kind).OfType<Kind.Station>().ToList();

    [Fact]
    public void EachToolIsItsScene()
    {
        var l = ReplayLevel.Make(new[] { Tool(0, "Read"), Tool(5, "Bash"), Tool(10, "Edit"), Tool(15, "Grep"),
                                         Tool(20, "WebFetch"), Tool(25, "Agent"), Tool(30, "linear_create") },
                                 includeSaid: false);
        Assert.Equal(new[] { ClawdScene.Read, ClawdScene.Hammer, ClawdScene.Type, ClawdScene.Search, ClawdScene.Web,
                             ClawdScene.Delegate, ClawdScene.Walk }, Stations(l).Select(s => s.Scene));
        Assert.Equal(new[] { "Read", "Run", "Edit", "Search", "Web", "Agent", "Tool" }, Stations(l).Select(s => s.Word));
        Assert.IsType<Kind.Flag>(l.Beats[^1].Kind);
        Assert.Equal(7, l.Steps);
    }

    [Fact]
    public void AnUnknownToolSaysItsNameOnlyWhenNamesMayShow()
    {
        var named = ReplayLevel.Make(new[] { Tool(0, "linear_create") }, includeSaid: true);
        Assert.Equal("linear_create", Stations(named)[0].Word);
        Assert.Equal("Write", ReplayLevel.Word("Write", false));
        Assert.Equal("mcp__a_very_lo", ReplayLevel.Word("mcp__a_very_long_server_tool", true));
    }

    [Fact]
    public void TheSameToolInARowIsOneStationWithACount()
    {
        var l = ReplayLevel.Make(new[] { Tool(0, "Read"), Tool(1, "Read"), Tool(2, "Read"), Tool(3, "Edit") }, includeSaid: false);
        Assert.Equal(new[] { 3, 1 }, Stations(l).Select(s => s.Count));
        Assert.Equal(4, l.Steps);
    }

    [Fact]
    public void AnErrorIsAPitAfterTheStepThatFailed()
    {
        var l = ReplayLevel.Make(new[] { Tool(0, "Bash", "dotnet test"), Tool(30, "Edit") },
                                 new[] { new ReplayLevel.Failure(T0 + 10, Tests: true) }, includeSaid: false);
        var kinds = l.Beats.Select(b => b.Kind).ToList();
        Assert.Equal(4, kinds.Count);
        Assert.Equal(new Kind.Pit(true), kinds[1]);
        Assert.Equal(1, l.Errors);
        // Clawd clears it: he leaves from past its far side.
        var pit = l.Beats[1];
        Assert.True(pit.X1 >= pit.X0 + 13 + ReplayLevel.PitWidth);
        Assert.IsType<ReplayLevel.Pose.Hop>(ReplayLevel.Clawd((pit.Arrive + pit.Leave) / 2, l).Pose);
        // An error between two Reads keeps them apart.
        var split = ReplayLevel.Make(new[] { Tool(0, "Read"), Tool(5, "Read") },
                                     new[] { new ReplayLevel.Failure(T0 + 2) }, includeSaid: false);
        Assert.Equal(new[] { 1, 1 }, Stations(split).Select(s => s.Count));
    }

    [Fact]
    public void AWaitOnYouIsAGateThatOpens()
    {
        var segments = new[]
        {
            new Segment(Phase.Working, T0, T0 + 20),
            new Segment(Phase.Waiting, T0 + 20, T0 + 140),
            new Segment(Phase.Working, T0 + 140, T0 + 200),
        };
        var l = ReplayLevel.Make(new[] { Tool(0, "Bash"), Tool(150, "Bash", "y") }, segments: segments, includeSaid: false);
        var gates = l.Beats.Where(b => b.Kind is Kind.Gate).ToList();
        Assert.Single(gates);
        Assert.Equal(new Kind.Gate(120), gates[0].Kind);
        Assert.Equal(120, l.Waited);
        // The time spent at the gate is the gate's: the walk after it is short.
        var after = l.Beats[l.Beats.ToList().FindIndex(b => b.Kind == new Kind.Gate(120)) + 1];
        Assert.Equal(10, after.GapBefore);
        var g = gates[0];
        var first = Assert.IsType<ReplayLevel.Pose.Waiting>(ReplayLevel.Clawd(g.Arrive + 0.01, l).Pose);
        Assert.Equal(0, first.Open);
        var later = Assert.IsType<ReplayLevel.Pose.Waiting>(ReplayLevel.Clawd(g.Leave - 0.01, l).Pose);
        Assert.True(later.Open > 0.9);
        // A wait in another hour is not this turn's.
        var elsewhere = ReplayLevel.Make(new[] { Tool(0, "Bash") },
                                         segments: new[] { new Segment(Phase.Waiting, T0 - 3_600, T0 - 3_500) },
                                         includeSaid: false);
        Assert.DoesNotContain(elsewhere.Beats, b => b.Kind is Kind.Gate);
    }

    [Fact]
    public void LongGapsAreCompressedIntoTheClip()
    {
        // Two hours with an hour of nothing in the middle.
        var l = ReplayLevel.Make(new[] { Tool(0, "Read"), Tool(10, "Edit"), Tool(3_610, "Bash"), Tool(7_200, "Grep") },
                                 includeSaid: false);
        Assert.InRange(l.Duration, ReplayLevel.MinSeconds, ReplayLevel.MaxSeconds);
        Assert.Equal(7_200, l.RealSeconds);
        Assert.Equal(3_600, l.Beats[2].GapBefore);
        // A longer gap is a longer walk, but never more than twice the room.
        Assert.True(ReplayLevel.WalkDistance(3_600) > ReplayLevel.WalkDistance(10));
        Assert.True(ReplayLevel.WalkDistance(1e9) <= 2 * ReplayLevel.Spacing);
        // Beats stay in order on both clocks.
        foreach (var (a, b) in l.Beats.Zip(l.Beats.Skip(1)))
            Assert.True(a.Leave <= b.Arrive && a.X1 <= b.X0);
    }

    [Fact]
    public void AShortTurnStillLastsTheShortestClip()
    {
        var l = ReplayLevel.Make(new[] { Tool(0, "Read") }, includeSaid: false);
        Assert.Equal(ReplayLevel.MinSeconds, l.Duration);
        var empty = ReplayLevel.Make(Array.Empty<TimelinePeek.Entry>(), includeSaid: false);
        Assert.Equal(ReplayLevel.MinSeconds, empty.Duration);
        Assert.IsType<Kind.Flag>(Assert.Single(empty.Beats).Kind);
    }

    [Fact]
    public void AHugeTurnKeepsItsEndAndCountsWhatCameBefore()
    {
        var names = new[] { "Read", "Edit", "Bash", "Grep" };
        var entries = Enumerable.Range(0, 200).Select(i => Tool(i * 7.0, names[i % names.Length])).ToList();
        var l = ReplayLevel.Make(entries, includeSaid: false);
        Assert.True(l.Duration <= ReplayLevel.MaxSeconds);
        Assert.True(l.Earlier > 0);
        Assert.Equal(200, l.Earlier + Stations(l).Sum(s => s.Count));
        Assert.Equal(200, l.Steps);
        // The newest step is the last station.
        Assert.Equal(ClawdScene.Search, Stations(l)[^1].Scene);
    }

    [Fact]
    public void NothingSaidGoesInWhenItMayBeShared()
    {
        const string words = "Found it: the prompt fires before the timer is cleared, so the hook waits.";
        var entries = new[] { Tool(0, "Read"), new TimelinePeek.Entry(T0 + 5, new LiveFeed.Item.Said(words)), Tool(10, "Edit") };
        var safe = ReplayLevel.Make(entries, includeSaid: false);
        Assert.Empty(safe.Bubbles);
        var named = ReplayLevel.Make(entries, includeSaid: true);
        var bubble = Assert.Single(named.Bubbles);
        Assert.True(bubble.Text.Length <= ReplayLevel.SaidLength);
        Assert.StartsWith("Found it", bubble.Text);
        // Said lines do not change the level itself.
        Assert.Equal(safe.Beats, named.Beats);
    }

    [Fact]
    public void ClawdWalksForwardAndEndsAtTheFlag()
    {
        var l = ReplayLevel.Make(new[] { Tool(0, "Read"), Tool(60, "Bash") },
                                 new[] { new ReplayLevel.Failure(T0 + 61) }, includeSaid: false);
        var last = -1.0;
        for (var i = 0; i <= 150; i++)
        {
            var x = ReplayLevel.Clawd(l.Duration * i / 150, l).X;
            Assert.True(x >= last);
            last = x;
        }
        Assert.IsType<ReplayLevel.Pose.Done>(ReplayLevel.Clawd(l.Duration, l).Pose);
        Assert.IsType<ReplayLevel.Pose.Walk>(ReplayLevel.Clawd(0, l).Pose);
    }

    // MARK: - Reading a turn

    private static string Line(string type, string at, string content, string extra = "") =>
        $"{{\"type\":\"{type}\"{extra},\"message\":{{\"content\":{content}}},\"timestamp\":\"2026-10-07T10:{at}.000Z\"}}";

    private static readonly string[] Lines =
    {
        Line("user", "00:00", "\"first task\""),
        Line("assistant", "00:05", """[{"type":"tool_use","id":"a","name":"Read","input":{"file_path":"/x/Old.swift"}}]"""),
        Line("user", "01:00", "\"fix the tests\""),
        Line("assistant", "01:05", """[{"type":"text","text":"Running them."},{"type":"tool_use","id":"b","name":"Bash","input":{"command":"dotnet test"}}]"""),
        Line("user", "01:30", """[{"type":"tool_result","tool_use_id":"b","is_error":true,"content":"1 failed"}]"""),
        Line("assistant", "01:31", """[{"type":"tool_use","id":"c","name":"Read","input":{"file_path":"/x/Sub.swift"}}]""",
             extra: ",\"isSidechain\":true"),
        Line("assistant", "01:40", """[{"type":"tool_use","id":"d","name":"Edit","input":{"file_path":"/x/A.swift"}}]"""),
    };

    [Fact]
    public void TheLastTurnStartsAtThePromptAndKnowsItsErrors()
    {
        var turn = ReplayTurn.Last(Lines);
        Assert.Equal(new LiveFeed.Item[]
        {
            new LiveFeed.Item.Said("Running them."), new LiveFeed.Item.Tool("Bash", "dotnet test"),
            new LiveFeed.Item.Tool("Edit", "A.swift"),
        }, turn.Entries.Select(e => e.Item));
        var failure = Assert.Single(turn.Failures);
        Assert.True(failure.Tests);
        Assert.NotNull(turn.Prompted);
        // By a moment in the first turn, the first turn is the one.
        var earlier = ReplayTurn.Last(Lines, turn.Prompted - 30);
        Assert.Equal(new LiveFeed.Item[] { new LiveFeed.Item.Tool("Read", "Old.swift") }, earlier.Entries.Select(e => e.Item));
    }

    [Fact]
    public void AMetaPromptOrAnUnreadableLineStartsNoTurn()
    {
        var lines = Lines.Append(Line("user", "01:50", "\"<command-name>x</command-name>\"", extra: ",\"isMeta\":true"))
            .Append("{\"type\":\"assistant\",\"message\":{\"content\":[]}}")
            .Append("not json \"type\":\"assistant\"");
        var turn = ReplayTurn.Last(lines);
        Assert.Equal(3, turn.Entries.Count);
        Assert.True(new ReplayTurn().IsEmpty);
    }

    [Fact]
    public async Task ALoadReadsOnlyClaudeCodesTranscript()
    {
        using var dir = new TempDir("replay");
        var cwd = "/work/replay-" + Guid.NewGuid().ToString("N")[..8];
        var projects = Path.Combine(dir.Path, ".claude", "projects", AgentBar.Core.Sessions.WeightReader.Slugify(cwd));
        Directory.CreateDirectory(projects);
        var id = "replay-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(Path.Combine(projects, id + ".jsonl"), string.Join("\n", Lines) + "\n");
        var turn = await ReplayTurn.LoadAsync(new ReplayTurn.Subject(id, cwd, "p"), dir.Path);
        Assert.Equal(3, turn.Entries.Count);
        var codex = await ReplayTurn.LoadAsync(new ReplayTurn.Subject(id, cwd, "p", AgentId: "codex"), dir.Path);
        Assert.True(codex.IsEmpty);
        var missing = await ReplayTurn.LoadAsync(new ReplayTurn.Subject("nope", cwd, "p"), dir.Path);
        Assert.True(missing.IsEmpty);
    }
}
