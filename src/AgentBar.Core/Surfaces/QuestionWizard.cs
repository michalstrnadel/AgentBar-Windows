using AgentBar.Core.Requests;

namespace AgentBar.Core.Surfaces;

/// The question card's rules (macOS `IslandQuestionCardView`), with no view in them. One
/// tap answers the common case (one question, one choice). A multi-question call is a
/// wizard: one question at a time, a single-select tap records the choice and moves on,
/// and the last answer submits the whole set. multiSelect steps toggle and move on with
/// Next.
///
/// Selections and the step live OUTSIDE the view — the island rebuilds its rows on every
/// store tick — so this is handed the current state and returns what changed.
public sealed class QuestionWizard
{
    public abstract record Outcome
    {
        public sealed record Selected : Outcome;
        public sealed record Step(int To) : Outcome;
        public sealed record Answer(IReadOnlyList<IReadOnlyList<string>> Labels) : Outcome;
        public sealed record Nothing : Outcome;
    }

    public IReadOnlyList<ApprovalContext.QuestionItem> Questions { get; }
    public List<HashSet<int>> Selections { get; }
    public int Step { get; }

    public QuestionWizard(IReadOnlyList<ApprovalContext.QuestionItem> questions, IReadOnlyList<ISet<int>>? selections, int step)
    {
        Questions = questions;
        Selections = Enumerable.Range(0, questions.Count)
            .Select(i => selections is not null && i < selections.Count ? new HashSet<int>(selections[i]) : new HashSet<int>()).ToList();
        Step = Math.Clamp(step, 0, Math.Max(0, questions.Count - 1));
    }

    public bool IsWizard => Questions.Count > 1;
    public bool IsLastStep => Step == Questions.Count - 1;
    public ApprovalContext.QuestionItem Current => Questions[Step];
    /// "2/4" in a wizard, nothing for a single question.
    public string? Position => IsWizard ? $"{Step + 1}/{Questions.Count}" : null;

    /// Next needs this step chosen; a final Answer needs the whole set.
    public bool ActionReady => IsWizard && !IsLastStep ? Selections[Step].Count > 0 : Selections.All(s => s.Count > 0);
    /// The button under a multi-select step (single-select taps move on by themselves).
    public string? ActionTitle => Current.MultiSelect || (IsWizard && IsLastStep && Selections.Any(s => s.Count == 0))
        ? (IsWizard && !IsLastStep ? "Next" : "Answer") : null;

    public Outcome Tap(int option)
    {
        if (option < 0 || option >= Current.Options.Count) return new Outcome.Nothing();
        if (Current.MultiSelect)
        {
            if (!Selections[Step].Remove(option)) Selections[Step].Add(option);
            return new Outcome.Selected();
        }
        Selections[Step].Clear();
        Selections[Step].Add(option);
        // The common case answers like Allow does: one tap, done.
        if (!IsWizard || IsLastStep) return Submit();
        return new Outcome.Step(Step + 1);
    }

    public Outcome Action()
    {
        if (Selections[Step].Count == 0) return new Outcome.Nothing();
        if (IsWizard && !IsLastStep) return new Outcome.Step(Step + 1);
        return Submit();
    }

    public Outcome Back() => Step > 0 ? new Outcome.Step(Step - 1) : new Outcome.Nothing();

    /// Reaching the end with a hole (possible after stepping back and forth) returns to
    /// the first unanswered question instead of failing silently.
    public Outcome Submit()
    {
        var hole = Selections.FindIndex(s => s.Count == 0);
        if (hole >= 0) return hole != Step ? new Outcome.Step(hole) : new Outcome.Nothing();
        return new Outcome.Answer(Questions.Select((q, i) =>
            (IReadOnlyList<string>)Selections[i].OrderBy(x => x).Select(x => q.Options[x].Label).ToList()).ToList());
    }
}
