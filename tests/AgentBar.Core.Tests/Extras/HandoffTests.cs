using AgentBar.Core.Agents;
using AgentBar.Core.Extras;
using AgentBar.Core.Sessions;
using AgentBar.Core.Tests.Surfaces;
using AgentBar.Core.Usage;

namespace AgentBar.Core.Tests.Extras;

/// Carrying a session over to another agent: what the prompt says, and who it can go to.
public class HandoffTests
{
    private static Session Row(string prompt = "", string recap = "", string entrypoint = "cli", string cwd = "C:\\webshop") =>
        S.Make("h", SessionState.Thinking, entrypoint: entrypoint) with { Project = "webshop", Cwd = cwd, Prompt = prompt, Recap = recap, Pid = 4242 };

    [Fact]
    public void ThePromptSaysWhereItGotToOnOneLine()
    {
        var p = Handoff.Prompt(Row("make the checkout button\r\nmatch the mockup", "Restyled the checkout button."));
        Assert.DoesNotContain("\n", p);
        Assert.DoesNotContain("\r", p);
        Assert.Contains("Claude", p);
        Assert.Contains("webshop", p);
        Assert.Contains("make the checkout button match the mockup", p);
        Assert.Contains("Restyled the checkout button.", p);
        Assert.Contains("git diff", p);
    }

    [Fact]
    public void NoTaskRecordedSaysSoInsteadOfInventingOne()
    {
        var p = Handoff.Prompt(Row());
        Assert.Contains("tell you what the task was", p);
        Assert.DoesNotContain("The task:", p);
    }

    [Fact]
    public void LongWordsAreCutAtAWordAndMarked()
    {
        var c = Handoff.Clip(string.Concat(Enumerable.Repeat("refactor the module ", 20)), 60);
        Assert.True(c.Length <= 60);
        Assert.EndsWith("…", c);
        Assert.DoesNotContain("  ", c);
        // The prompt's own quotes stay the only curly ones.
        Assert.DoesNotContain("“", Handoff.Clip("say “hi”", 50));
    }

    [Fact]
    public void ItGoesToAnyOtherAgentPromptTakersFirst()
    {
        var t = Handoff.Targets(Row(), Agent.All);
        Assert.DoesNotContain(t, a => a.Id == "claude");
        var firstNo = t.FindIndex(a => !a.TakesPrompt);
        if (firstNo >= 0)
        {
            Assert.All(t.Take(firstNo), a => Assert.True(a.TakesPrompt));
            Assert.All(t.Skip(firstNo), a => Assert.False(a.TakesPrompt));
        }
    }

    [Fact]
    public void ACloudSessionHasNothingToCarryHere()
    {
        Assert.False(Handoff.CanHandOff(Row(entrypoint: "cloud"), _ => true));
        Assert.False(Handoff.CanHandOff(Row(cwd: "C:\\nonexistent"), _ => false));
        Assert.False(Handoff.CanHandOff(Row(cwd: ""), _ => true));
        Assert.True(Handoff.CanHandOff(Row(), _ => true));
    }

    [Fact]
    public void TheFillIsTheSameProjectAndTheChosenAgent()
    {
        var s = Row();
        var f = Handoff.Fill(s, Agent.ById("codex"));
        Assert.Equal(s.Cwd, f.Cwd);
        Assert.Equal("codex", f.Agent);
        Assert.Equal(Handoff.Prompt(s), f.Prompt);
    }

    [Fact]
    public void TheMenuHasAHeaderEachTargetAndTheCopyRow()
    {
        var launchable = new[] { Agent.ById("claude"), Agent.ById("codex"), Agent.ById("copilot") };
        var items = Handoff.Menu(Row(), launchable, _ => true);
        Assert.True(items[0].IsHeader);
        Assert.Equal("Continue in", items[0].Title);
        Assert.Equal(new[] { "codex", "copilot" }, items.Where(i => i.Agent is not null).Select(i => i.Agent!.Id));
        Assert.True(items[^1].IsCopy);
        Assert.Contains("runs out ~in 20 min", Handoff.Menu(Row(), launchable, _ => true, "in 20 min")[0].Title);
        Assert.Empty(Handoff.Menu(Row(entrypoint: "cloud"), launchable, _ => true));
        Assert.Empty(Handoff.Menu(Row(), new[] { Agent.ById("claude") }, _ => true));
    }

    [Fact]
    public void ProvidersAreTheQuotasUsageNames()
    {
        Assert.Equal("Claude", Handoff.Provider("claude"));
        Assert.Equal("Codex", Handoff.Provider("codex"));
        Assert.Null(Handoff.Provider("gemini"));
    }

    [Fact]
    public void RunningOutOnlyWhenTheForecastIsUnderHalfAnHour()
    {
        var s = Row();
        var now = DateTimeOffset.FromUnixTimeSeconds(2_000_000_000);
        var w = new UsageWindow("5h", 90, now.AddSeconds(7_200));
        var readings = new[] { new UsageCenter.Reading("Claude", "", windows: new[] { w }) };
        var soon = new UsagePace.Forecast(now.AddSeconds(1_200), 30);
        var later = new UsagePace.Forecast(now.AddSeconds(4_000), 9);
        Assert.Equal(soon, Handoff.RunningOut(s, readings, (_, _) => soon, now));
        Assert.Null(Handoff.RunningOut(s, readings, (_, _) => later, now));
        // Another provider's quota is not this session's.
        var codex = new[] { new UsageCenter.Reading("Codex", "", windows: new[] { w }) };
        Assert.Null(Handoff.RunningOut(s, codex, (_, _) => soon, now));
        // Nor is a cloud run's, or a row that is only a guess.
        Assert.Null(Handoff.RunningOut(Row(entrypoint: "cloud"), readings, (_, _) => soon, now));
        Assert.Null(Handoff.RunningOut(s with { Decayed = true }, readings, (_, _) => soon, now));
    }
}
