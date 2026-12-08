using AgentBar.Core.Blast;
using K = AgentBar.Core.Blast.LineDiff.Kind;

namespace AgentBar.Core.Tests.Blast;

/// The diff on an approval card. The case that matters most is the one the old
/// mini-diff got wrong every single time: a change in the **middle** of a file.
/// (The unified printer the installer uses is not part of this port's LineDiff.)
public class LineDiffTests
{
    private static List<K> Kinds(IEnumerable<LineDiff.Row> rows) => rows.Select(r => r.Kind).ToList();
    private static List<string> Texts(IEnumerable<LineDiff.Row> rows) => rows.Select(r => r.Text).ToList();
    private static string Slice(string s, (int Start, int End) r) => s[r.Start..r.End];

    [Fact]
    public void AChangeInTheMiddleIsWhatYouSee()
    {
        var old = new[] { "import Foundation", "", "func run() {", "    let x = 1", "    return x", "}" };
        var @new = new[] { "import Foundation", "", "func run() {", "    let x = 2", "    return x", "}" };
        var rows = LineDiff.Rows(old, @new, context: 1);
        Assert.Contains("    let x = 1", Texts(rows));
        Assert.Contains("    let x = 2", Texts(rows));
        Assert.DoesNotContain("import Foundation", Texts(rows));   // context, not the change
    }

    [Fact]
    public void AnAdditionIsAnAdditionAndNotARewrite() =>
        Assert.Equal(new[] { K.Same, K.Add, K.Same }, Kinds(LineDiff.Rows(new[] { "a", "b" }, new[] { "a", "new", "b" })));

    [Fact]
    public void ADeletionIsADeletion() =>
        Assert.Equal(new[] { K.Same, K.Del, K.Same }, Kinds(LineDiff.Rows(new[] { "a", "gone", "b" }, new[] { "a", "b" })));

    [Fact]
    public void AReplacementReadsOldThenNew() =>
        Assert.Equal(new[] { K.Del, K.Add }, Kinds(LineDiff.Rows(new[] { "x = 1" }, new[] { "x = 2" })));

    [Fact]
    public void FarApartChangesAreSeparatedByAGap()
    {
        var old = Enumerable.Range(1, 20).Select(i => $"line {i}").ToArray();
        var @new = old.ToArray();
        @new[1] = "line 2 changed";
        @new[18] = "line 19 changed";
        var rows = LineDiff.Rows(old, @new, context: 1, limit: 40);
        Assert.Contains(rows, r => r.Kind == K.Gap);
        Assert.Contains("line 2 changed", Texts(rows));
        Assert.Contains("line 19 changed", Texts(rows));
        Assert.DoesNotContain("line 10", Texts(rows));
    }

    [Fact]
    public void TheCapAnnouncesItself()
    {
        var old = Enumerable.Range(1, 40).Select(i => $"line {i}").ToArray();
        var @new = Enumerable.Range(1, 40).Select(i => $"changed {i}").ToArray();
        var rows = LineDiff.Rows(old, @new, context: 1, limit: 6);
        Assert.Equal(6, rows.Count);
        Assert.Equal(K.Gap, rows[^1].Kind);
        Assert.Contains("more line", rows[^1].Text);
    }

    [Fact]
    public void IdenticalTextHasNothingToShow() =>
        Assert.Empty(LineDiff.Rows(new[] { "a", "b" }, new[] { "a", "b" }));

    [Fact]
    public void OneSidedInputIsAllAddsOrAllDeletes()
    {
        Assert.Equal(new[] { K.Add, K.Add }, Kinds(LineDiff.Rows(Array.Empty<string>(), new[] { "a", "b" })));
        Assert.Equal(new[] { K.Del, K.Del }, Kinds(LineDiff.Rows(new[] { "a", "b" }, Array.Empty<string>())));
    }

    [Fact]
    public void AOneLineEditMarksOnlyWhatMoved()
    {
        var rows = LineDiff.Rows(new[] { "let total = a + b" }, new[] { "let total = a - b" });
        var del = rows.First(r => r.Kind == K.Del);
        var add = rows.First(r => r.Kind == K.Add);
        Assert.Equal("+", Slice(del.Text, del.Emphasis!.Value));
        Assert.Equal("-", Slice(add.Text, add.Emphasis!.Value));
    }

    [Fact]
    public void AWholeLineRewriteIsNotEmphasised() => Assert.Null(LineDiff.ChangedMiddle("abc", "xyz"));

    [Fact]
    public void MultiLineReplacementsAreNotPairedUp() =>
        Assert.All(LineDiff.Rows(new[] { "one", "two" }, new[] { "three" }), r => Assert.Null(r.Emphasis));

    /// The emphasis is measured in UTF-16 units here (the macOS one counts
    /// Characters), the unit WPF text runs are cut in; it must stay in bounds on
    /// a line holding an accent or an emoji.
    [Fact]
    public void TheRangeStaysInsideALineWithAnEmoji()
    {
        var rows = LineDiff.Rows(new[] { "let řeka = \"🙂 ok\"" }, new[] { "let řeka = \"🙂 no\"" });
        var add = rows.First(r => r.Kind == K.Add);
        var range = add.Emphasis!.Value;
        Assert.True(range.End <= add.Text.Length);
        Assert.Contains("n", Slice(add.Text, range));
    }

    [Fact]
    public void AChangeBeyondTheEdgeIsSlidIntoView()
    {
        var text = new string('x', 60) + "CHANGED" + new string('y', 20);
        var (shown, moved) = LineDiff.Window(text, (60, 67), 40);
        Assert.StartsWith("…", shown);
        Assert.Equal("CHANGED", Slice(shown, moved!.Value));
        Assert.True(moved.Value.End <= 40);
    }

    [Fact]
    public void ALineThatAlreadyFitsIsLeftAlone()
    {
        var (shown, moved) = LineDiff.Window("short line", (0, 5), 40);
        Assert.Equal("short line", shown);
        Assert.Equal((0, 5), moved);
    }

    [Fact]
    public void APairCanBeSlidByOneSharedAmount()
    {
        var a = new string('x', 60) + "maxAge else { return nil }";
        var b = new string('x', 60) + "Self.maxAge else { return nil }";
        var shared = Math.Min(LineDiff.WindowStart(a, (60, 66), 40), LineDiff.WindowStart(b, (60, 71), 40));
        var slidA = LineDiff.Slide(a, (60, 66), shared);
        var slidB = LineDiff.Slide(b, (60, 71), shared);
        Assert.Equal(slidA.Text[..10], slidB.Text[..10]);
    }

    [Fact]
    public void TheSummaryCountsWhatMovedAndNotTheWindow()
    {
        var old = new[] { "a", "b", "c", "d", "e", "f", "g", "h" };
        var @new = old.ToArray();
        @new[3] = "d changed";
        var (added, removed) = LineDiff.Counts(old, @new);
        Assert.Equal(1, added);
        Assert.Equal(1, removed);
    }
}
