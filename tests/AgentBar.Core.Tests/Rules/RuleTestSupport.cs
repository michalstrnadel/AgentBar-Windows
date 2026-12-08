using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using AgentBar.Core.Ledger;
using AgentBar.Core.Requests;
using AgentBar.Core.Rules;

namespace AgentBar.Core.Tests.Rules;

/// Requests and rules built the way the app gets them: a request through the real
/// decoder, never a hand-filled record, so a test sees the fields a hook would send.
internal static class R
{
    public const string Repo = "/Users/someone/Projects/AgentBar";

    public static string Quoted(string s) => JsonSerializer.Serialize(s);

    public static ApprovalRequest Request(string tool = "Bash", string? command = "git status", string input = "{}",
                                          string cwd = Repo, string agent = "claude", string? context = null)
    {
        var ctx = context ?? (command is null ? "null" : $"{{\"kind\":\"bash\",\"command\":{Quoted(command)}}}");
        var json = $"{{\"sessionId\":\"s1\",\"agent\":\"{agent}\",\"toolName\":\"{tool}\","
                 + $"\"display\":\"{tool}: test\",\"toolInputPretty\":{Quoted(input)},"
                 + $"\"cwd\":{Quoted(cwd)},\"context\":{ctx},\"pid\":1,\"hookPid\":2,\"ts\":1789646400}}";
        return ApprovalRequest.FromBytes("req.json", Encoding.UTF8.GetBytes(json))!;
    }

    public static RulesStore.Rule Allow(string shape, string cwd = Repo, string agent = "",
                                        RulesStore.Mode mode = RulesStore.Mode.On) =>
        new("r-allow", "allow", shape, cwd, agent, mode: mode);

    public static RulesStore.Rule Deny(string shape, string cwd = "", string agent = "") =>
        new("r-deny", "deny", shape, cwd, agent);

    /// `tests/AgentBar.Core.Tests/Fixtures/<name>/cases.json`, found from this folder.
    public static JsonElement Fixture(string name, [CallerFilePath] string file = "") =>
        T.El(File.ReadAllText(Path.Combine(Path.GetDirectoryName(file)!, "..", "Fixtures", name, "cases.json")));

    /// `$FEFF` is a U+FEFF that has to reach the file as it is (see the fixture's `about`).
    public static string Raw(string text) => text.Replace("$FEFF", "﻿");
}
