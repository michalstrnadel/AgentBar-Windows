using System.Text.RegularExpressions;
using AgentBar.Core.Mascot;

namespace AgentBar.Core.Tests.Mascot;

/// Clawd's scenes: which one a session earns, that each plays whole, and that
/// the art itself is drawable.
public class ClawdSceneTests
{
    private static ClawdSceneInput Session(MascotState state, string label, string[]? activity = null,
                                           double ts = 1_000, bool sweating = false)
        => new(state, label, activity ?? Array.Empty<string>(), ts, sweating);

    [Fact]
    public void AToolShowsWhatItDoes()
    {
        var cases = new (string, ClawdScene)[]
        {
            ("Reading", ClawdScene.Read), ("Searching", ClawdScene.Search), ("Editing", ClawdScene.Type),
            ("Writing", ClawdScene.Type), ("Running command", ClawdScene.Hammer), ("Searching web", ClawdScene.Web),
            ("Browsing web", ClawdScene.Web), ("Delegating", ClawdScene.Delegate), ("Running tests", ClawdScene.Test),
        };
        foreach (var (label, scene) in cases)
            Assert.Equal(scene, ClawdScenes.Scene(Session(MascotState.Tool, label), 1_000));
        // A tool AgentBar has no picture for walks rather than pretending.
        Assert.Equal(ClawdScene.Walk, ClawdScenes.Scene(Session(MascotState.Tool, "Using tool"), 1_000));
    }

    [Fact]
    public void AStalledWalkGivesWayToThinkingButAToolKeepsItsPicture()
    {
        Assert.Equal(ClawdScene.Think, ClawdScenes.Scene(Session(MascotState.Tool, "Using tool"), 1_000, stalled: true));
        Assert.Equal(ClawdScene.Hammer, ClawdScenes.Scene(Session(MascotState.Tool, "Running command"), 1_000, stalled: true));
    }

    [Fact]
    public void ThinkingHoldsTheLastToolForAWhile()
    {
        var after = Session(MascotState.Thinking, "Thinking…", new[] { "Reading", "Running command" });
        Assert.Equal(ClawdScene.Hammer, ClawdScenes.Scene(after, 1_000 + 2));
        Assert.Equal(ClawdScene.Think, ClawdScenes.Scene(after, 1_000 + ClawdScenes.Lingering));
        // A turn that has not touched a tool yet is thinking from the start.
        var fresh = Session(MascotState.Thinking, "Thinking…");
        Assert.Equal(ClawdScene.Think, ClawdScenes.Scene(fresh, 1_000));
    }

    [Fact]
    public void CompactingWinsOverEverything()
    {
        var s = Session(MascotState.Thinking, ClawdScenes.CompactingLabel, new[] { "Editing" }, sweating: true);
        Assert.Equal(ClawdScene.Compact, ClawdScenes.Scene(s, 1_000));
    }

    [Fact]
    public void ThreeFailuresInARowSweatWhileWorkingOnly()
    {
        Assert.Equal(ClawdScene.Sweat, ClawdScenes.Scene(Session(MascotState.Tool, "Reading", sweating: true), 1_000));
        Assert.Equal(ClawdScene.Walk, ClawdScenes.Scene(Session(MascotState.Done, "", sweating: true), 1_000));
    }

    /// update.js names the tools; a word added there without a scene here would
    /// quietly fall back to the walk.
    [Fact]
    public void EveryToolTheHookNamesHasAScene()
    {
        var hook = File.ReadAllText(Path.Combine(AgentBar.Core.Tests.Games.ArtFiles.RepoRoot, "scripts", "hooks", "claude", "update.js"));
        var start = hook.IndexOf("const TOOL_LABELS = {", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var body = hook[(start + "const TOOL_LABELS = {".Length)..];
        body = body[..body.IndexOf("};", StringComparison.Ordinal)];
        var labels = Regex.Matches(body, @":\s*""([^""]+)""").Select(m => m.Groups[1].Value).ToHashSet();
        Assert.True(labels.Count > 5);
        foreach (var label in labels)
            Assert.True(ClawdScenes.SceneForTool(label) is not null, $"no scene for {label}");
    }

    [Fact]
    public void EveryPoseIsDrawable()
    {
        // The 1.64 poses are drawn, not borrowed.
        Assert.All(new[] { ClawdScene.Test, ClawdScene.Sweat, ClawdScene.Sad }, s => Assert.NotNull(s.Reel()));
        Assert.Null(ClawdScene.Walk.Reel());
        foreach (var scene in ClawdScenes.All)
        {
            var reel = scene.Reel();
            if (reel is null) continue;
            Assert.NotEmpty(reel.Rhythm);
            Assert.All(reel.Rhythm, i => Assert.InRange(i, 0, reel.Poses.Count - 1));
            // Every pose is played at least once.
            Assert.Equal(Enumerable.Range(0, reel.Poses.Count).ToHashSet(), reel.Rhythm.ToHashSet());
            foreach (var pose in reel.Poses)
            {
                var lines = pose.Split('\n');
                Assert.True(lines.Length == ClawdSceneArt.Rows, $"{scene}");
                Assert.True(lines.All(l => l.Length == ClawdSceneArt.Columns), $"{scene}");
                Assert.True(pose.All(c => c == '\n' || c == '.' || ClawdSceneArt.Palette.ContainsKey(c)), $"{scene}");
                var img = ClawdSceneArt.Image(pose);
                Assert.Equal((ClawdSceneArt.Columns, ClawdSceneArt.Rows), (img.Width, img.Height));
            }
        }
    }

    [Fact]
    public void HeFallsAsleepOnlyAfterALongQuiet()
    {
        Assert.False(ClawdScenes.Asleep(1_000, 1_000 + ClawdScenes.SleepsAfter - 1));
        Assert.True(ClawdScenes.Asleep(1_000, 1_000 + ClawdScenes.SleepsAfter));
    }

    /// Waiting and sleeping come from the state, never from a tool's label.
    [Fact]
    public void NoToolPutsHimToSleepOrRaisesHisHand()
    {
        foreach (var state in new[] { MascotState.Tool, MascotState.Thinking })
        foreach (var label in new[] { "Reading", "Using tool", "Thinking…", "" })
        {
            var scene = ClawdScenes.Scene(Session(state, label), 1_000);
            Assert.DoesNotContain(scene, new[] { ClawdScene.Approve, ClawdScene.Ask, ClawdScene.Sleep });
        }
    }

    /// The raised hand keeps its sign in colour in System mode; nothing else does.
    [Fact]
    public void OnlyTheSignsKeepTheirColour()
    {
        Assert.Equal(new HashSet<char> { 'y' }, ClawdScene.Approve.KeepsColour());
        Assert.Equal(new HashSet<char> { 'v' }, ClawdScene.Ask.KeepsColour());
        Assert.Empty(ClawdScene.Think.KeepsColour());
        // Drawn with only the kept marks, the "!" is there and the body is not.
        var pose = ClawdScene.Approve.Reel()!.Poses[0];
        var only = ClawdSceneArt.Image(pose, new HashSet<char> { 'y' });
        Assert.Contains(only.Argb, p => p == (0xff000000 | ClawdSceneArt.Palette['y']));
        Assert.DoesNotContain(only.Argb, p => p == (0xff000000 | ClawdSceneArt.Palette['o']));
    }

    [Fact]
    public void PosesFollowTheRhythmAndHoldStillWhenMotionIsReduced()
    {
        var reel = ClawdScene.Think.Reel()!;
        for (var f = 0; f < reel.Rhythm.Count * 2; f++)
            Assert.Equal(reel.Rhythm[f % reel.Rhythm.Count], ClawdScene.Think.PoseAt(f));
        Assert.Equal(0, ClawdScene.Think.PoseAt(17, reduceMotion: true));
        Assert.Null(ClawdScene.Walk.PoseAt(3));
        Assert.Equal("think", ClawdScene.Think.ArtKey());
    }

    [Fact]
    public void AReelCutsOnlyAtTheEndOfItsLoop()
    {
        var a = Enumerable.Range(0, 3).Select(_ => new object()).ToArray();
        var b = Enumerable.Range(0, 2).Select(_ => new object()).ToArray();
        var wanted = a;
        var reel = new MascotReel<object>("k", a, () => wanted);
        Assert.Same(a[0], reel.Current);
        wanted = b;                                 // the session moved on mid-loop…
        Assert.Same(a[1], reel.Advance());          // …and the loop on screen finishes
        Assert.Same(a[2], reel.Advance());
        Assert.Same(b[0], reel.Advance());          // before the cut
        Assert.Same(b[1], reel.Advance());
        // A plain loop just goes round.
        var plain = new MascotReel<object>("p", a);
        plain.Advance(); plain.Advance();
        Assert.Same(a[0], plain.Advance());
    }

    [Fact]
    public void AnEmptyReelPlaysNothingAndAnEmptyNextKeepsTheLoop()
    {
        var empty = new MascotReel<object>("e", Array.Empty<object>());
        Assert.Null(empty.Current);
        Assert.Null(empty.Advance());
        var a = new[] { new object(), new object() };
        var reel = new MascotReel<object>("k", a, () => Array.Empty<object>());
        reel.Advance();
        Assert.Same(a[0], reel.Advance());
    }
}
