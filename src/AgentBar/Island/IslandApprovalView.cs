using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AgentBar.Core.Blast;
using AgentBar.Core.Requests;
using AgentBar.Core.Surfaces;
using AgentBar.Rendering;
using AgentBar.Surfaces;

namespace AgentBar.Island;

/// The pending approval, shown under the session that raised it (macOS
/// `IslandApprovalView`): what will run, and the buttons to answer it without leaving
/// the panel. Deny and Allow lead; "Always allow" and handing the prompt back to the
/// terminal stay available but quiet. Shortcut hints appear only when the global
/// shortcut is actually on, so the panel never advertises a key that does nothing.
public sealed class IslandApprovalView : StackPanel
{
    private readonly Action<string> _onChoose;
    private readonly Action<string> _onDenyNote;
    private readonly Action<bool> _onCompose;
    private readonly HoldButton? _holdButton;
    private readonly Button? _allowPlain;
    private readonly List<UIElement> _answerRows = new();
    private readonly List<UIElement> _composeRows = new();
    private readonly TextBox _note;
    private readonly Border _selectionBar;

    public bool Composing { get; private set; }

    public IslandApprovalView(ApprovalRequest request, string deferTitle, string cwd, double width,
                              IReadOnlyList<ApprovalRequest> alike, bool shortcutsOn,
                              Action<string> onChoose, Action<string> onDenyNote, Action<bool> onCompose)
    {
        _onChoose = onChoose;
        _onDenyNote = onDenyNote;
        _onCompose = onCompose;
        Width = width;
        var plan = request.IsPlanRequest ? (request.PlanText ?? "(plan text missing)") : null;
        var chips = plan is null ? Seams.BlastRadius.Chips(request, cwd.Length == 0 ? request.Cwd : cwd) : Array.Empty<BlastChip>();

        Children.Add(Header(plan is not null, request.Subagent));
        if (plan is null && request.Intent.Length > 0)
            Children.Add(Text($"“{request.Intent}”", 12, IslandInk.Primary, italic: true));
        if (plan is null && ToolLine(request) is { } tool) Children.Add(tool);
        if (plan is not null || request.Context is not null || MenuModel.HasArguments(request.ToolInputPretty))
            Children.Add(new ApprovalContextView(request, dark: true, leading: 0) { MaxWidth = width, MaxHeight = plan is null ? double.PositiveInfinity : 220 });
        if (BlastChipsView.Row(chips, dark: true) is { } chipRow) Children.Add(chipRow);

        // What you did about this exact prompt before, where you are deciding it again.
        var past = plan is null ? Seams.Ledger.Past(request, cwd, request.RuleSuggestion is not null) : ApprovalPast.None;
        if (past.Hint is { } hint) Children.Add(Text(hint, 11, IslandInk.Quiet));

        var deny = Button(plan is not null ? "Keep planning" : "Deny", shortcutsOn ? AgentBar.Input.KeyCombo.Deny.Display : null, prominent: false, () => _onChoose("deny"));
        var hold = plan is null ? HoldClock.Duration(MenuModel.Severity(chips), HoldClock.Enabled(SurfacePrefs.Shared)) : 0;
        FrameworkElement allow;
        if (hold > 0)
        {
            _holdButton = new HoldButton("Allow", shortcutsOn ? AgentBar.Input.KeyCombo.Allow.Display : null, hold, () => _onChoose("allow"));
            allow = _holdButton;
        }
        else
        {
            _allowPlain = Button(plan is not null ? "Approve plan" : "Allow", shortcutsOn ? AgentBar.Input.KeyCombo.Allow.Display : null, prominent: true, () => _onChoose("allow"));
            allow = _allowPlain;
        }
        if (plan is not null)
        {
            // Say where the click lands: this one leaves the island and answers the
            // session's own dialog.
            allow.ToolTip = "Jumps to the session and answers its plan dialog";
            deny.ToolTip = "Tells Claude to refine the plan before making changes";
        }
        var main = new UniformGrid2(deny, allow);
        Children.Add(main);

        var secondary = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
        // Refusing with a reason is the one way to steer rather than stop.
        secondary.Children.Add(Spaced(IslandInk.Link(plan is not null ? "Say what to change…" : "Deny with a note…", () => SetComposing(true),
            toolTip: plan is not null ? "Sends the plan back with your feedback, and Claude keeps planning" : "Refuses, and tells the agent what to do instead")));
        // A plan approval hides the rule link: "always allow ExitPlanMode" would approve
        // every future plan sight unseen. Weight only when the habit is long and clean.
        if (request.RuleSuggestion is not null && plan is null)
            secondary.Children.Add(Spaced(IslandInk.Link(past.PromoteAlways ? "Always allow — stop asking" : "Always allow", () => _onChoose("always"),
                emphasised: past.PromoteAlways, toolTip: request.RuleMenuTitle)));
        // Nothing far-reaching is allowed in bulk.
        if (alike.Count > 1 && plan is null && MenuModel.Severity(chips) == BlastSeverity.Low)
            secondary.Children.Add(Spaced(IslandInk.Link(ApprovalBatch.Title(alike.Count), () => _onChoose("allowAll"),
                toolTip: $"Allows these {alike.Count} identical requests — "
                    + string.Join(", ", alike.Select(a => a.AgentName.Length == 0 ? a.AgentId : a.AgentName))
                    + ". Each is written to the approval history as your own answer.")));
        if (plan is null && past.RuleOffer is { } offer)
            secondary.Children.Add(Spaced(IslandInk.Link($"Always {offer} this here…", () => _onChoose("rule"),
                toolTip: "Writes a rule of your own — narrower than it looks, and every time it fires the approval history names it.")));
        secondary.Children.Add(Spaced(IslandInk.Link(deferTitle, () => _onChoose("defer"))));
        Children.Add(secondary);
        _answerRows.Add(main);
        _answerRows.Add(secondary);

        // The note row replaces both answer rows while it is open, so the card never
        // shows two ways to deny at once.
        _note = new TextBox
        {
            Background = IslandInk.Box,
            Foreground = IslandInk.Primary,
            CaretBrush = IslandInk.Primary,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8, 5, 8, 5),
            FontSize = 12,
            Tag = plan is not null ? "What should change in the plan?" : "What should it do instead?",
        };
        _note.PreviewKeyDown += (_, e) =>
        {
            // Enter sends and Escape backs out — the only two keys this field answers to.
            if (e.Key == Key.Enter) { SendNote(); e.Handled = true; }
            else if (e.Key == Key.Escape) { SetComposing(false); e.Handled = true; }
        };
        var noteBox = new Border { CornerRadius = new CornerRadius(7), Child = _note, ClipToBounds = true };
        var send = Button(plan is not null ? "Send back" : "Deny & tell it", "↵", prominent: true, SendNote);
        send.MinWidth = 140;
        var composeButtons = new DockPanel { LastChildFill = false };
        var cancel = IslandInk.Link("Cancel", () => SetComposing(false));
        DockPanel.SetDock(send, Dock.Right);
        composeButtons.Children.Add(cancel);
        composeButtons.Children.Add(send);
        _composeRows.Add(noteBox);
        _composeRows.Add(composeButtons);
        foreach (var r in _composeRows)
        {
            r.Visibility = Visibility.Collapsed;
            Children.Add(r);
        }
        foreach (UIElement c in Children) if (c is FrameworkElement fe) fe.Margin = new Thickness(fe.Margin.Left, fe.Margin.Top, fe.Margin.Right, 6);

        // Picked in the keyboard queue: a thin bar beside the card, outside its bounds.
        _selectionBar = new Border { Width = 3, CornerRadius = new CornerRadius(1.5), Background = Brushes.Transparent, Margin = new Thickness(-9, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
    }

    public UIElement SelectionBar => _selectionBar;

    public bool Selected
    {
        set => _selectionBar.Background = value ? IslandInk.Primary : Brushes.Transparent;
    }

    public TextBox NoteField => _note;

    /// `notify: false` when the note was sent: the answer path closes the island itself.
    public void SetComposing(bool on, bool notify = true)
    {
        if (Composing == on) return;
        Composing = on;
        foreach (var r in _answerRows) r.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        foreach (var r in _composeRows) r.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) _note.Text = "";
        if (notify) _onCompose(on);
        if (on) Dispatcher.BeginInvoke(() => Keyboard.Focus(_note));
    }

    private void SendNote()
    {
        var text = _note.Text;
        SetComposing(false, notify: false);
        _onDenyNote(text);
    }

    /// Answers as the button with that verb would; the queue's keys land here.
    public void Choose(string behavior) => _onChoose(behavior);

    /// Enter went down: a held Allow starts its clock, a plain one answers.
    public void PressAllow()
    {
        if (_holdButton is not null) _holdButton.Press();
        else _onChoose("allow");
    }

    /// Enter came up: early, a held Allow answers nothing.
    public void ReleaseAllow() => _holdButton?.Release();

    public void CancelHold() => _holdButton?.Cancel();

    // MARK: - Pieces

    /// "● Permission Request" / "● Plan Review" — names what this card is.
    private static FrameworkElement Header(bool plan, string? subagent)
    {
        var t = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold };
        t.Inlines.Add(new System.Windows.Documents.Run("● ") { Foreground = Ink.Brush(plan ? Palette.QuestionDot : Palette.AmberDot) });
        t.Inlines.Add(new System.Windows.Documents.Run(plan ? "Plan Review" : "Permission Request") { Foreground = IslandInk.Secondary });
        if (subagent is not null) t.Inlines.Add(new System.Windows.Documents.Run($"  · from {subagent}") { Foreground = IslandInk.Quiet, FontWeight = FontWeights.Normal });
        return t;
    }

    /// "⚠ Edit  src/auth/middleware.ts" — the tool in warning orange, its target quiet
    /// beside it. Bash skips the target: the command box below carries it whole.
    private static FrameworkElement? ToolLine(ApprovalRequest r)
    {
        if (r.ToolName.Length == 0) return null;
        var t = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        t.Inlines.Add(new System.Windows.Documents.Run("⚠ " + r.ToolName) { Foreground = IslandInk.Warning, FontWeight = FontWeights.SemiBold });
        if (r.ToolName != "Bash" && r.Display.Length > 0)
            t.Inlines.Add(new System.Windows.Documents.Run("  " + r.Display) { Foreground = IslandInk.Quiet });
        t.ToolTip = r.ToolInputPretty;
        return t;
    }

    private static TextBlock Text(string s, double size, Brush brush, bool italic = false) => new()
    {
        Text = s, FontSize = size, Foreground = brush, TextWrapping = TextWrapping.Wrap,
        FontStyle = italic ? FontStyles.Italic : FontStyles.Normal,
    };

    private static Button Button(string title, string? hint, bool prominent, Action onClick)
    {
        var content = new TextBlock();
        content.Inlines.Add(new System.Windows.Documents.Run(title) { FontWeight = FontWeights.SemiBold, FontSize = 12 });
        if (hint is not null) content.Inlines.Add(new System.Windows.Documents.Run(" " + hint) { FontSize = 11, Foreground = prominent ? new SolidColorBrush(Color.FromArgb(0x73, 0, 0, 0)) : IslandInk.Quiet });
        var b = new Button { Content = content, Height = 26, Padding = new Thickness(10, 0, 10, 0), Cursor = Cursors.Hand };
        IslandInk.StyleQuietButton(b, prominent);
        b.Click += (_, _) => onClick();
        return b;
    }

    private static FrameworkElement Spaced(FrameworkElement e)
    {
        e.Margin = new Thickness(0, 0, 14, 0);
        return e;
    }

    /// Deny and Allow side by side, equal widths.
    private sealed class UniformGrid2 : Grid
    {
        public UniformGrid2(FrameworkElement left, FrameworkElement right)
        {
            ColumnDefinitions.Add(new ColumnDefinition());
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            ColumnDefinitions.Add(new ColumnDefinition());
            SetColumn(left, 0);
            SetColumn(right, 2);
            Children.Add(left);
            Children.Add(right);
        }
    }
}
