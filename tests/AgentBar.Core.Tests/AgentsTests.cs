using AgentBar.Core.Agents;

namespace AgentBar.Core.Tests;

/// `docs/protocol.md` lets any tool write a row under any id. Before generic agents an
/// id AgentBar did not know resolved to `Agent.All[0]`, so an `aider` row wore Claude's
/// crab, colour, verbs and open action. These pin what a stranger gets instead, and that
/// the agents AgentBar ships with are untouched by it.
public class AgentsTests
{
    [Fact]
    public void EveryKnownIdIsStillItself()
    {
        foreach (var agent in Agent.All)
        {
            var got = Agent.ById(agent.Id, "Something Else");
            Assert.Equal(agent.Id, got.Id);
            Assert.Equal(agent.Name, got.Name);   // a known agent ignores agent_name
            Assert.Same(agent.ApproveKeys, got.ApproveKeys);
        }
    }

    /// A row with no `agent` key is Claude Code's — its hooks predate the field.
    [Fact]
    public void NoIdIsClaude() => Assert.Equal("claude", Agent.ById("").Id);

    [Fact]
    public void AnUnknownIdIsAGenericAgentOfItsOwn()
    {
        var a = Agent.ById("aider");
        Assert.Equal("aider", a.Id);
        Assert.Equal("Aider", a.Name);
        Assert.Equal("My Agent", Agent.ById("my-agent").Name);
        Assert.Equal("Robo", Agent.ById("my-agent", "Robo").Name);
        Assert.Equal(ArtworkKind.Monogram, a.Artwork.Kind);
        Assert.Equal("A", a.Artwork.Letter);
        Assert.Equal("R", Agent.ById("x", "robo").Artwork.Letter);
        Assert.Equal("?", Agent.MonogramLetter("--"));
    }

    /// The things a stranger must never get: keys to type into its terminal, a command
    /// to start it, a place in the launcher.
    [Fact]
    public void AGenericAgentPromisesNothingItCannotKeep()
    {
        var a = Agent.ById("aider");
        Assert.Null(a.ApproveKeys);
        Assert.Null(a.Cli);
        Assert.False(a.TakesPrompt);
        Assert.Equal(AgentOpenKind.Terminal, a.Open.Kind);
        Assert.DoesNotContain(Agent.All, x => x.Id == "aider");
    }

    /// Same id, same colour, on every launch — FNV over the bytes, not the per-process
    /// seeded `GetHashCode`. Different ids mostly differ.
    [Fact]
    public void TheBrandIsStableAndMuted()
    {
        var one = Agent.ById("aider").Brand;
        var two = Agent.ById("aider", "Other").Brand;
        Assert.Equal(one, two);
        Assert.Equal(0xFFu, Argb.A(one));
        var hues = new[] { "aider", "goose", "amp", "cline", "roo" }.Select(Agent.HueDegrees).ToHashSet();
        Assert.True(hues.Count > 1);
        // Readable on the island without the dark-lift kicking in.
        var (_, s, v) = Argb.ToHsv(one);
        Assert.True(v >= 0.55, $"brightness {v}");
        Assert.True(s < 0.6, $"saturation {s}");
        // The hue really is the hash's.
        Assert.InRange(Math.Abs(Argb.ToHsv(one).H * 360 - Agent.HueDegrees("aider")), 0, 2.5);
    }

    /// FNV-1a 32 over UTF-8, as the macOS app computes it.
    [Fact]
    public void TheHashIsFnv1a()
    {
        // FNV-1a("a") = 0xE40C292C.
        Assert.Equal(0xE40C292Cu % 360, Agent.HueDegrees("a"));
    }

    [Fact]
    public void TheShippedAgentsAreTheMacOnes()
    {
        Assert.Equal(new[] { "claude", "codex", "copilot", "antigravity", "cursor", "gemini", "qwen", "opencode", "devin" },
                     Agent.All.Select(a => a.Id));
        Assert.Equal(0xFFD97757u, Agent.ById("claude").Brand);
        Assert.True(Agent.ById("cursor").UsesLabelColor);
        Assert.True(Agent.ById("opencode").UsesLabelColor);
        Assert.False(Agent.ById("gemini").UsesLabelColor);
        // Return, and "y" then Return — as Windows virtual keys.
        Assert.Equal(new ushort[] { 0x0D }, Agent.ById("codex").ApproveKeys);
        Assert.Equal(new ushort[] { 0x59, 0x0D }, Agent.ById("copilot").ApproveKeys);
        Assert.Equal(new ushort[] { 0x0D }, Agent.ById("antigravity").ApproveKeys);
        Assert.Null(Agent.ById("claude").ApproveKeys);
        Assert.Equal(AgentOpenKind.Url, Agent.ById("devin").Open.Kind);
        Assert.Equal(AgentOpenKind.App, Agent.ById("claude").Open.Kind);
        Assert.Equal(ArtworkKind.Clawd, Agent.ById("claude").Artwork.Kind);
        Assert.Equal(12.5, Agent.ById("claude").Artwork.Fps);
    }
}
