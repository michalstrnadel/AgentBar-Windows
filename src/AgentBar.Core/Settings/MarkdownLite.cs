using System.Text;

namespace AgentBar.Core.Settings;

/// Just enough Markdown for a plan on the island's dark card and for the release notes:
/// headings, bullets, numbered lists, fenced and inline code, bold — and for the notes,
/// italics and links. Line-based and dependency-free: a plan is read once and approved,
/// not typeset; anything the subset doesn't know stays visible as the literal text
/// rather than vanishing.
///
/// Core parses; the WPF side (`MarkdownView`) only turns spans into runs, so what a
/// line becomes is testable without a window.
public static class MarkdownLite
{
    public enum LineKind { Heading, Bullet, Code, Text, Blank }

    [Flags]
    public enum Style { None = 0, Code = 1, Bold = 2, Italic = 4 }

    /// A run of text with one style; `Link` set when it is the text of a link that may
    /// be followed (http/https only).
    public sealed record Span(string Text, Style Style = Style.None, string? Link = null);

    /// One line of a plan. `Level` is the heading level (1–6) for a heading.
    public sealed record Line(LineKind Kind, int Level, IReadOnlyList<Span> Spans);

    /// The plan's lines, in order. Fence markers themselves are noise and dropped; blank
    /// lines are kept as `Blank`, so the gap they make survives.
    public static List<Line> Lines(string text)
    {
        var output = new List<Line>();
        var inFence = false;
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var trimmed = raw.Trim(' ', '\t');
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                inFence = !inFence;
                continue;
            }
            if (inFence)
            {
                output.Add(new Line(LineKind.Code, 0, new[] { new Span(raw, Style.Code) }));
                continue;
            }
            if (trimmed.Length == 0)
            {
                output.Add(new Line(LineKind.Blank, 0, Array.Empty<Span>()));
                continue;
            }
            if (HeadingLevel(trimmed) is { } h)
            {
                output.Add(new Line(LineKind.Heading, h.Level, new[] { new Span(h.Text, Style.Bold) }));
                continue;
            }
            if (BulletText(trimmed) is { } bullet)
            {
                output.Add(new Line(LineKind.Bullet, 0, Inline(bullet)));
                continue;
            }
            output.Add(new Line(LineKind.Text, 0, Inline(trimmed)));
        }
        return output;
    }

    public static (int Level, string Text)? HeadingLevel(string s)
    {
        if (!s.StartsWith('#')) return null;
        var level = s.TakeWhile(c => c == '#').Count();
        if (level > 6) return null;
        var text = s[level..].Trim(' ', '\t');
        return text.Length == 0 ? null : (level, text);
    }

    public static string? BulletText(string s)
    {
        foreach (var mark in new[] { "- ", "* ", "+ " })
            if (s.StartsWith(mark, StringComparison.Ordinal)) return s[mark.Length..];
        return null;
    }

    /// `code` and **bold**; the rest passes through. Backticks split the line into
    /// text/code/text/…; an odd part count means every backtick found its pair, and
    /// unpaired ones keep the line literal. The same for `**`.
    public static List<Span> Inline(string s)
    {
        var parts = s.Split('`');
        if (parts.Length < 2 || parts.Length % 2 == 0) return Bolded(s);
        var output = new List<Span>();
        for (var i = 0; i < parts.Length; i++)
        {
            if (i % 2 == 1) output.Add(new Span(parts[i], Style.Code));
            else output.AddRange(Bolded(parts[i]));
        }
        return output.Where(p => p.Text.Length > 0).ToList();
    }

    private static List<Span> Bolded(string s)
    {
        var parts = s.Split("**");
        if (parts.Length < 2 || parts.Length % 2 == 0) return new List<Span> { new(s) };
        var output = new List<Span>();
        for (var i = 0; i < parts.Length; i++)
            if (parts[i].Length > 0) output.Add(new Span(parts[i], i % 2 == 1 ? Style.Bold : Style.None));
        return output;
    }

    /// The changelog's inline Markdown: `code`, **bold**, *italic* / _italic_, and
    /// [links](url). Only the web is followed — a changelog that linked a file: or a
    /// custom scheme should not have a click run it — and a relative path is the
    /// repository's, as it reads on GitHub (`repoFiles`). Anything that does not close
    /// is shown as written.
    public static List<Span> Rich(string s, string repoFiles = "https://github.com/michalstrnadel/AgentBar-Windows/blob/main/")
    {
        var output = new List<Span>();
        var text = new StringBuilder();
        void Flush(Style style)
        {
            if (text.Length > 0) output.Add(new Span(text.ToString(), style));
            text.Clear();
        }

        var bold = false;
        var italic = false;
        Style Current() => (bold ? Style.Bold : Style.None) | (italic ? Style.Italic : Style.None);

        for (var i = 0; i < s.Length;)
        {
            var c = s[i];
            if (c == '`' && s.IndexOf('`', i + 1) is var end and > 0)
            {
                Flush(Current());
                output.Add(new Span(s[(i + 1)..end], Style.Code));
                i = end + 1;
                continue;
            }
            if (c == '*' && i + 1 < s.Length && s[i + 1] == '*' && (bold || s.IndexOf("**", i + 2, StringComparison.Ordinal) > 0))
            {
                Flush(Current());
                bold = !bold;
                i += 2;
                continue;
            }
            if ((c == '*' || c == '_') && (italic || ClosesItalic(s, i, c)) && OpensOrClosesItalic(s, i, italic))
            {
                Flush(Current());
                italic = !italic;
                i += 1;
                continue;
            }
            if (c == '[' && LinkAt(s, i) is { } link)
            {
                Flush(Current());
                output.Add(new Span(link.Text, Current(), Followable(link.Url, repoFiles)));
                i = link.End;
                continue;
            }
            text.Append(c);
            i++;
        }
        Flush(Current());
        return output;
    }

    private static bool ClosesItalic(string s, int i, char mark)
    {
        var close = s.IndexOf(mark, i + 1);
        return close > i + 1 && !char.IsWhiteSpace(s[i + 1]);
    }

    /// An underscore inside a word (`snake_case`) is a letter, not emphasis.
    private static bool OpensOrClosesItalic(string s, int i, bool closing)
    {
        if (s[i] != '_') return true;
        var before = i > 0 && char.IsLetterOrDigit(s[i - 1]);
        var after = i + 1 < s.Length && char.IsLetterOrDigit(s[i + 1]);
        return closing ? !after : !before;
    }

    private static (string Text, string Url, int End)? LinkAt(string s, int i)
    {
        var close = s.IndexOf(']', i + 1);
        if (close < 0 || close + 1 >= s.Length || s[close + 1] != '(') return null;
        var paren = s.IndexOf(')', close + 2);
        if (paren < 0) return null;
        return (s[(i + 1)..close], s[(close + 2)..paren].Trim(), paren + 1);
    }

    /// The link a click may follow, or null.
    public static string? Followable(string url, string repoFiles)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var abs) && !abs.IsFile && abs.Scheme.Length > 1)
            return abs.Scheme is "http" or "https" ? abs.AbsoluteUri : null;
        if (url.Length == 0 || url.StartsWith('/') || url.Contains(':')) return null;
        return Uri.TryCreate(new Uri(repoFiles), url, out var rel) ? rel.AbsoluteUri : null;
    }
}
