using System.Text.Json.Nodes;
using AgentBar.Core.Ledger;
using static AgentBar.Core.Tests.Ledger.L;

namespace AgentBar.Core.Tests.Ledger;

/// The ledger of what the human decided. Most of these are about the two things it
/// must never do: claim a decision it did not witness, and keep an argument it was
/// never asked to keep. Every test passes its own switch and file, so nothing here
/// shares a global with another test running in parallel.
public sealed class DecisionLedgerTests
{
    // MARK: - The shape repeats are counted by

    /// A multiplexer's verb is its second word. Collapsing `git push` into `git`
    /// would count a status and a force-push as the same decision.
    [Fact]
    public void MultiplexersKeepTheirVerb()
    {
        Assert.Equal("git push", DecisionLedger.Verb("git push origin main"));
        Assert.Equal("npm test", DecisionLedger.Verb("npm test"));
        Assert.Equal("docker compose", DecisionLedger.Verb("docker compose up -d"));
        Assert.Equal("ls", DecisionLedger.Verb("ls -la /tmp"));
        Assert.Equal("rg", DecisionLedger.Verb("/opt/homebrew/bin/rg pattern"));
    }

    /// The same command wearing a different hat is the same command.
    [Fact]
    public void LeadingNoiseIsStripped()
    {
        Assert.Equal("apt-get install", DecisionLedger.Verb("sudo apt-get install x"));
        Assert.Equal("npm run", DecisionLedger.Verb("FOO=bar npm run build"));
        Assert.Equal("git log", DecisionLedger.Verb("env GIT_PAGER=cat git log"));
    }

    /// What follows a pipe or a chain is consequence, not the decision — and
    /// `echo hi && rm -rf /` must never be counted as `echo`'s well-behaved twin.
    [Fact]
    public void OnlyTheFirstCommandOfAChainCounts()
    {
        Assert.Equal("cat", DecisionLedger.Verb("cat file | grep x"));
        Assert.Equal("make build", DecisionLedger.Verb("make build && make test"));
    }

    /// Arguments never repeat, and they are where a path, a URL or a secret would
    /// be. The shape must carry none of them.
    [Fact]
    public void TheShapeCarriesNoArguments()
    {
        var shape = DecisionLedger.Shape(Request(command: "curl -H 'Authorization: Bearer sk-abc' https://x"));
        Assert.Equal("bash:curl", shape);
        Assert.DoesNotContain("sk-abc", shape);
        Assert.DoesNotContain("https", shape);
    }

    /// An edit repeats by neighbourhood and file type, not by file name — and never
    /// by a full path, which is also somebody's home directory.
    [Fact]
    public void EditsCountByFolderAndExtension()
    {
        var r = Request(tool: "Edit", command: null,
                        input: """{"file_path":"/Users/me/AgentBar/Sources/AgentBar/Weight.swift"}""",
                        display: "Edit: Weight.swift");
        var shape = DecisionLedger.Shape(r);
        Assert.Equal("edit:AgentBar/*.swift", shape);
        Assert.DoesNotContain("/Users/me", shape);
    }

    /// Windows: a path with backslashes and a drive repeats the same way, and its
    /// shape carries neither the drive nor the profile folder.
    [Fact]
    public void AWindowsEditCountsByFolderAndExtension()
    {
        var r = Request(tool: "Edit", command: null,
                        input: """{"file_path":"C:\\Users\\me\\AgentBar\\src\\AgentBar\\Weight.cs"}""",
                        display: "Edit: Weight.cs");
        var shape = DecisionLedger.Shape(r);
        Assert.Equal("edit:AgentBar/*.cs", shape);
        Assert.DoesNotContain("Users", shape);
        Assert.DoesNotContain("C:", shape);
    }

    /// The hook cuts the tool input at 4 KB and a cut is not JSON, so a large edit
    /// used to lose its path and count as `tool:Edit`. The hook's own field keeps it.
    [Fact]
    public void ALargeEditKeepsItsShape()
    {
        var cut = """{"file_path":"/Users/me/AgentBar/Sources/AgentBar/Weight.swift","new_string":" """.TrimEnd()
                  + new string('x', 5000) + "\n…";
        var r = Request(tool: "Edit", command: null, input: cut, display: "Edit: Weight.swift",
                        filePath: "/Users/me/AgentBar/Sources/AgentBar/Weight.swift");
        Assert.Equal("edit:AgentBar/*.swift", DecisionLedger.Shape(r));
        // An older hook wrote no field; that request still falls back to parsing.
        var old = Request(tool: "Edit", command: null, input: cut, display: "Edit: Weight.swift");
        Assert.Equal("tool:Edit", DecisionLedger.Shape(old));
    }

    /// The macOS reader drops a string's first U+FEFF, so its shape never had one; this
    /// port reads it, and the shape drops it the same way. One inside the command stays.
    [Fact]
    public void ALeadingByteOrderMarkIsNotPartOfTheShape()
    {
        Assert.Equal("bash:git status", DecisionLedger.Shape(Request(command: "﻿git status")));
        Assert.Equal("bash:git﻿", DecisionLedger.Shape(Request(command: "git﻿ status")));
    }

    [Fact]
    public void AnythingElseCountsByTool()
    {
        var r = Request(tool: "WebFetch", command: null, input: "{}", display: "WebFetch: example.com");
        Assert.Equal("tool:WebFetch", DecisionLedger.Shape(r));
    }

    // MARK: - Counting

    [Fact]
    public void VerdictsAreCountedAndHandOffsAreNot()
    {
        var rows = new[] { Row("allow"), Row("always"), Row("deny"), Row("defer"), Row("answer") };
        var s = DecisionLedger.SummaryOf("bash:git push", "/repo", rows);
        Assert.Equal(2, s.Allowed);
        Assert.Equal(1, s.Denied);
        Assert.Equal(3, s.Total);   // defer is a hand-off, answer is a question
    }

    /// A command that is routine in one checkout can be the opposite in another.
    [Fact]
    public void CountsAreScopedToTheRepo()
    {
        var rows = new[] { Row("allow", cwd: "/repo"), Row("allow", cwd: "/repo"), Row("allow", cwd: "/elsewhere") };
        Assert.Equal(2, DecisionLedger.SummaryOf("bash:git push", "/repo", rows).Allowed);
        Assert.Equal(3, DecisionLedger.SummaryOf("bash:git push", "", rows).Allowed);
    }

    /// "Allowed 1× here" is the thing you just did, and saying it would be noise on
    /// every first-time prompt.
    [Fact]
    public void OneDecisionIsNotAHint()
    {
        var one = DecisionLedger.SummaryOf("bash:git push", "/repo", new[] { Row("allow") });
        Assert.Null(DecisionLedger.Hint(one));
        var two = DecisionLedger.SummaryOf("bash:git push", "/repo", new[] { Row("allow"), Row("allow") });
        Assert.StartsWith("Allowed 2×", DecisionLedger.Hint(two));
    }

    [Fact]
    public void AMixedHistorySaysBothHalves()
    {
        var s = DecisionLedger.SummaryOf("bash:git push", "/repo", new[] { Row("allow"), Row("allow"), Row("deny") });
        var hint = DecisionLedger.Hint(s);
        Assert.NotNull(hint);
        Assert.Contains("Allowed 2×", hint);
        Assert.Contains("denied 1×", hint);
    }

    /// The nudge appears only for a prompt allowed over and over and **never once
    /// refused** — and never without a rule Claude Code itself suggested.
    [Fact]
    public void TheAlwaysNudgeNeedsRepeatsAndACleanRecord()
    {
        var clean = DecisionLedger.SummaryOf("bash:git push", "", Enumerable.Range(0, 5).Select(_ => Row("allow")));
        Assert.True(DecisionLedger.ShouldPromoteAlways(clean, hasRule: true));
        Assert.False(DecisionLedger.ShouldPromoteAlways(clean, hasRule: false));
        var mixed = clean with { Denied = 1 };
        Assert.False(DecisionLedger.ShouldPromoteAlways(mixed, hasRule: true));
        var few = DecisionLedger.SummaryOf("bash:git push", "", Enumerable.Range(0, 4).Select(_ => Row("allow")));
        Assert.False(DecisionLedger.ShouldPromoteAlways(few, hasRule: true));
    }

    /// The other half of the day: how long agents sat blocked on the human.
    [Fact]
    public void WaitingAddsUpOverTheSpan()
    {
        var rows = new[] { Row("allow", ts: 100, waited: 30), Row("deny", ts: 200, waited: 90), Row("allow", ts: 9_999, waited: 600) };
        var day = DecisionLedger.Waiting(rows, 0, 1_000);
        Assert.Equal(2, day.Answered);
        Assert.Equal(120, day.Waited);
    }

    // MARK: - The file

    [Fact]
    public void ADecisionRoundTripsThroughTheFile()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "decisions.jsonl");
        var ledger = new DecisionLedger(path, () => true, NoKey());
        ledger.RecordDecision("allow", Request(), null, now: Noon);
        ledger.Flush();
        var rows = DecisionLedger.Read(path);
        Assert.Single(rows);
        Assert.Equal("allow", rows[0].Decision);
        Assert.Equal("bash:git status", rows[0].Shape);
        Assert.Equal(30, rows[0].Waited);    // the request was stamped 30s before
        Assert.Equal("app", rows[0].Via);
    }

    /// Nothing collapses here, unlike `history.jsonl`: two decisions about the same
    /// command are two decisions, and counting them is the whole point.
    [Fact]
    public void RepeatedDecisionsAllSurvive()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "decisions.jsonl");
        var ledger = new DecisionLedger(path, () => true, NoKey());
        for (var i = 0; i < 3; i++) ledger.RecordDecision("allow", Request(), null, now: Noon);
        ledger.Flush();
        Assert.Equal(3, DecisionLedger.Read(path).Count);
    }

    /// The switch stops new rows immediately; it is the reason it exists.
    [Fact]
    public void SwitchingItOffStopsWriting()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "decisions.jsonl");
        var ledger = new DecisionLedger(path, () => false, NoKey());
        ledger.RecordDecision("allow", Request(), null);
        ledger.Flush();
        Assert.Empty(DecisionLedger.Read(path));
    }

    /// …but not for a rule. The switch is about the human's clicks; an answer
    /// nobody clicked exists only on condition that it leaves a row naming the
    /// rule, and a watching rule with no rows could never be judged.
    [Fact]
    public void ARuleFiringIsWrittenWithTheSwitchOff()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "decisions.jsonl");
        var ledger = new DecisionLedger(path, () => false, NoKey());
        Assert.True(ledger.RecordNow("allow", Request(), null, via: "rule", rule: "r1"));
        ledger.RecordDecision("watch", Request(), null, via: "rule", rule: "r1", would: "allow");
        ledger.Flush();
        var rows = DecisionLedger.Read(path);
        Assert.Equal(new[] { "allow", "watch" }, rows.Select(r => r.Decision));
        Assert.All(rows, r => Assert.Equal("r1", r.Rule));
    }

    /// F22's other half: a rule's row that cannot be written says so, and the rule
    /// engine then gives no answer. A directory where the file should be is a write
    /// that fails on every platform.
    [Fact]
    public void ARowThatCannotBeWrittenReportsFailure()
    {
        using var dir = new TempDir();
        var path = dir.Sub("decisions.jsonl");    // a folder, not a file
        var ledger = new DecisionLedger(path, () => true, NoKey());
        Assert.False(ledger.RecordNow("allow", Request(), null, via: "rule", rule: "r1"));
    }

    /// A request with no timestamp contributes no wait rather than one measured
    /// from the epoch, which would put four decades into the day's total.
    [Fact]
    public void ARequestWithoutATimestampContributesNoWait()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "decisions.jsonl");
        var ledger = new DecisionLedger(path, () => true, NoKey());
        ledger.RecordDecision("allow", Request(ts: 0), null, now: Noon);
        ledger.Flush();
        Assert.Equal(0, DecisionLedger.Read(path)[0].Waited);
    }

    [Fact]
    public void ATornLineCostsThatLineAndNothingElse()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "decisions.jsonl");
        var good = new DecisionLedger.Record { Shape = "bash:ls", Decision = "allow" };
        DecisionLedger.Append(new[] { good }, path, NoKey());
        AppendText(path, "{\"shape\":\"bash:incomp\n");
        DecisionLedger.Append(new[] { good }, path, NoKey());
        Assert.Equal(2, DecisionLedger.Read(path).Count);
    }

    [Fact]
    public void PruneDropsWhatIsPastItsAgeAndLeavesTheRestAlone()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "decisions.jsonl");
        var old = new DecisionLedger.Record { Shape = "bash:ls", Decision = "allow", Ts = Noon - 40 * 86_400 };
        var fresh = old with { Ts = Noon - 3_600 };
        DecisionLedger.Append(new[] { old, fresh }, path, NoKey());
        DecisionLedger.Prune(path, Noon, NoKey());
        var kept = DecisionLedger.Read(path);
        Assert.Single(kept);
        Assert.Equal(fresh.Ts, kept[0].Ts);
    }

    /// A row this version cannot read is not this version's to delete: prune used
    /// to rewrite the file from the rows it understood and drop the rest for good.
    [Fact]
    public void PruneKeepsALineItCannotRead()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "decisions.jsonl");
        var old = new DecisionLedger.Record { Shape = "bash:ls", Decision = "allow", Ts = Noon - 40 * 86_400 };
        DecisionLedger.Append(new[] { old }, path, NoKey());
        const string future = """{"v":9,"ts":1,"kind":"something newer"}""";
        AppendText(path, future + "\n");
        DecisionLedger.Prune(path, Noon, NoKey());
        // Word for word, ahead of the checkpoint that says what the prune dropped.
        var lines = FileLines(path);
        Assert.Equal(future, lines[0]);
        Assert.Equal(2, lines.Length);
        Assert.Contains("\"reason\":\"prune\"", lines[^1]);
        Assert.Empty(DecisionLedger.Read(path));
    }

    /// A hand-edited `ts` of `1e19` or NaN is read as no time: prune casts every
    /// row's time at launch, and one poisoned line must not take it down.
    [Fact]
    public void ATimeThatIsNotATimeIsReadAsNone()
    {
        foreach (var ts in new[] { "1e19", "-1e19" })
        {
            var row = DecisionLedger.Record.FromJsonLine($"{{\"v\":1,\"ts\":{ts},\"decision\":\"allow\",\"shape\":\"bash:ls\"}}");
            Assert.NotNull(row);
            Assert.Equal(0, row!.Ts);
            Assert.Equal(0, (long)row.Json()["ts"]!);
        }
        using var dir = new TempDir();
        var path = dir.File("decisions.jsonl", """{"v":1,"ts":1e19,"decision":"allow","shape":"bash:ls"}""");
        DecisionLedger.Prune(path, Noon, NoKey());
        Assert.Empty(DecisionLedger.Read(path));
    }

    // MARK: - Handing the record to somebody else

    /// A record you cannot show anybody is only half a record, so it comes out as a
    /// spreadsheet. Oldest first, because that is the order it happened in.
    [Fact]
    public void TheExportIsOneRowPerDecisionOldestFirst()
    {
        var a = new DecisionLedger.Record
        {
            Ts = 1_789_646_500, Agent = "codex", Cwd = "/repo", Tool = "Bash", Shape = "bash:git status",
            Display = "Bash: git status", Decision = "allow", Via = "app", Waited = 12,
        };
        var b = new DecisionLedger.Record
        {
            Ts = 1_789_646_400, Agent = "claude", Decision = "watch", Would = "allow", Via = "rule", Rule = "r-1",
        };
        var lines = DecisionLedger.Csv(new[] { a, b }).Split('\n');
        Assert.StartsWith("when,agent,directory", lines[0]);
        Assert.Contains("\"claude\"", lines[1]);   // the older row first
        Assert.Contains("\"codex\"", lines[2]);
        Assert.Contains("\"bash:git status\"", lines[2]);
        Assert.Contains("\"12\"", lines[2]);
        // A watching rule's row is in the export and says what it would have done.
        Assert.Contains("\"watch\"", lines[1]);
        Assert.Contains("\"r-1\"", lines[1]);
    }

    /// The export carries commands an agent wanted to run. A spreadsheet reads a
    /// leading `=`, `+`, `-` or `@` as a formula to evaluate, so it is defused.
    [Fact]
    public void TheExportSurvivesBeingOpenedInASpreadsheet()
    {
        Assert.Equal("\"'=cmd|'/bin/sh'!A1\"", DecisionLedger.Quoted("=cmd|'/bin/sh'!A1"));
        Assert.Equal("\"'+1\"", DecisionLedger.Quoted("+1"));
        Assert.Equal("\"'@x\"", DecisionLedger.Quoted("@x"));
        // …and only at the start: a command that merely contains one is untouched.
        Assert.Equal("\"git log --oneline\"", DecisionLedger.Quoted("git log --oneline"));
        // Quotes, commas and newlines are ordinary CSV business.
        Assert.Equal("\"say \"\"hi\"\", now\"", DecisionLedger.Quoted("say \"hi\", now"));
        Assert.Equal("\"\"", DecisionLedger.Quoted(""));
    }

    /// `1e19` is an ordinary JSON number. A wait longer than a year is not a wait,
    /// so the row is read as having none instead of taking the export down with it.
    [Fact]
    public void AWaitNobodyCouldHaveWaitedIsReadAsNoWait()
    {
        var row = DecisionLedger.Record.FromJsonLine("""{"v":1,"ts":1789646400,"decision":"allow","shape":"bash:git status","waited":1e19}""");
        Assert.NotNull(row);
        Assert.Equal(0, row!.Waited);
        Assert.EndsWith(",\"0\"\n", DecisionLedger.Csv(new[] { row }));
    }

    [Fact]
    public void AnOrdinaryWaitIsKept()
    {
        var row = DecisionLedger.Record.FromJsonLine("""{"v":1,"ts":1789646400,"decision":"allow","shape":"bash:git status","waited":42}""");
        Assert.Equal(42, row!.Waited);
    }
}
