using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using AgentBar.Core.Settings;
using AgentBar.Surfaces;

namespace AgentBar.Settings;

/// One release's notes, drawn: its headings, paragraphs and bullets as the changelog
/// writes them, with **bold**, `code` and links kept; links open in the browser. The
/// parsing is Core's (`ReleaseNotes`, `MarkdownLite.Rich`); this only lays out runs.
public sealed class ReleaseNotesView : StackPanel
{
    public const double BodySize = 12.5;

    public ReleaseNotesView(ReleaseNotes.Release release)
    {
        System.Windows.Automation.AutomationProperties.SetName(this, $"Release notes for {release.Version}");
        var first = true;
        foreach (var block in release.Blocks)
        {
            Children.Add(block switch
            {
                ReleaseNotes.Block.Heading h => Paragraph(h.Text, first ? 0 : 10, FontWeights.SemiBold, SettingsChrome.Text),
                ReleaseNotes.Block.Paragraph p => Paragraph(p.Text, first ? 0 : 6, FontWeights.Normal, SettingsChrome.Secondary),
                ReleaseNotes.Block.Bullet b => Bullet(b, first),
                _ => new TextBlock(),
            });
            first = false;
        }
    }

    private static TextBlock Paragraph(string text, double before, FontWeight weight, Brush colour)
    {
        var t = new TextBlock
        {
            FontSize = BodySize,
            FontWeight = weight,
            Foreground = colour,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, before, 0, 2),
        };
        MarkdownView.Fill(t.Inlines, MarkdownLite.Rich(text), BodySize, colour, SettingsChrome.Text);
        return t;
    }

    /// A hanging indent: the mark in a column of its own, the text wrapping under itself.
    private static FrameworkElement Bullet(ReleaseNotes.Block.Bullet b, bool first)
    {
        var indent = b.Level == 0 ? 14.0 : 28.0;
        var grid = new Grid { Margin = new Thickness(indent - 12, first ? 0 : 4, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var mark = new TextBlock { Text = b.Level == 0 ? "•" : "◦", FontSize = BodySize, Foreground = SettingsChrome.Secondary };
        var text = new TextBlock { FontSize = BodySize, Foreground = SettingsChrome.Text, TextWrapping = TextWrapping.Wrap };
        MarkdownView.Fill(text.Inlines, MarkdownLite.Rich(b.Text), BodySize, SettingsChrome.Text, SettingsChrome.Text);
        Grid.SetColumn(text, 1);
        grid.Children.Add(mark);
        grid.Children.Add(text);
        return grid;
    }
}

/// `MarkdownLite` spans as WPF inlines: the release notes here, and a plan's lines for
/// any surface that wants them (`Plan`).
public static class MarkdownView
{
    public static readonly FontFamily Mono = new("Cascadia Mono, Consolas, Courier New");

    /// A faint wash behind `code`, in either theme.
    private static readonly Brush CodeFill = SettingsChrome.Frozen(Color.FromArgb(0x18, 0x80, 0x80, 0x80));

    public static void Fill(InlineCollection into, IEnumerable<MarkdownLite.Span> spans, double size, Brush colour,
                            Brush? strong = null)
    {
        foreach (var s in spans)
        {
            Inline run = new Run(s.Text);
            if (s.Style.HasFlag(MarkdownLite.Style.Code))
            {
                run.FontFamily = Mono;
                run.FontSize = size - 1;
                run.Background = CodeFill;
            }
            if (s.Style.HasFlag(MarkdownLite.Style.Bold))
            {
                run.FontWeight = FontWeights.SemiBold;
                run.Foreground = strong ?? colour;
            }
            if (s.Style.HasFlag(MarkdownLite.Style.Italic)) run.FontStyle = FontStyles.Italic;
            if (s.Link is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                var link = new Hyperlink(run) { NavigateUri = uri, ToolTip = url };
                link.RequestNavigate += (_, e) =>
                {
                    SettingsWindow.OpenUri(e.Uri.AbsoluteUri);
                    e.Handled = true;
                };
                run = link;
            }
            into.Add(run);
        }
    }

    /// A plan, line by line, in `colour` on whatever background the host draws.
    public static StackPanel Plan(string text, double size, Brush colour)
    {
        var panel = new StackPanel();
        foreach (var line in MarkdownLite.Lines(text))
        {
            var t = new TextBlock { FontSize = size, Foreground = colour, TextWrapping = TextWrapping.Wrap };
            switch (line.Kind)
            {
                case MarkdownLite.LineKind.Blank:
                    t.Height = size / 2;
                    break;
                case MarkdownLite.LineKind.Heading:
                    t.FontSize = line.Level == 1 ? size + 1 : size;
                    t.FontWeight = FontWeights.SemiBold;
                    t.Margin = new Thickness(0, panel.Children.Count > 0 ? 8 : 0, 0, 3);
                    Fill(t.Inlines, line.Spans, size, colour);
                    break;
                case MarkdownLite.LineKind.Code:
                    t.FontFamily = Mono;
                    t.FontSize = size - 1;
                    t.Margin = new Thickness(14, 0, 0, 0);
                    t.TextWrapping = TextWrapping.NoWrap;
                    t.Text = line.Spans.Count > 0 ? line.Spans[0].Text : "";
                    break;
                case MarkdownLite.LineKind.Bullet:
                    t.Margin = new Thickness(12, 0, 0, 2);
                    t.Inlines.Add(new Run("•  ") { Foreground = SettingsChrome.Secondary });
                    Fill(t.Inlines, line.Spans, size, colour);
                    break;
                default:
                    t.Margin = new Thickness(0, 0, 0, 2);
                    Fill(t.Inlines, line.Spans, size, colour);
                    break;
            }
            panel.Children.Add(t);
        }
        return panel;
    }
}
