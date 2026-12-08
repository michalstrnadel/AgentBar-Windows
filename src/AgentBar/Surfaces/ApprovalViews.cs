using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using AgentBar.Core.Blast;
using AgentBar.Core.Requests;
using AgentBar.Core.Surfaces;
using AgentBar.Rendering;

namespace AgentBar.Surfaces;

/// One-line button strip (macOS `ApprovalButtonsRow`): a pending approval answerable in
/// place, in a menu row or under an island card. Built from `ButtonSpec`s, so the tray
/// and the island offer the same verbs in the same order.
public sealed class ApprovalButtonsRow : StackPanel
{
    public ApprovalButtonsRow(IReadOnlyList<ButtonSpec> specs, Action<string> onChoose, double leading = 21, bool dark = false)
    {
        Orientation = Orientation.Horizontal;
        Margin = new Thickness(leading, 3, 12, 3);
        foreach (var spec in specs)
        {
            var b = new Button
            {
                Content = spec.Title,
                ToolTip = spec.ToolTip,
                Padding = new Thickness(8, 1, 8, 1),
                Margin = new Thickness(0, 0, 6, 0),
                FontSize = 11.5,
                FontWeight = spec.Bold ? FontWeights.Bold : FontWeights.Normal,
                Tag = spec.Behavior,
            };
            if (dark) IslandInk.StyleQuietButton(b);
            // Read without the glyph: "check mark Allow" is the symbol's name, not the button's.
            AutomationProperties.SetName(b, ApprovalButtons.Spoken(spec.Title));
            b.Click += (_, _) =>
            {
                // A button inside a menu row doesn't close the menu the way an item does.
                CloseEnclosingMenu();
                onChoose(spec.Behavior);
            };
            Children.Add(b);
        }
    }

    private void CloseEnclosingMenu()
    {
        DependencyObject? p = this;
        while (p is not null)
        {
            if (p is ContextMenu cm) { cm.IsOpen = false; return; }
            p = LogicalTreeHelper.GetParent(p) ?? VisualTreeHelper.GetParent(p);
        }
    }
}

/// What a permission request will do, read-only and monospaced (macOS
/// `ApprovalContextView`): the full command, an edit's change, a write's preview, a
/// plan, or — for a tool the hook carries no structured detail for — its arguments one
/// `key: value` a line. Capped so a giant input never unfolds over the screen.
public sealed class ApprovalContextView : Border
{
    public const int MaxLines = 12;

    public ApprovalContextView(ApprovalRequest request, bool dark, double leading = 22)
    {
        var text = new TextBlock
        {
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
        };
        var quiet = dark ? IslandInk.Quiet : (Brush)SystemColors.GrayTextBrush;
        var body = dark ? IslandInk.Primary : (Brush)SystemColors.ControlTextBrush;
        foreach (var (line, kind) in Lines(request).Take(MaxLines))
        {
            if (text.Inlines.Count > 0) text.Inlines.Add(new System.Windows.Documents.LineBreak());
            text.Inlines.Add(new System.Windows.Documents.Run(line)
            {
                Foreground = kind switch
                {
                    '-' => Ink.Brush(Palette.SoftRed),
                    '+' => Ink.Brush(Palette.Green),
                    '~' => quiet,
                    _ => body,
                },
            });
        }
        Child = text;
        Padding = new Thickness(8, 5, 8, 5);
        Margin = new Thickness(leading, 2, 12, 2);
        CornerRadius = new CornerRadius(6);
        Background = dark ? IslandInk.Box : new SolidColorBrush(Color.FromArgb(0x10, 0x80, 0x80, 0x80));
        MaxWidth = 420;
    }

    /// The lines to show, each with its kind: '-' removed, '+' added, '~' a note, ' ' text.
    /// An edit is a real diff (`ApprovalContextLines`, over `LineDiff`): only what moved,
    /// with a line of context and a note wherever something was skipped.
    public static IEnumerable<(string Line, char Kind)> Lines(ApprovalRequest r)
    {
        switch (r.Context)
        {
            case ApprovalContext.Bash b:
                foreach (var l in b.Command.Split('\n')) yield return (l, ' ');
                break;
            case ApprovalContext.Diff d:
                foreach (var l in ApprovalContextLines.Lines(d))
                    yield return l.Kind switch
                    {
                        ApprovalContextLines.Kind.Del => ("- " + l.Text, '-'),
                        ApprovalContextLines.Kind.Add => ("+ " + l.Text, '+'),
                        ApprovalContextLines.Kind.Gap => (l.Text, '~'),
                        _ => ("  " + l.Text, ' '),
                    };
                break;
            case ApprovalContext.Write w:
                if (w.Target is { } t) yield return (t.Text, '~');
                foreach (var l in w.Preview.Split('\n')) yield return ("+ " + l, '+');
                break;
            case ApprovalContext.Plan p:
                foreach (var l in p.Text.Split('\n')) yield return (l, ' ');
                break;
            default:
                foreach (var l in r.ToolInputPretty.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0 && x != "{" && x != "}"))
                    yield return (l.TrimEnd(','), ' ');
                break;
        }
    }
}

/// What a request can reach, as a row of small chips (macOS `BlastChipsView`). The menu
/// cannot hold a button down, so there the chips are the whole of the warning.
public static class BlastChipsView
{
    public static uint Tint(BlastSeverity s) => s switch
    {
        BlastSeverity.High => Palette.SystemRed,
        BlastSeverity.Medium => Palette.SystemOrange,
        _ => Palette.White(0.55),
    };

    public static FrameworkElement? Row(IReadOnlyList<BlastChip> chips, bool dark, double leading = 0)
    {
        if (chips.Count == 0) return null;
        var row = new WrapPanel { Margin = new Thickness(leading, 2, 0, 2) };
        foreach (var c in chips)
        {
            var tint = Ink.Color(c.Severity == BlastSeverity.Low && !dark ? 0xFF6E6E73 : Tint(c.Severity));
            row.Children.Add(new Border
            {
                BorderBrush = new SolidColorBrush(tint),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 0, 5, 1),
                Margin = new Thickness(0, 0, 5, 3),
                Child = new TextBlock { Text = c.Label, FontSize = 10.5, Foreground = new SolidColorBrush(tint) },
                ToolTip = c.Kind,
            });
        }
        return row;
    }
}
