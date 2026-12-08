using AgentBar.Core.Settings;
using static AgentBar.Core.Settings.MarkdownLite;

namespace AgentBar.Core.Tests.Settings;

/// The markup the notes and the plan cards use, and the links a click may follow.
public class MarkdownLiteTests
{
    private const string Repo = "https://github.com/michalstrnadel/AgentBar-Windows/blob/main/";

    [Fact]
    public void LinesAreSortedIntoTheirKinds()
    {
        var lines = Lines("# Plan\n\n- step `one`\n```\ncode **not bold**\n```\nplain");
        Assert.Equal(new[] { LineKind.Heading, LineKind.Blank, LineKind.Bullet, LineKind.Code, LineKind.Text },
            lines.Select(l => l.Kind));
        Assert.Equal(1, lines[0].Level);
        Assert.Equal(new[] { new Span("step "), new Span("one", Style.Code) }, lines[2].Spans);
        Assert.Equal("code **not bold**", lines[3].Spans[0].Text);
        Assert.Null(HeadingLevel("####### seven"));
        Assert.Null(HeadingLevel("#"));
    }

    /// An unpaired backtick or star is text, not the start of a run that eats the line.
    [Fact]
    public void UnpairedMarksStayText()
    {
        Assert.Equal(new[] { new Span("a ` b") }, Inline("a ` b"));
        Assert.Equal(new[] { new Span("2 ** 3") }, Inline("2 ** 3"));
        Assert.Equal(new[] { new Span("a "), new Span("b", Style.Bold), new Span(" c") }, Inline("a **b** c"));
    }

    [Fact]
    public void RichTextKeepsItsMarkupOutOfTheWords()
    {
        var s = Rich("**Release notes** — with `code`, a [link](https://example.com) and *this*.", Repo);
        Assert.Equal("Release notes — with code, a link and this.", string.Concat(s.Select(x => x.Text)));
        Assert.Equal(Style.Bold, s.First(x => x.Text == "Release notes").Style);
        Assert.Equal(Style.Code, s.First(x => x.Text == "code").Style);
        Assert.Equal("https://example.com/", s.First(x => x.Text == "link").Link);
        Assert.Equal(Style.Italic, s.First(x => x.Text == "this").Style);
        // An underscore inside a word is a word.
        Assert.Equal("snake_case_name", string.Concat(Rich("snake_case_name", Repo).Select(x => x.Text)));
    }

    /// A repository path links to the file on GitHub; a scheme that would run something
    /// on click links nowhere.
    [Fact]
    public void OnlyWebLinksAreClickable()
    {
        Assert.Equal(Repo + "docs/protocol.md", Rich("[docs](docs/protocol.md)", Repo)[0].Link);
        foreach (var bad in new[] { "[x](file:///etc/passwd)", "[x](agentbar://settings)", "[x](/etc/hosts)",
                                    "[x](C:\\Windows\\notepad.exe)", "[x](javascript:alert(1))" })
            Assert.Null(Rich(bad, Repo)[0].Link);
    }
}
