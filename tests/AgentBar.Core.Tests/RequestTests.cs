using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentBar.Core.Requests;

namespace AgentBar.Core.Tests;

/// One request file, read the way every frontend must read it.
public class ApprovalRequestTests
{
    private static ApprovalRequest Req(string json, string name = "s-p.json") =>
        ApprovalRequest.FromBytes(name, Encoding.UTF8.GetBytes(json))!;

    private static ApprovalRequest Req(object o) => Req(T.Json(o));

    [Fact]
    public void TheProtocolsExampleReads()
    {
        var r = Req("""
            {"sessionId":"abc-123","agent":"claude","toolName":"Bash","display":"Bash: git push origin main",
             "toolInputPretty":"{ }","cwd":"/Users/me/AgentBar","filePath":"x.swift",
             "context":{"kind":"bash","command":"git push origin main","description":"Push\nthe  branch"},
             "ruleSuggestion":{"type":"addRules","rules":[{"toolName":"Bash","ruleContent":"git push:*"}]},
             "pid":12345,"hookPid":12399,"ts":1784844796}
            """);
        Assert.Equal("s-p.json", r.FileName);
        Assert.Equal("abc-123", r.SessionId);
        Assert.Equal("Bash: git push origin main", r.Display);
        Assert.Equal("/Users/me/AgentBar", r.Cwd);
        Assert.Equal("x.swift", r.FilePath);
        Assert.Equal(new ApprovalContext.Bash("git push origin main"), r.Context);
        Assert.Equal("Push the branch", r.Intent);
        Assert.Equal("Bash(git push:*)", r.RuleDescription);
        Assert.Equal("Bash(git push:*)", r.RuleMenuTitle);
        Assert.Equal((12345, 12399, 1784844796.0), (r.Pid, r.HookPid, r.Ts));
        Assert.Equal("1784844796:12399", r.Identity);
        Assert.False(r.DroppedInvisible);
        Assert.Null(r.Subagent);
        Assert.Equal("Claude", r.Agent.Name);
    }

    [Fact]
    public void MissingFieldsFallBackAndJunkIsNoRequest()
    {
        var r = Req(new { toolName = "Read" });
        Assert.Equal("claude", r.AgentId);
        Assert.Equal("Read", r.Display);
        Assert.Equal("request", Req(new { }).Display);
        Assert.Null(r.RuleSuggestion);
        Assert.Null(r.RuleDescription);
        Assert.Null(ApprovalRequest.FromBytes("x.json", Encoding.UTF8.GetBytes("[1]")));
        Assert.Null(ApprovalRequest.FromBytes("x.json", Encoding.UTF8.GetBytes("{\"tool")));
        Assert.Equal(0, Req(new { pid = -5, hookPid = 99999999999L }).Pid);
        Assert.Equal(0, Req(new { hookPid = 99999999999L }).HookPid);
    }

    [Fact]
    public void EveryContextKindDecodes()
    {
        var diff = Req(new
        {
            context = new { kind = "diff", old = "a", @new = "b", more = 6, all = true,
                rest = new[] { new { old = "1", @new = "2" }, new { old = "3", @new = "4" }, new { old = "5", @new = "6" }, new { old = "7", @new = "8" }, new { old = "9", @new = "0" } } },
        }).Context as ApprovalContext.Diff;
        Assert.NotNull(diff);
        Assert.Equal(("a", "b", 6, true, 4), (diff!.Old, diff.New, diff.More, diff.All, diff.Rest.Count));

        var write = Req(new { context = new { kind = "write", preview = "x", lines = 42, exists = true, oldLines = 120 } }).Context as ApprovalContext.Write;
        Assert.Equal("replaces 120 lines with 42", write!.Target!.Text);
        Assert.Equal("new file · 1 line", new ApprovalContext.WriteTarget(false, null, 1).Text);
        Assert.Equal("overwrites the file · 2 lines", new ApprovalContext.WriteTarget(true, null, 2).Text);
        Assert.Equal("3 lines", new ApprovalContext.WriteTarget(null, null, 3).Text);
        Assert.Null((Req(new { context = new { kind = "write", preview = "x" } }).Context as ApprovalContext.Write)!.Target);

        var q = Req(new
        {
            toolName = "AskUserQuestion",
            context = new { kind = "question", questions = new object[]
            {
                new { question = "Which auth?", header = "Auth", multiSelect = false,
                      options = new object[] { new { label = "JWT", description = "Stateless" }, new { label = "", description = "dropped" } } },
                new { question = "", options = new[] { new { label = "x" } } },        // no question: out
                new { question = "No options?", options = Array.Empty<object>() },     // no options: out
            } },
        });
        var item = Assert.Single(q.Questions!);
        Assert.Equal("JWT", Assert.Single(item.Options).Label);
        Assert.Null(Req(new { context = new { kind = "question", questions = Array.Empty<object>() } }).Context);

        var plan = Req(new { toolName = "ExitPlanMode", context = new { kind = "plan", plan = "# Plan" } });
        Assert.True(plan.IsPlanRequest);
        Assert.Equal("# Plan", plan.PlanText);
        // A plan whose text failed to decode is still a plan request: Allow must not lie.
        Assert.True(Req(new { toolName = "ExitPlanMode", context = new { kind = "plan", plan = "" } }).IsPlanRequest);
        Assert.Null(Req(new { context = new { kind = "mystery" } }).Context);
    }

    [Fact]
    public void ASubagentsRequestNamesIt()
    {
        Assert.Equal("code-reviewer", Req(new { agentId = "a-1", agentType = "code-reviewer" }).Subagent);
        Assert.Equal("subagent", Req(new { agentId = "a-1" }).Subagent);
        // `claude --agent x`: the main thread carries agent_type and no agent_id.
        Assert.Null(Req(new { agentType = "planner" }).Subagent);
    }

    /// A string that starts with U+FEFF is one the macOS reader shortens: no rule may
    /// approve from such a file, raw or escaped.
    [Fact]
    public void ALeadingByteOrderMarkInAStringIsFlagged()
    {
        Assert.True(Req("{\"context\":{\"kind\":\"bash\",\"command\":\"﻿git status\"}}").DroppedInvisible);
        Assert.True(Req("{\"context\":{\"kind\":\"bash\",\"command\":\"\\uFEFFgit status\"}}").DroppedInvisible);
        Assert.True(Req("{\"context\":{\"kind\":\"bash\",\"command\":\"\\ufeffgit status\"}}").DroppedInvisible);
        Assert.False(Req("{\"context\":{\"kind\":\"bash\",\"command\":\"git ﻿status\"}}").DroppedInvisible);
    }

    [Fact]
    public void ARuleWithoutTheUsualShapeIsShownAsItsJson()
    {
        Assert.Equal("Bash(ls:*)", Req(new { ruleSuggestion = new { rule = "Bash(ls:*)" } }).RuleDescription);
        Assert.Equal("{\"x\":1}", Req(new { ruleSuggestion = new { x = 1 } }).RuleDescription);
        var longRule = Req(new { ruleSuggestion = new { rule = new string('r', 60) } });
        Assert.Equal(new string('r', 47) + "…", longRule.RuleMenuTitle);
    }

    [Fact]
    public void OneLineFoldsBlanks() => Assert.Equal("a b c", ApprovalRequest.OneLine("  a\n\tb   c \r\n"));
}

/// The requests.d watcher: dead hooks and expired waits pruned, orphaned answers swept,
/// rule-answered requests never shown, and a replaced request seen as new.
public class RequestStoreTests : IDisposable
{
    private readonly TempDir _root = new("agentbar-requests");
    private string Requests => _root.Sub("requests.d");
    private string Answers => _root.Sub("answers.d");
    public void Dispose() => _root.Dispose();

    private RequestStore Store(Func<int, bool>? alive = null) =>
        new(Requests, Answers, new FixedProbe(alive ?? (_ => true)));

    private void Request(string name, int hookPid, double ts, string session = "s") =>
        T.WriteJson(Requests, name, new { sessionId = session, agent = "claude", toolName = "Bash", display = "Bash: ls", pid = 1, hookPid, ts });

    [Fact]
    public void ADeadHookOrAnExpiredWaitIsPruned()
    {
        var now = T.Now;
        Request("dead.json", 4242, now);
        Request("old.json", 7, now - 700);
        Request("live.json", 7, now);
        var s = Store(pid => pid != 4242);
        s.Refresh();
        Assert.Equal(new[] { "live.json" }, s.Requests.Select(r => r.FileName));
        Assert.False(File.Exists(Path.Combine(Requests, "dead.json")));
        Assert.False(File.Exists(Path.Combine(Requests, "old.json")));
    }

    [Fact]
    public void NewestFirstAndOrphanAnswersSweptAfterAMinute()
    {
        var now = T.Now;
        Request("a.json", 7, now - 10);
        Request("b.json", 8, now);
        File.WriteAllText(Path.Combine(Answers, "a.json"), "{}");          // its request is live: kept
        File.WriteAllText(Path.Combine(Answers, "gone.json"), "{}");
        File.SetLastWriteTimeUtc(Path.Combine(Answers, "gone.json"), DateTime.UtcNow.AddMinutes(-2));
        File.WriteAllText(Path.Combine(Answers, "fresh.json"), "{}");      // not yet a minute: kept
        var s = Store();
        s.Refresh();
        Assert.Equal(new[] { "b.json", "a.json" }, s.Requests.Select(r => r.FileName));
        Assert.True(File.Exists(Path.Combine(Answers, "a.json")));
        Assert.False(File.Exists(Path.Combine(Answers, "gone.json")));
        Assert.True(File.Exists(Path.Combine(Answers, "fresh.json")));
    }

    /// A request a rule answered is never shown — and still counts as live for the
    /// rule's own memory.
    [Fact]
    public void ARequestAnsweredElsewhereIsNotPublished()
    {
        var now = T.Now;
        Request("ruled.json", 7, now, session: "ruled");
        Request("mine.json", 8, now);
        IReadOnlySet<string>? live = null;
        var s = Store();
        s.AnsweredElsewhere = r => r.SessionId == "ruled";
        s.LiveIdentities = ids => live = ids;
        s.Refresh();
        Assert.Equal(new[] { "mine.json" }, s.Requests.Select(r => r.FileName));
        Assert.Equal(2, live!.Count);
    }

    /// A request replaced under the same name by another hook is a different request.
    [Fact]
    public void AReplacementUnderTheSameNameIsAChange()
    {
        var now = Math.Floor(T.Now);
        Request("r.json", 7, now);
        var s = Store();
        var changes = 0;
        s.Changed += _ => changes++;
        s.Refresh();
        s.Refresh();
        Assert.Equal(1, changes);
        Request("r.json", 8, now);   // same name, same second, another hook
        s.Refresh();
        Assert.Equal(2, changes);
        Assert.Equal(8, s.Requests.Single().HookPid);
    }

    [Fact]
    public void PendingOnDiskTouchesNothing()
    {
        var now = T.Now;
        Request("a.json", 7, now);
        Request("old.json", 7, now - 700);
        Assert.Equal(1, RequestStore.PendingOnDisk(Requests, FixedProbe.AllAlive));
        Assert.True(File.Exists(Path.Combine(Requests, "old.json")));
    }

    [Fact]
    public void TheFoldersAreTheUsersAlone()
    {
        var dir = Path.Combine(_root.Path, "private");
        RequestStore.EnsurePrivateDirectory(dir);
        Assert.True(Directory.Exists(dir));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(dir));
    }
}

/// What reaches the hook: the verb, the hook it is meant for, and a note only on a deny.
public class AnswerWriterTests : IDisposable
{
    private readonly TempDir _root = new("agentbar-answers");
    private string Answers => Path.Combine(_root.Path, "answers.d");
    public void Dispose() => _root.Dispose();

    private static ApprovalRequest Req(int hookPid = 12399) =>
        ApprovalRequest.FromBytes("s-p.json", Encoding.UTF8.GetBytes(T.Json(new
        {
            sessionId = "s", hookPid, ruleSuggestion = new { type = "addRules", rules = new[] { new { toolName = "Bash", ruleContent = "ls:*" } } },
        })))!;

    private JsonElement Read() => T.El(File.ReadAllText(Path.Combine(Answers, "s-p.json")));

    [Fact]
    public void AnAllowNamesItsHook()
    {
        Assert.True(AnswerWriter.Write("allow", Req(), answersDir: Answers));
        var a = Read();
        Assert.Equal("allow", a.GetProperty("behavior").GetString());
        Assert.Equal(12399, a.GetProperty("hookPid").GetInt32());
        Assert.False(a.TryGetProperty("rule", out _));
        Assert.Empty(Directory.GetFiles(Answers, "*.tmp"));
    }

    [Fact]
    public void AlwaysEchoesTheSuggestionVerbatim()
    {
        var req = Req();
        Assert.True(AnswerWriter.Write("always", req, req.RuleSuggestion, answersDir: Answers));
        var rule = Read().GetProperty("rule");
        Assert.True(JsonNode.DeepEquals(req.RuleSuggestion, JsonNode.Parse(rule.GetRawText())));
    }

    [Fact]
    public void ANoteRidesOnlyOnADeny()
    {
        AnswerWriter.Write("deny", Req(), message: "  use pnpm\nhere ", answersDir: Answers);
        Assert.Equal("use pnpm here", Read().GetProperty("message").GetString());
        AnswerWriter.Write("allow", Req(), message: "smuggled", answersDir: Answers);
        Assert.False(Read().TryGetProperty("message", out _));
        AnswerWriter.Write("deny", Req(), message: "   ", answersDir: Answers);
        Assert.False(Read().TryGetProperty("message", out _));
    }

    [Fact]
    public void AnAnswerCarriesTheLabelsAndAnOldHookGetsNoPid()
    {
        Assert.True(AnswerWriter.WriteAnswer(new[] { new[] { "JWT" }, new[] { "a", "b" } }, Req(0), Answers));
        var a = Read();
        Assert.Equal("answer", a.GetProperty("behavior").GetString());
        Assert.Equal("[[\"JWT\"],[\"a\",\"b\"]]", a.GetProperty("answers").GetRawText());
        Assert.False(a.TryGetProperty("hookPid", out _));
    }

    [Fact]
    public void AnAnswerThatCannotLandSaysSo()
    {
        // The folder is a file: nothing can be written under it.
        var blocked = Path.Combine(_root.Path, "file");
        File.WriteAllText(blocked, "x");
        Assert.False(AnswerWriter.Write("allow", Req(), answersDir: blocked));
    }
}

/// A note typed next to Deny goes to the agent as the denial's reason: one line,
/// trimmed, capped.
public class DenyNoteTests
{
    [Fact]
    public void NothingWorthSendingIsNoNote()
    {
        Assert.Null(DenyNote.Clean(null));
        Assert.Null(DenyNote.Clean(""));
        Assert.Null(DenyNote.Clean("  \n\t "));
    }

    [Fact]
    public void ANoteIsFlattenedToOneLine()
    {
        Assert.Equal("use pnpm here, not npm", DenyNote.Clean("  use pnpm\nhere,\t\tnot npm  "));
        Assert.Equal("a b", DenyNote.Clean("a\u0007b"));
    }

    [Fact]
    public void ALongNoteIsCapped()
    {
        var outp = DenyNote.Clean(new string('x', 2000))!;
        Assert.Equal(DenyNote.MaxLength, outp.Length);
        Assert.EndsWith("…", outp);
    }
}

/// Half a surrogate pair (`"\ud800"`) throws from inside the JSON reader. Any hook, tool
/// or person can write one, and one bad file must not take the poll down with it.
public class LoneSurrogateTests
{
    [Theory]
    [InlineData("""{"sessionId":"s","toolName":"Bash","display":"Bash: \ud800"}""")]
    [InlineData("""{"sessionId":"\udc00","toolName":"Bash"}""")]
    [InlineData("""{"sessionId":"s","toolName":"Bash","context":{"kind":"bash","command":"rm \ud800"}}""")]
    public void ARequestWithALoneSurrogateIsNoRequestRatherThanAThrow(string json)
    {
        var r = ApprovalRequest.FromBytes("s-p.json", Encoding.UTF8.GetBytes(json));
        Assert.Null(r);
    }

    [Fact]
    public void AGoodRequestBesideABadOneStillReads()
    {
        var dir = Path.Combine(Path.GetTempPath(), "agentbar-surrogate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "bad-p.json"), """{"sessionId":"\ud800","toolName":"Bash"}""");
            File.WriteAllText(Path.Combine(dir, "good-p.json"), """{"sessionId":"good","toolName":"Bash"}""");
            var read = Directory.GetFiles(dir).Select(ApprovalRequest.FromFile).OfType<ApprovalRequest>().ToList();
            Assert.Equal("good", Assert.Single(read).SessionId);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void ASessionRowWithALoneSurrogateIsNoRowRatherThanAThrow()
    {
        var path = Path.Combine(Path.GetTempPath(), "agentbar-surrogate-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, """{"agent":"claude","state":"working","label":"\ud800","ts":1784844796}""");
        try { Assert.Null(Core.Sessions.Session.FromFile(path)); }
        finally { File.Delete(path); }
    }
}
