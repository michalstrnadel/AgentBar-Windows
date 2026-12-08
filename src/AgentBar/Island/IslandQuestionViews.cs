using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AgentBar.Core.Requests;
using AgentBar.Core.Surfaces;
using AgentBar.Rendering;
using AgentBar.Surfaces;

namespace AgentBar.Island;

/// Fallback question card (macOS `IslandQuestionView`): the writer didn't carry the
/// options, so the card names the question and hands over in one click.
public sealed class IslandQuestionView : StackPanel
{
    public IslandQuestionView(string question, string deferTitle, double width, Action onDefer)
    {
        Width = width;
        Children.Add(Header("Question", null));
        Children.Add(new TextBlock { Text = question, FontSize = 12, Foreground = IslandInk.Primary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 6) });
        Children.Add(IslandInk.Link(deferTitle, onDefer));
    }

    internal static FrameworkElement Header(string title, string? position)
    {
        var dock = new DockPanel();
        var t = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold };
        t.Inlines.Add(new System.Windows.Documents.Run("● ") { Foreground = Ink.Brush(Palette.QuestionDot) });
        t.Inlines.Add(new System.Windows.Documents.Run(title) { Foreground = IslandInk.Secondary });
        if (position is not null)
        {
            var p = new TextBlock { Text = position, FontSize = 11, Foreground = IslandInk.Quiet };
            DockPanel.SetDock(p, Dock.Right);
            dock.Children.Add(p);
        }
        dock.Children.Add(t);
        return dock;
    }
}

/// A question with its options, answerable in place (macOS `IslandQuestionCardView`).
/// The rules are Core's `QuestionWizard`; selections and the step live in the controller,
/// because the island rebuilds its rows on every store tick.
public sealed class IslandQuestionCardView : StackPanel
{
    private bool _advancePending;

    public IslandQuestionCardView(IReadOnlyList<ApprovalContext.QuestionItem> questions, IReadOnlyList<ISet<int>> selections, int step,
                                  string deferTitle, double width,
                                  Action<IReadOnlyList<IReadOnlyList<string>>> onAnswer, Action<IReadOnlyList<ISet<int>>> onSelect,
                                  Action<int> onStep, Action onDefer)
    {
        Width = width;
        var w = new QuestionWizard(questions, selections, step);
        var q = w.Current;
        Children.Add(IslandQuestionView.Header(q.Header.Length > 0 ? q.Header : "Question", w.Position));
        Children.Add(new TextBlock { Text = q.Question, FontSize = 12.5, Foreground = IslandInk.Primary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 6) });

        Button? action = null;
        void Handle(QuestionWizard.Outcome o)
        {
            switch (o)
            {
                case QuestionWizard.Outcome.Answer a: onAnswer(a.Labels); break;
                case QuestionWizard.Outcome.Step s:
                    onSelect(w.Selections.Cast<ISet<int>>().ToList());
                    // A beat with the choice highlighted, then the next question — an
                    // instant swap read as the tap not registering. One advance per build.
                    if (_advancePending) return;
                    _advancePending = true;
                    var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(0.22) };
                    timer.Tick += (_, _) => { timer.Stop(); onStep(s.To); };
                    timer.Start();
                    break;
                case QuestionWizard.Outcome.Selected:
                    onSelect(w.Selections.Cast<ISet<int>>().ToList());
                    break;
            }
        }

        for (var i = 0; i < q.Options.Count; i++)
        {
            var oi = i;
            var opt = q.Options[i];
            var row = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 4, 8, 4),
                Margin = new Thickness(0, 0, 0, 3),
                Background = w.Selections[w.Step].Contains(i) ? Ink.Brush(Palette.White(0.16)) : IslandInk.Box,
                Cursor = Cursors.Hand,
            };
            var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
            // A ✓ column that keeps its width whether or not it shows, so labels never shift.
            if (q.MultiSelect) text.Inlines.Add(new System.Windows.Documents.Run(w.Selections[w.Step].Contains(i) ? "✓ " : "    ") { Foreground = IslandInk.Primary });
            text.Inlines.Add(new System.Windows.Documents.Run(opt.Label) { Foreground = IslandInk.Primary, FontSize = 12 });
            if (opt.Description.Length > 0) text.Inlines.Add(new System.Windows.Documents.Run("  " + opt.Description) { Foreground = IslandInk.Quiet, FontSize = 11 });
            row.Child = text;
            row.MouseLeftButtonUp += (_, _) =>
            {
                if (_advancePending) return;
                Handle(w.Tap(oi));
                if (q.MultiSelect)
                {
                    row.Background = w.Selections[w.Step].Contains(oi) ? Ink.Brush(Palette.White(0.16)) : IslandInk.Box;
                    ((System.Windows.Documents.Run)text.Inlines.FirstInline).Text = w.Selections[w.Step].Contains(oi) ? "✓ " : "    ";
                    if (action is not null) action.IsEnabled = w.ActionReady;
                }
                else row.Background = Ink.Brush(Palette.White(0.16));
            };
            Children.Add(row);
        }

        var bottom = new DockPanel { Margin = new Thickness(0, 4, 0, 0), LastChildFill = false };
        if (w.Step > 0) bottom.Children.Add(IslandInk.Link("‹ Back", () => Handle(w.Back())));
        if (w.ActionTitle is { } title)
        {
            action = new Button { Content = title, Height = 24, Padding = new Thickness(10, 0, 10, 0), IsEnabled = w.ActionReady, Margin = new Thickness(10, 0, 0, 0) };
            IslandInk.StyleQuietButton(action, prominent: true);
            action.Click += (_, _) => Handle(w.Action());
            DockPanel.SetDock(action, Dock.Right);
            bottom.Children.Add(action);
        }
        var escape = IslandInk.Link(deferTitle, onDefer);
        DockPanel.SetDock(escape, Dock.Right);
        bottom.Children.Add(escape);
        Children.Add(bottom);
    }
}

/// The Collision Radar line under a row (macOS `IslandCollisionNote`): another session
/// on the same file or in the same checkout. Its click brings that session forward and
/// nothing else — no defer, no answer.
public sealed class IslandCollisionNote : TextBlock
{
    public IslandCollisionNote(Core.Sessions.Collisions.Mark mark, double now, Action onClick)
    {
        var file = mark.Kind == Core.Sessions.Collisions.Kind.File;
        Inlines.Add(new System.Windows.Documents.Run(file ? "● " : "○ ") { Foreground = Ink.Brush(Palette.AmberDot) });
        Inlines.Add(new System.Windows.Documents.Run(mark.Note) { Foreground = file ? IslandInk.Secondary : IslandInk.Quiet });
        FontSize = 11;
        TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip = mark.Tooltip(now);
        Cursor = Cursors.Hand;
        Margin = new Thickness(30, 0, 0, 2);
        System.Windows.Automation.AutomationProperties.SetName(this, mark.Spoken);
        MouseLeftButtonUp += (_, _) => onClick();
    }
}
