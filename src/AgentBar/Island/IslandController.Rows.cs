using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using AgentBar.Core.Blast;
using AgentBar.Core.Requests;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;
using AgentBar.Surfaces;
using AgentBar.Core.Usage;

namespace AgentBar.Island;

/// What the open panel lists (macOS `IslandController+Rows`): a row per session, the
/// approval and question cards under the sessions that raised them, and the pill's echo
/// of an answer.
public sealed partial class IslandController
{
    /// Cards sit under their session, indented just enough to read as belonging to it
    /// rather than to the panel.
    private const double CardIndent = 12;
    private static double RowWidth => IslandHost.ExpandedWidth - IslandContentView.HPad * 2;
    private static double CardWidth => RowWidth - CardIndent;

    private readonly Dictionary<string, Border> _approvalCards = new();
    private readonly Dictionary<string, string> _approvalCardGroups = new();
    private readonly Dictionary<string, IReadOnlyList<ISet<int>>> _questionSelections = new();
    private readonly Dictionary<string, int> _questionSteps = new();

    private IEnumerable<UIElement> Rows()
    {
        var visible = _host.VisibleSessions;
        var now = Now;
        var shown = visible.Take(IslandHost.MaxRows).ToList();
        // One model across every row says nothing per row: its chip goes.
        var showModel = IslandHost.ModelsDiffer(shown.Select(s => SubagentLine.ShortModel(s.Model)));
        if (AwayRow() is { } away) yield return away;
        for (var i = 0; i < shown.Count; i++)
        {
            var s = shown[i];
            // The list leads with whatever needs the user, so the first row is the hero —
            // boxed, with the mark; the rest stay one quiet line each.
            var style = i == 0 ? IslandRowView.Style.Hero : IslandRowView.Style.Compact;
            yield return new IslandRowView(s, style, showModel, RowWidth, Click, RowMenu, HandFiles);
            // Another session on the same file or in the same checkout: a line under the
            // row, before any card it raised.
            if (s.Collision is { } mark)
                yield return new IslandCollisionNote(mark, now, () => CollisionClicked(mark.Target)) { Width = RowWidth };
            foreach (var card in ApprovalViews(s)) yield return card;
            if (QuestionView(s) is { } q) yield return q;
        }
        if (visible.Count > IslandHost.MaxRows)
            yield return new TextBlock { Text = IslandHost.More(visible.Count - IslandHost.MaxRows), FontSize = 11, Foreground = IslandInk.Quiet };
        if (visible.Count == 0) yield return EmptyRow();
    }

    private static Border Card(FrameworkElement view)
        => new() { Child = view, Margin = new Thickness(CardIndent, 4, 0, 6) };

    /// A cached card can only live in one place: lifted out of the old list before reuse,
    /// so a note half typed keeps its text and its focus across a rebuild.
    private static Border Reuse(Border card)
    {
        if (card.Parent is Panel p) p.Children.Remove(card);
        return card;
    }

    private IslandApprovalView? CardView(string file)
        => _approvalCards.TryGetValue(file, out var b) ? b.Child as IslandApprovalView : null;

    private void ForgetCard(string file)
    {
        _approvalCards.Remove(file);
        _approvalCardGroups.Remove(file);
        _questionSelections.Remove(file);
        _questionSteps.Remove(file);
    }

    /// The pending request's own detail and buttons, the answer echoed in the pill on the
    /// way out.
    private IEnumerable<UIElement> ApprovalViews(Session s)
    {
        if (s.State != SessionState.Permission) yield break;
        var requests = _host.Requests;
        var sessions = _host.Sessions;
        foreach (var r in requests.Where(q => q.SessionId == s.Id && q.Questions is null))
        {
            var alike = ApprovalBatch.Alike(r, requests, q => sessions.FirstOrDefault(x => x.Id == q.SessionId)?.Cwd ?? "");
            // A card drawn for "Allow all 2" must not stand when a third identical request
            // arrives or one is answered elsewhere — unless a note is being typed on it,
            // which a redraw would throw away.
            var group = string.Join(",", alike.Select(q => q.Identity));
            if (_approvalCards.TryGetValue(r.FileName, out var cached)
                && (_approvalCardGroups.GetValueOrDefault(r.FileName) == group || _host.Composing == r.FileName))
            {
                yield return Reuse(cached);
                continue;
            }
            var request = r;
            var view = new IslandApprovalView(
                request, IslandHost.DeferTitle(s, request.IsPlanRequest),
                // The repo the count is scoped to: the same command is routine in one
                // checkout and the opposite in another.
                s.Cwd, CardWidth, alike, ShortcutPrefs.Approval(SurfacePrefs.Shared),
                onChoose: behavior => Choose(request, s, behavior, alike),
                onDenyNote: text => DenyWithNote(request, s, text),
                onCompose: on =>
                {
                    if (on) _host.BeginComposing(request.FileName);
                    else _host.EndComposing();
                });
            var card = Card(view);
            _approvalCards[r.FileName] = card;
            _approvalCardGroups[r.FileName] = group;
            yield return card;
        }
    }

    private void Choose(ApprovalRequest r, Session s, string behavior, IReadOnlyList<ApprovalRequest> alike)
    {
        // "rule" is not an answer to this request — it opens the sheet and leaves the
        // card pending. Handled before the answer path so a dropped-answer beep can never
        // fire for a click that answered nothing on purpose.
        if (behavior == "rule")
        {
            var offer = Seams.Ledger.Past(r, s.Cwd, r.RuleSuggestion is not null).RuleOffer ?? "allow";
            Seams.Windows.AddRule(offer, r, r.Cwd.Length == 0 ? s.Cwd : r.Cwd);
            return;
        }
        if (behavior == "allowAll") { AllowAll(alike); return; }
        // Only confirm what actually reached disk: a dropped answer leaves the request
        // pending, and a "✓ Allowed" flash would be a lie.
        if (!AgentActions.Shared.Answer(new ApprovalAction(r, behavior, s))) return;
        _host.FlashAnswer(behavior, r.IsPlanRequest, Now);
    }

    private void DenyWithNote(ApprovalRequest r, Session s, string text)
    {
        _host.EndComposing(relayout: false);
        var noted = DenyNote.Clean(text) is not null;
        if (!AgentActions.Shared.Answer(new ApprovalAction(r, "deny", s, Note: text))) { Render(); return; }
        _host.FlashAnswer(noted ? "denyNote" : "deny", r.IsPlanRequest, Now);
    }

    /// "Allow all N": each request that was on the card and is still waiting, answered as
    /// if Allow had been pressed on it — its own ledger row, its own answer file.
    private void AllowAll(IReadOnlyList<ApprovalRequest> shown)
    {
        var any = false;
        foreach (var q in ApprovalBatch.StillPending(shown.Select(x => x.Identity), _host.Requests))
        {
            if (_host.Sessions.FirstOrDefault(x => x.Id == q.SessionId) is not { } s) continue;
            if (AgentActions.Shared.Answer(new ApprovalAction(q, "allow", s))) any = true;
        }
        if (any) _host.FlashAnswer("allow", false, Now);
    }

    /// The question card under a session that asked one. When the hook carried the
    /// options, the card is answerable in place; otherwise it names the question and hands
    /// over in one click.
    private UIElement? QuestionView(Session s)
    {
        if (s.State != SessionState.Question) return null;
        if (_host.Requests.FirstOrDefault(r => r.SessionId == s.Id) is { Questions: { } qs } r)
        {
            var file = r.FileName;
            return Card(new IslandQuestionCardView(
                qs,
                _questionSelections.GetValueOrDefault(file) ?? Array.Empty<ISet<int>>(),
                _questionSteps.GetValueOrDefault(file),
                IslandHost.DeferTitle(s), CardWidth,
                onAnswer: labels =>
                {
                    if (!AgentActions.Shared.AnswerQuestion(labels, r)) return;
                    _questionSelections.Remove(file);
                    _questionSteps.Remove(file);
                    _host.FlashAnswer("answer", false, Now);
                },
                onSelect: selections => _questionSelections[file] = selections,
                onStep: step =>
                {
                    _questionSteps[file] = step;
                    // The next question replaces this one in place; the panel resizes.
                    Render();
                },
                onDefer: () =>
                {
                    _questionSelections.Remove(file);
                    _questionSteps.Remove(file);
                    AgentActions.Shared.Focus(s, _host.Requests);
                }));
        }
        return Card(new IslandQuestionView(IslandHost.QuestionText(s), IslandHost.DeferTitle(s), CardWidth,
            () => AgentActions.Shared.Focus(s, _host.Requests)));
    }

    private static UIElement EmptyRow()
    {
        var firstRun = EmptyState.FirstRun();
        var stack = new StackPanel { Width = RowWidth };
        stack.Children.Add(new TextBlock { Text = EmptyState.Title(firstRun), FontSize = 12, Foreground = IslandInk.Quiet });
        if (EmptyState.Hint(firstRun) is { } hint)
            stack.Children.Add(new TextBlock { Text = hint, FontSize = 11, Foreground = IslandInk.Quiet, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        return stack;
    }

    private void Click(Session s) => AgentActions.Shared.Focus(s, _host.Requests);

    /// A row's right-click, or its "runs out" chip: Continue in… and Replay Last Turn….
    /// Opens a menu; every item in it is one more click away from doing anything.
    private void RowMenu(Session s, FrameworkElement anchor)
    {
        if (Extras.HandoffMenu.RowMenu(s) is { } menu) Open(menu, anchor);
    }

    /// Files the person dropped on a row: into that session's prompt when its tab can be
    /// verified, on the clipboard otherwise — never with a Return (`DropToAgent`). The
    /// pill says which.
    private void HandFiles(Session s, IReadOnlyList<string> paths)
    {
        if (Extras.ExtrasHost.Shared is not { } extras) return;
        extras.HandFiles(paths, s, outcome =>
            _host.FlashText(Core.Extras.DropToAgent.Say(outcome),
                outcome is Core.Extras.DropToAgent.Outcome.Refused ? Palette.AmberDot : Palette.Green, Now));
    }

    /// The Collision Radar line: brings the other session's terminal forward and nothing
    /// else — no defer, no answer.
    private void CollisionClicked(string targetId)
    {
        if (_host.Sessions.FirstOrDefault(s => s.Id == targetId) is { } other) AgentActions.Shared.BringForward(other);
        else Seams.Sounds.Beep();
    }
}
