using System.Text;
using System.Text.Json;
using AgentBar.Core.Ledger;

namespace AgentBar.Core.Tests.Ledger;

/// The ledger's half of the shared fixtures (`Tests/Fixtures/` in the macOS repository,
/// copied here byte for byte): the macOS app, the Linux CLI and this port read the same
/// cases, so the three cannot drift apart without one suite going red. A new case goes
/// into the fixture, never into one side's test.
public sealed class LedgerFixtureTests
{
    private static IEnumerable<JsonElement> Cases(JsonElement f) => f.GetProperty("cases").EnumerateArray();

    /// The shape of a call Claude Code decided itself.
    [Fact]
    public void AClaudeCodeDecisionHasTheShapeTheFixtureSays()
    {
        var cases = Cases(L.Fixture("tool-shape")).ToList();
        Assert.True(cases.Count >= 15);
        foreach (var c in cases)
        {
            var name = c.GetProperty("name").GetString();
            var input = c.TryGetProperty("input", out var i) ? i : JsonDocument.Parse("{}").RootElement;
            var shape = DecisionLedger.Shape(c.GetProperty("tool").GetString() ?? "", input);
            Assert.True(shape == c.GetProperty("shape").GetString(), $"{name}: got {shape}");
        }
    }

    /// Every chain checked without the key, line by line, as the CLI gets it — and
    /// with the key, the seals the fixture's own generator made, so a seal written by
    /// one language verifies in another.
    [Fact]
    public void LedgerChainsAgreeWithTheFixture()
    {
        var f = L.Fixture("ledger-chain");
        var key = Convert.FromHexString(f.GetProperty("key").GetString()!);
        var cases = Cases(f).ToList();
        Assert.True(cases.Count >= 12);
        foreach (var c in cases)
        {
            var name = c.GetProperty("name").GetString();
            var lines = c.GetProperty("lines").EnumerateArray().Select(l => l.GetString()!);
            var data = Encoding.UTF8.GetBytes(string.Concat(lines.Select(l => l + "\n")));
            foreach (var (expect, k) in new[] { (c.GetProperty("noKey"), (byte[]?)null), (c.GetProperty("withKey"), key) })
            {
                var which = k is null ? "without the key" : "with the key";
                var r = LedgerVerify.Verify(data, k, null);
                Assert.True(r.Status.Raw() == expect.GetProperty("status").GetString(), $"{name}, {which}: status {r.Status.Raw()}");
                if (expect.TryGetProperty("line", out var line))
                    Assert.True(r.FirstBreak?.Line == line.GetInt32(), $"{name}, {which}: line {r.FirstBreak?.Line}");
            }
        }
    }
}
