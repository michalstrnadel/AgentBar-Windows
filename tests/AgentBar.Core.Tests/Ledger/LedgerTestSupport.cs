using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using AgentBar.Core.Ledger;
using AgentBar.Core.Requests;

namespace AgentBar.Core.Tests.Ledger;

/// Requests and rows for the ledger tests, built through the real decoders.
internal static class L
{
    public const double Noon = 1_789_646_400;

    public static ApprovalRequest Request(string tool = "Bash", string? command = "git status",
                                          string input = "{}", string display = "Bash: git status",
                                          string? filePath = null, double ts = Noon - 30,
                                          string cwd = "", string sessionId = "s1")
    {
        var context = command is null ? "null" : $"{{\"kind\":\"bash\",\"command\":{Q(command)}}}";
        var path = filePath is null ? "" : $"\"filePath\":{Q(filePath)},";
        var cwdField = cwd.Length == 0 ? "" : $"\"cwd\":{Q(cwd)},";
        var json = $"{{\"sessionId\":{Q(sessionId)},\"agent\":\"claude\",\"toolName\":{Q(tool)},\"display\":{Q(display)},{path}{cwdField}"
                   + $"\"toolInputPretty\":{Q(input)},\"context\":{context},\"pid\":1,\"hookPid\":2,\"ts\":{(long)ts}}}";
        return ApprovalRequest.FromBytes("req.json", Encoding.UTF8.GetBytes(json))!;
    }

    public static string Q(string s) => JsonSerializer.Serialize(s);

    public static DecisionLedger.Record Row(string decision, string shape = "bash:git push", string cwd = "/repo",
                                           double ts = 0, double waited = 0, string via = "", string rule = "",
                                           string would = "") =>
        new() { Decision = decision, Shape = shape, Cwd = cwd, Ts = ts, Waited = waited, Via = via, Rule = rule, Would = would };

    /// `tests/AgentBar.Core.Tests/Fixtures/<name>/<file>`, found from this file.
    public static string FixturePath(string name, string file = "cases.json", [CallerFilePath] string here = "") =>
        Path.Combine(Path.GetDirectoryName(here)!, "..", "Fixtures", name, file);

    public static JsonElement Fixture(string name, [CallerFilePath] string here = "")
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(FixturePath(name, "cases.json", here)));
        return doc.RootElement.Clone();
    }

    public static void AppendText(string path, string text)
    {
        using var fs = new FileStream(path, FileMode.Append, FileAccess.Write);
        var b = Encoding.UTF8.GetBytes(text);
        fs.Write(b, 0, b.Length);
    }

    public static string[] FileLines(string path) =>
        File.ReadAllText(path).Split('\n', StringSplitOptions.RemoveEmptyEntries);

    /// A seal that can never find a key: rows go in linked, unsealed.
    public static LedgerSeal NoKey() => new(new UnavailableLedgerKeyStore("test"));
}
