using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentBar.Core.Ledger;
using AgentBar.Core.Requests;
using AgentBar.Core.Rules;

namespace AgentBar.Core.Tests.Rules;

/// The rule halves of the macOS repository's shared fixtures (`Tests/Fixtures/`):
/// which rule speaks for a request and why an approval would not be given
/// (`rule-matching`), and whether a rules file is in force (`rules-file`). The same
/// JSON is read by the Swift app and the CLI, so this port cannot drift from either.
public class RuleFixtureTests : IDisposable
{
    private readonly TempDir _dir = new("agentbar-fixture");
    public void Dispose() => _dir.Dispose();

    /// A case without `request` is a Bash request built from `command`, `cwd` and
    /// `agent` — the same expansion the CLI half makes.
    private static JsonObject RequestOf(JsonElement c)
    {
        if (c.TryGetProperty("request", out var r) && r.ValueKind == JsonValueKind.Object)
            return (JsonObject)JsonNode.Parse(r.GetRawText())!;
        string Str(string key, string fallback) =>
            c.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : fallback;
        return new JsonObject
        {
            ["agent"] = Str("agent", "claude"), ["toolName"] = "Bash", ["cwd"] = Str("cwd", "/work/proj"),
            ["context"] = new JsonObject { ["kind"] = "bash", ["command"] = Str("command", "") },
        };
    }

    /// The request file's bytes: `requestText` exactly when the case has one (the only
    /// way to put a character the reader drops in front of it), otherwise serialised.
    private static ApprovalRequest ApprovalOf(JsonElement c)
    {
        var bytes = c.TryGetProperty("requestText", out var t) && t.ValueKind == JsonValueKind.String
            ? Encoding.UTF8.GetBytes(R.Raw(t.GetString()!))
            : Encoding.UTF8.GetBytes(RequestOf(c).ToJsonString());
        return ApprovalRequest.FromBytes("req.json", bytes) ?? throw new InvalidOperationException("request does not decode");
    }

    private static string? Opt(JsonElement o, string key) =>
        o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    [Fact]
    public void RuleMatchingAgreesWithTheFixture()
    {
        var fixture = R.Fixture("rule-matching");
        var classes = fixture.GetProperty("refusals").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);

        // Every rule set is a file the app would apply, or the cases prove nothing.
        var rulesets = new Dictionary<string, IReadOnlyList<RulesStore.Rule>>();
        foreach (var set in fixture.GetProperty("rulesets").EnumerateObject())
        {
            var path = Path.Combine(_dir.Path, set.Name + ".json");
            File.WriteAllText(path, $"{{\"v\":1,\"rules\":{set.Value.GetRawText()}}}");
            var load = RulesStore.LoadFile(path);
            Assert.True(load is RulesStore.Load.Rules, $"rule set {set.Name} does not load: {load}");
            rulesets[set.Name] = load.RuleList;
        }

        string? RefusalClass(string? reason)
        {
            if (reason is null) return null;
            const string tail = "` is never approved by a rule";
            if (reason.StartsWith('`') && reason.EndsWith(tail, StringComparison.Ordinal))
                return "never:" + new string(reason.Skip(1).TakeWhile(ch => ch != '`').ToArray());
            return classes.FirstOrDefault(kv => reason.StartsWith(kv.Value, StringComparison.Ordinal)).Key
                   ?? $"unclassified: {reason}";
        }

        var all = fixture.GetProperty("cases").EnumerateArray().ToList();
        Assert.True(all.Count > 60);
        var failures = new List<string>();
        foreach (var c in all)
        {
            var name = Opt(c, "name") ?? "?";
            var expect = c.GetProperty("expect");
            var rules = rulesets[Opt(c, "rules") ?? ""];
            var req = ApprovalOf(c);

            var shape = DecisionLedger.Shape(req);
            if (shape != Opt(expect, "shape")) failures.Add($"{name}: shape {shape} != {Opt(expect, "shape")}");
            var verdict = RuleEngine.VerdictFor(req, req.Cwd, rules);
            var answers = verdict?.Rule.Answers == true;
            var answer = answers ? verdict!.Behavior : "none";
            if (answer != Opt(expect, "answer")) failures.Add($"{name}: answer {answer} != {Opt(expect, "answer")}");
            var would = answers ? null : verdict?.Behavior;
            if (would != Opt(expect, "would")) failures.Add($"{name}: would {would} != {Opt(expect, "would")}");
            if (verdict?.Rule.Id != Opt(expect, "rule")) failures.Add($"{name}: rule {verdict?.Rule.Id} != {Opt(expect, "rule")}");
            var refusal = RefusalClass(RuleEngine.Refusal(req, req.Cwd));
            if (refusal != Opt(expect, "refusal")) failures.Add($"{name}: refusal {refusal} != {Opt(expect, "refusal")}");
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [Fact]
    public void RulesFileReadingAgreesWithTheFixture()
    {
        var fixture = R.Fixture("rules-file");
        var classes = fixture.GetProperty("classes").EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.GetProperty("swift").GetString()!);
        var failures = new List<string>();
        var i = 0;
        foreach (var c in fixture.GetProperty("cases").EnumerateArray())
        {
            var name = Opt(c, "name") ?? "?";
            var expect = c.GetProperty("expect");
            var path = Path.Combine(_dir.Path, $"rules-{i++}.json");
            if (Opt(c, "file") is { } text) File.WriteAllBytes(path, Encoding.UTF8.GetBytes(R.Raw(text)));
            var load = RulesStore.LoadFile(path);
            switch (Opt(expect, "state"), load)
            {
                case ("none", RulesStore.Load.NoFile):
                    break;
                case ("rules", RulesStore.Load.Rules rules):
                    var ids = expect.GetProperty("ids").EnumerateArray().Select(x => x.GetString()).ToList();
                    if (!rules.List.Select(r => r.Id).SequenceEqual(ids)) failures.Add($"{name}: ids");
                    break;
                case ("invalid", RulesStore.Load.Invalid invalid):
                    var cls = Opt(expect, "class") ?? "";
                    if (!classes.TryGetValue(cls, out var needle)) failures.Add($"{name}: unknown class {cls}");
                    else if (!invalid.Why.Contains(needle, StringComparison.Ordinal))
                        failures.Add($"{name}: expected {cls}, got “{invalid.Why}”");
                    break;
                default:
                    failures.Add($"{name}: expected {Opt(expect, "state")}, got {load}");
                    break;
            }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }
}
