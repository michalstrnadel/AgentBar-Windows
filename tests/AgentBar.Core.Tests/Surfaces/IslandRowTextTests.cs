using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;

namespace AgentBar.Core.Tests.Surfaces;

public class IslandRowTextTests
{
    [Fact]
    public void HeroStatusSaysWhatItWants()
    {
        Assert.Equal(("needs approval", Palette.AmberDot, "Bash"), IslandRowText.HeroStatus(S.Make("a", SessionState.Permission, label: "Bash")));
        Assert.Equal("Claude asks", IslandRowText.HeroStatus(S.Make("a", SessionState.Question, label: "❓ Which?")).Head);
        Assert.Equal("Which?", IslandRowText.HeroStatus(S.Make("a", SessionState.Question, label: "❓ Which?")).Tail);
        Assert.Equal(("Bash", IslandRowText.WorkingBlue, "npm test"), IslandRowText.HeroStatus(S.Make("a", SessionState.Tool, label: "Bash: npm test")));
        Assert.Equal("Working…", IslandRowText.HeroStatus(S.Make("a", SessionState.Tool, label: ":")).Head);
        Assert.Equal("Done — click to jump", IslandRowText.HeroStatus(S.Make("a", SessionState.Done)).Head);
    }

    [Fact]
    public void CompactRowsKeepOnlyWhatWantsALook()
    {
        var s = S.Make("a", SessionState.Tool, entrypoint: "cloud") with { CostUsd = 1.5 };
        Assert.DoesNotContain(IslandRowText.Chips(s, compact: true, showModel: true, now: s.Ts), c => c.Text.StartsWith("$"));
        Assert.Contains(IslandRowText.Chips(s, compact: false, showModel: true, now: s.Ts), c => c.Text.StartsWith("$"));
        Assert.Contains(IslandRowText.Chips(s, compact: true, showModel: true, now: s.Ts), c => c.Text == "Cloud");
    }
}
