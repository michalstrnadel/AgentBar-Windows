using AgentBar.Core.Requests;
using AgentBar.Core.Surfaces;

namespace AgentBar.Core.Tests.Surfaces;

public class QuestionWizardTests
{
    private static ApprovalContext.QuestionItem Q(bool multi = false) => new("Q?", "H",
        new[] { new ApprovalContext.Option("A", ""), new ApprovalContext.Option("B", ""), new ApprovalContext.Option("C", "") }, multi);

    [Fact]
    public void OneQuestionOneTapAnswers()
    {
        var w = new QuestionWizard(new[] { Q() }, null, 0);
        var a = Assert.IsType<QuestionWizard.Outcome.Answer>(w.Tap(1));
        Assert.Equal("B", a.Labels[0][0]);
        Assert.Null(w.Position);
    }

    [Fact]
    public void AWizardStepsThenSubmitsTheSet()
    {
        var w = new QuestionWizard(new[] { Q(), Q() }, null, 0);
        Assert.Equal("1/2", w.Position);
        Assert.Equal(1, Assert.IsType<QuestionWizard.Outcome.Step>(w.Tap(0)).To);
        var next = new QuestionWizard(w.Questions, w.Selections.Cast<ISet<int>>().ToList(), 1);
        var a = Assert.IsType<QuestionWizard.Outcome.Answer>(next.Tap(2));
        Assert.Equal(new[] { "A" }, a.Labels[0]);
        Assert.Equal(new[] { "C" }, a.Labels[1]);
    }

    [Fact]
    public void MultiSelectTogglesAndWaitsForTheButton()
    {
        var w = new QuestionWizard(new[] { Q(multi: true) }, null, 0);
        Assert.IsType<QuestionWizard.Outcome.Selected>(w.Tap(0));
        Assert.IsType<QuestionWizard.Outcome.Selected>(w.Tap(2));
        Assert.IsType<QuestionWizard.Outcome.Selected>(w.Tap(0));
        Assert.Equal("Answer", w.ActionTitle);
        var a = Assert.IsType<QuestionWizard.Outcome.Answer>(w.Action());
        Assert.Equal(new[] { "C" }, a.Labels[0]);
    }

    [Fact]
    public void AHoleSendsYouBackToIt()
    {
        var w = new QuestionWizard(new[] { Q(), Q(multi: true) }, null, 1);
        w.Tap(0);
        Assert.Equal(0, Assert.IsType<QuestionWizard.Outcome.Step>(w.Action()).To);
        Assert.False(w.ActionReady);
    }

    [Fact]
    public void BackStopsAtTheFirst()
    {
        Assert.IsType<QuestionWizard.Outcome.Nothing>(new QuestionWizard(new[] { Q(), Q() }, null, 0).Back());
        Assert.Equal(0, Assert.IsType<QuestionWizard.Outcome.Step>(new QuestionWizard(new[] { Q(), Q() }, null, 1).Back()).To);
    }
}
