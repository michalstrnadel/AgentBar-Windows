using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentBar.Core.Ledger;
using AgentBar.Core.Wiring;
using static AgentBar.Core.Tests.Ledger.L;

namespace AgentBar.Core.Tests.Ledger;

/// The seal on `decisions.jsonl`: every way the record can be changed after the
/// fact is caught and named by line, every way it is merely unproven is reported as
/// that and never as tampering, and nothing about it ever stands between a decision
/// and its row.
///
/// Every seal here is made with a `MemoryLedgerKeyStore`: no test reaches DPAPI,
/// and every file is a temporary one, never `.agentbar`.
public sealed class LedgerSealTests : IDisposable
{
    private const double Now = 1_789_646_400;
    private static readonly byte[] Key = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();

    private readonly TempDir _dir = new("agentbar-seal");
    private readonly string _url;

    public LedgerSealTests() => _url = Path.Combine(_dir.Path, "decisions.jsonl");
    public void Dispose() => _dir.Dispose();

    private static LedgerSeal Sealer(ILedgerKeyStore? store = null)
    {
        var s = new LedgerSeal(store ?? new MemoryLedgerKeyStore(Key));
        s.Warm();
        return s;
    }

    private static DecisionLedger.Record Row(string shape = "bash:git status", string decision = "allow",
                                             double ts = Now, string via = "app") =>
        new()
        {
            Ts = ts, Agent = "claude", SessionId = "s1", Cwd = "/repo", Tool = "Bash", Shape = shape,
            Display = $"Bash: {shape}", Decision = decision, Via = via,
        };

    private string[] Lines() => FileLines(_url);

    private void Write(IEnumerable<string> lines) => File.WriteAllText(_url, string.Join("\n", lines) + "\n");

    private LedgerVerify.Report Verify(LedgerSeal seal)
    {
        seal.Flush();
        return seal.Verify(_url);
    }

    private static JsonElement Obj(string line)
    {
        using var doc = JsonDocument.Parse(line);
        return doc.RootElement.Clone();
    }

    private static string Hash(string line) => LedgerSeal.Hash(Encoding.UTF8.GetBytes(line));

    // MARK: - Appending

    [Fact]
    public void EveryRowIsLinkedToTheOneBeforeItAndSealed()
    {
        var seal = Sealer();
        Assert.True(DecisionLedger.Append(new[] { Row("bash:ls") }, _url, seal));
        Assert.True(DecisionLedger.Append(new[] { Row("bash:git push"), Row("bash:make", "deny") }, _url, seal));

        var text = Lines();
        Assert.Equal(3, text.Length);
        Assert.Equal("", Obj(text[0]).GetProperty("prev").GetString());
        Assert.Equal(Hash(text[0]), Obj(text[1]).GetProperty("prev").GetString());
        // The seal is the line's last field, so it can be taken off without
        // re-encoding anything.
        Assert.All(text, l => Assert.True(l.EndsWith("\"}") && l.Contains(",\"mac\":\"")));

        var r = Verify(seal);
        Assert.Equal(LedgerVerify.Status.Intact, r.Status);
        Assert.True(r.Rows == 3 && r.Sealed == 3 && r.SealsChecked == 3);
        Assert.Equal(0, r.ExitCode);
        // The head was kept where the file cannot reach it.
        Assert.Equal(Hash(text[2]), seal.Head(_url)?.Hash);
        Assert.Equal(3, seal.Head(_url)?.Line);
        // Readers see decisions, exactly as before.
        Assert.Equal(new[] { "bash:ls", "bash:git push", "bash:make" }, DecisionLedger.Read(_url).Select(x => x.Shape));
    }

    [Fact]
    public void ASealComesOffTheWayItWentOn()
    {
        var body = Encoding.UTF8.GetBytes("""{"a":1,"prev":""}""");
        var sealedLine = LedgerSeal.Sealed(body, Key);
        var back = LedgerSeal.Unsealed(sealedLine);
        Assert.NotNull(back);
        Assert.Equal(body, back!.Value.Body);
        Assert.Equal(LedgerSeal.Mac(body, Key), back.Value.Mac);
        Assert.Null(LedgerSeal.Unsealed(body));
    }

    // MARK: - What a change looks like

    [Fact]
    public void AnEditedRowIsCaughtAtItsLine()
    {
        var seal = Sealer();
        DecisionLedger.Append(new[] { Row("bash:ls"), Row("bash:rm", "deny"), Row("bash:make") }, _url, seal);
        var text = Lines();
        text[1] = text[1].Replace("\"decision\":\"deny\"", "\"decision\":\"allow\"");
        Write(text);

        var r = Verify(seal);
        Assert.Equal(LedgerVerify.Status.Broken, r.Status);
        Assert.Equal(2, r.FirstBreak?.Line);
        Assert.Equal(1, r.ExitCode);
        Assert.StartsWith("Broken at line 2", r.Summary);
    }

    /// Re-linking the rest of the file after an edit is exactly what someone without
    /// the key can do. The seals are what they cannot.
    [Fact]
    public void AnEditThatRelinksTheRestIsStillCaught()
    {
        var seal = Sealer();
        DecisionLedger.Append(new[] { Row("bash:ls"), Row("bash:rm", "deny"), Row("bash:make") }, _url, seal);
        var text = Lines();
        text[1] = text[1].Replace("\"decision\":\"deny\"", "\"decision\":\"allow\"");
        var third = JsonNode.Parse(text[2])!.AsObject();
        third["prev"] = Hash(text[1]);
        third.Remove("mac");
        text[2] = new JsonObject(third.OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => KeyValuePair.Create(p.Key, p.Value?.DeepClone()))).ToJsonString();
        Write(text);

        var r = Verify(seal);
        Assert.Equal(LedgerVerify.Status.Broken, r.Status);
        Assert.Equal(2, r.FirstBreak?.Line);
        // Without the key the links alone hold — which is why the CLI says partial,
        // not intact, about seals it cannot check.
        var blind = LedgerVerify.Verify(File.ReadAllBytes(_url), null, null);
        Assert.Equal(LedgerVerify.Status.Partial, blind.Status);
    }

    [Fact]
    public void TwoRowsSwappedAreCaught()
    {
        var seal = Sealer();
        DecisionLedger.Append(new[] { Row("bash:ls"), Row("bash:rm"), Row("bash:make") }, _url, seal);
        var text = Lines();
        Write(new[] { text[0], text[2], text[1] });
        var r = Verify(seal);
        Assert.Equal(LedgerVerify.Status.Broken, r.Status);
        Assert.Equal(2, r.FirstBreak?.Line);
    }

    [Fact]
    public void ARowTakenOutOfTheMiddleIsCaught()
    {
        var seal = Sealer();
        DecisionLedger.Append(new[] { Row("bash:ls"), Row("bash:rm"), Row("bash:make") }, _url, seal);
        var text = Lines();
        Write(new[] { text[0], text[2] });
        Assert.Equal(2, Verify(seal).FirstBreak?.Line);
    }

    /// The tail is the one cut the links cannot see: what is left still links. The
    /// head in the key store is what says something is missing.
    [Fact]
    public void ACutTailIsCaughtByTheHead()
    {
        var seal = Sealer();
        DecisionLedger.Append(new[] { Row("bash:ls"), Row("bash:rm"), Row("bash:make") }, _url, seal);
        seal.Flush();
        Write(Lines().Take(2));

        Assert.Equal(LedgerVerify.Status.Intact, LedgerVerify.Verify(File.ReadAllBytes(_url), Key, null).Status);
        var r = Verify(seal);
        Assert.Equal(LedgerVerify.Status.Broken, r.Status);
        Assert.Equal(0, r.FirstBreak?.Line);
        Assert.Contains("cut short or replaced", r.Summary);
    }

    [Fact]
    public void ADeletedLedgerIsCaughtByTheHead()
    {
        var seal = Sealer();
        DecisionLedger.Append(new[] { Row() }, _url, seal);
        seal.Flush();
        File.Delete(_url);
        var r = Verify(seal);
        Assert.Equal(LedgerVerify.Status.Broken, r.Status);
        Assert.Contains("gone or empty", r.Summary);
    }

    /// Windows has no inode: the cached tail is keyed on the file's creation time,
    /// write time and size instead. A file replaced under the same name — by an editor,
    /// or a copy dropped over it — must be read again, not chained from the old tail.
    [Fact]
    public void AReplacedFileIsReadAgainNotChainedFromTheOldTail()
    {
        var seal = Sealer();
        DecisionLedger.Append(new[] { Row("bash:ls"), Row("bash:rm") }, _url, seal);
        var original = Lines();
        // Another file of the same length, moved over the ledger: its own one row,
        // sealed by the same key, written somewhere else first.
        var other = Path.Combine(_dir.Path, "other.jsonl");
        DecisionLedger.Append(new[] { Row("bash:xx") }, other, Sealer());
        File.SetCreationTimeUtc(other, DateTime.UtcNow.AddMinutes(-5));
        File.Move(other, _url, overwrite: true);
        seal.ForgetTail(other);
        DecisionLedger.Append(new[] { Row("bash:make") }, _url, seal);

        var text = Lines();
        Assert.Equal(2, text.Length);
        // Linked to the line that is actually there, not to the last line of the old file.
        Assert.Equal(Hash(text[0]), Obj(text[1]).GetProperty("prev").GetString());
        Assert.NotEqual(Hash(original[1]), Obj(text[1]).GetProperty("prev").GetString());
        Assert.Null(LedgerVerify.Verify(File.ReadAllBytes(_url), Key, null).FirstBreak);
    }

    // MARK: - Pruning

    [Fact]
    public void APrunedLedgerStillVerifies()
    {
        var seal = Sealer();
        DecisionLedger.Append(new[] { Row("bash:old", ts: Now - 40 * 86_400), Row("bash:ls", ts: Now - 3_600) },
                              _url, seal, Now - 3_600);
        DecisionLedger.Append(new[] { Row("bash:make", ts: Now - 60) }, _url, seal, Now - 60);
        DecisionLedger.Prune(_url, Now, seal);

        var text = Lines();
        Assert.Equal(3, text.Length);
        var cp = Obj(text[0]);
        Assert.Equal("checkpoint", cp.GetProperty("kind").GetString());
        Assert.Equal("prune", cp.GetProperty("reason").GetString());
        Assert.Equal(1, cp.GetProperty("dropped").GetInt32());
        Assert.Equal("intact", cp.GetProperty("prior").GetString());
        Assert.Equal(new[] { "bash:ls", "bash:make" }, DecisionLedger.Read(_url).Select(x => x.Shape));

        var r = Verify(seal);
        Assert.Equal(LedgerVerify.Status.Intact, r.Status);
        Assert.Equal(new[] { "prune" }, r.Checkpoints.Select(c => c.Reason));
        Assert.Equal(3, r.Sealed);
        // …and the record keeps growing from it.
        DecisionLedger.Append(new[] { Row("bash:next") }, _url, seal, Now);
        Assert.Equal(LedgerVerify.Status.Intact, Verify(seal).Status);
    }

    /// A prune rewrites every row it keeps. If that re-sealed an edited record as
    /// good, waiting for the next prune would launder any edit.
    [Fact]
    public void APruneDoesNotLaunderAnEdit()
    {
        var seal = Sealer();
        DecisionLedger.Append(new[] { Row("bash:old", ts: Now - 40 * 86_400), Row("bash:rm", "deny", Now - 60) },
                              _url, seal, Now - 60);
        var text = Lines();
        text[1] = text[1].Replace("\"decision\":\"deny\"", "\"decision\":\"allow\"");
        Write(text);
        DecisionLedger.Prune(_url, Now, seal);

        var r = Verify(seal);
        Assert.Equal(LedgerVerify.Status.Broken, r.Status);
        Assert.Equal(1, r.FirstBreak?.Line);
        Assert.Contains("already broken", r.Summary);
        // A second prune carries it forward.
        DecisionLedger.Append(new[] { Row("bash:x", ts: Now - 50 * 86_400) }, _url, seal, Now);
        DecisionLedger.Prune(_url, Now, seal);
        Assert.Equal(LedgerVerify.Status.Broken, Verify(seal).Status);
    }

    /// A row this version cannot read is kept word for word ahead of the checkpoint,
    /// which freezes it under the seal.
    [Fact]
    public void APruneKeepsWhatItCannotReadAboveTheCheckpoint()
    {
        var seal = Sealer();
        const string future = """{"v":9,"ts":1,"kind":"something newer"}""";
        Write(new[] { future });
        DecisionLedger.Append(new[] { Row("bash:old", ts: Now - 40 * 86_400) }, _url, seal);
        DecisionLedger.Prune(_url, Now, seal);
        var text = Lines();
        Assert.Equal(future, text[0]);
        Assert.Equal(2, text.Length);
        var r = Verify(seal);
        Assert.Equal(LedgerVerify.Status.Intact, r.Status);
        Assert.Equal(1, r.PreChain);
        Write(new[] { """{"v":9,"ts":2,"kind":"something newer"}""", text[1] });
        Assert.Equal(2, Verify(seal).FirstBreak?.Line);
    }

    // MARK: - Rows from before the chain

    [Fact]
    public void RowsFromBeforeTheChainAreNotTampering()
    {
        var old = new[]
        {
            """{"decision":"allow","shape":"bash:ls","ts":1789646000,"v":1}""",
            """{"decision":"deny","shape":"bash:rm","ts":1789646100,"v":1}""",
        };
        Write(old);
        var blind = LedgerVerify.Verify(File.ReadAllBytes(_url), null, null);
        Assert.Equal(LedgerVerify.Status.Partial, blind.Status);
        Assert.Contains("the chain has not begun: 2 rows", blind.Summary);

        var seal = Sealer();
        DecisionLedger.Append(new[] { Row("bash:make") }, _url, seal);
        var text = Lines();
        Assert.Equal(4, text.Length);
        Assert.Contains("\"reason\":\"start\"", text[2]);
        var r = Verify(seal);
        Assert.Equal(LedgerVerify.Status.Intact, r.Status);
        Assert.Equal(2, r.PreChain);
        Assert.Contains("2 from before the chain began", r.Summary);
        // Frozen from the moment the chain began.
        Write(new[] { old[0].Replace("allow", "deny"), old[1], text[2], text[3] });
        var edited = Verify(seal);
        Assert.Equal(LedgerVerify.Status.Broken, edited.Status);
        Assert.Equal(3, edited.FirstBreak?.Line);
    }

    /// A row from an older writer after the chain began is a gap, not a break: the
    /// next row links to it, but nothing vouches for what came before it.
    [Fact]
    public void AnUnlinkedRowInsideTheChainIsAGap()
    {
        var seal = Sealer();
        DecisionLedger.Append(new[] { Row("bash:ls") }, _url, seal);
        AppendText(_url, """{"decision":"allow","shape":"bash:old","ts":1,"v":1}""" + "\n");
        seal.ForgetTail(_url);
        DecisionLedger.Append(new[] { Row("bash:make") }, _url, seal);
        var r = Verify(seal);
        Assert.Equal(LedgerVerify.Status.Partial, r.Status);
        Assert.Equal(1, r.Unlinked);
        Assert.Equal(2, r.ExitCode);
    }

    // MARK: - No key

    /// The key store saying no must change nothing about the row or the answer:
    /// the row goes in, linked and unsealed, and is reported as exactly that.
    [Fact]
    public void NoKeyMeansAnUnsealedRowAndNothingElse()
    {
        var seal = Sealer(new UnavailableLedgerKeyStore("the key store is locked"));
        var r = Row("bash:git push");
        Assert.True(DecisionLedger.Append(new[] { r }, _url, seal));
        Assert.Equal(new[] { r }, DecisionLedger.Read(_url));
        var text = Lines();
        Assert.Single(text);
        Assert.DoesNotContain("\"mac\"", text[0]);
        Assert.Contains("\"prev\":\"\"", text[0]);
        var report = Verify(seal);
        Assert.Equal(LedgerVerify.Status.Partial, report.Status);
        Assert.Equal(1, report.UnsealedTail);
        Assert.Contains("the key store is locked", seal.Trouble);
    }

    /// The rule path: `RecordNow` is the row an answer nobody clicked may not exist
    /// without. With no key at all, the row must still be written and the call still
    /// say so.
    [Fact]
    public void ARulesRowIsWrittenWithoutAKey()
    {
        var request = Request(command: "ls", display: "Bash: ls", ts: 1_789_646_370);
        var seal = new LedgerSeal(new UnavailableLedgerKeyStore("none"));
        Assert.Null(seal.Key);
        var ok = new DecisionLedger(_url, () => true, seal).RecordNow("allow", request, null, "rule", "r-1", Now);
        Assert.True(ok);
        var rows = DecisionLedger.Read(_url);
        Assert.True(rows.Count == 1 && rows[0].Decision == "allow" && rows[0].Rule == "r-1");
    }

    /// The CLI has no key: its rows go in linked, and the app's next sealed row
    /// covers them, so the record is whole again.
    [Fact]
    public void UnsealedRowsAreCoveredByTheNextSeal()
    {
        var blind = Sealer(new UnavailableLedgerKeyStore("the CLI"));
        DecisionLedger.Append(new[] { Row("bash:ls", via: "cli") }, _url, blind);
        var seal = Sealer();
        DecisionLedger.Append(new[] { Row("bash:make") }, _url, seal);
        var r = Verify(seal);
        Assert.Equal(LedgerVerify.Status.Intact, r.Status);
        Assert.True(r.Unsealed == 1 && r.UnsealedTail == 0);
        Assert.Contains("1 written without the key, each covered by a later seal", r.Summary);
    }

    /// A key made fresh over a file sealed with another: what came before is
    /// unverifiable, said so, and never called an edit.
    [Fact]
    public void ANewKeyStartsANewSegment()
    {
        var first = Sealer();
        DecisionLedger.Append(new[] { Row("bash:ls"), Row("bash:rm") }, _url, first);
        var second = Sealer(new MemoryLedgerKeyStore());
        DecisionLedger.Append(new[] { Row("bash:make") }, _url, second);
        var text = Lines();
        Assert.Equal(4, text.Length);
        Assert.Contains("\"reason\":\"rekey\"", text[2]);
        var r = Verify(second);
        Assert.Equal(LedgerVerify.Status.Partial, r.Status);
        Assert.Equal(2, r.OldKey);
        Assert.Null(r.FirstBreak);
    }

    /// The key deleted and made again: the old head goes with the old key, so the
    /// old seals read as unverifiable — before the next append, and after a prune,
    /// which does not re-seal rows whose seals it could not check.
    [Fact]
    public void ADeletedKeyIsUnprovenNotTampered()
    {
        var store = new MemoryLedgerKeyStore(Key);
        var first = Sealer(store);
        DecisionLedger.Append(new[] { Row("bash:old", ts: Now - 40 * 86_400), Row("bash:ls"), Row("bash:rm") }, _url, first);
        first.Flush();
        store.DeleteKey();
        var second = Sealer(store);
        var before = Verify(second);
        Assert.Equal(LedgerVerify.Status.Partial, before.Status);
        Assert.Equal(3, before.OldKey);

        DecisionLedger.Prune(_url, Now, second);
        var after = Verify(second);
        Assert.Equal(LedgerVerify.Status.Partial, after.Status);
        Assert.Null(after.FirstBreak);
        Assert.Equal(2, after.Unsealed);
        Assert.DoesNotContain(Lines().Skip(1), l => l.Contains("\"mac\""));
    }

    /// A torn last line (no newline) does not swallow the next row.
    [Fact]
    public void ATornLastLineDoesNotEatTheNextRow()
    {
        var seal = Sealer();
        DecisionLedger.Append(new[] { Row("bash:ls") }, _url, seal);
        AppendText(_url, """{"shape":"bash:incomp""");
        seal.ForgetTail(_url);
        DecisionLedger.Append(new[] { Row("bash:make") }, _url, seal);
        Assert.Equal(new[] { "bash:ls", "bash:make" }, DecisionLedger.Read(_url).Select(x => x.Shape));
        var r = Verify(seal);
        Assert.Equal(1, r.Unlinked);
        Assert.Null(r.FirstBreak);
    }

    // MARK: - What leaves with the record

    /// The receipt's half that lives in Core: the stamp for a period quotes the head
    /// as of its end. (The receipt renderer itself is not part of this port.)
    [Fact]
    public void TheReceiptQuotesTheHeadForItsPeriod()
    {
        var seal = Sealer();
        DecisionLedger.Append(new[] { Row("bash:ls", ts: Now - 100) }, _url, seal, Now - 100);
        DecisionLedger.Append(new[] { Row("bash:late", ts: Now + 100) }, _url, seal, Now + 100);
        var r = Verify(seal);
        var stamp = LedgerVerify.StampOf(r, Now - 1_000, Now);
        Assert.NotNull(stamp);
        Assert.Equal(LedgerVerify.Status.Intact, stamp!.Status);
        Assert.True(stamp.Rows == 1 && stamp.Sealed == 1);
        Assert.Equal(r.Marks[0].Hash[..12], stamp.Head);
    }

    [Fact]
    public void TheJsonlExportNamesTheHead()
    {
        var seal = Sealer();
        DecisionLedger.Append(new[] { Row() }, _url, seal);
        var r = Verify(seal);
        var output = DecisionLedger.Jsonl(DecisionLedger.Read(_url), "test", null, r);
        var header = Obj(output.Split('\n')[0]);
        var chain = header.GetProperty("chain");
        Assert.Equal(r.Head, chain.GetProperty("head").GetString());
        Assert.Equal("intact", chain.GetProperty("state").GetString());
        Assert.Contains("agentbar ledger verify", chain.GetProperty("verify").GetString());
    }

    [Fact]
    public void DiagnosticsSaysWhereItBroke()
    {
        var seal = Sealer();
        Diagnostics.Check Check() => Diagnostics.LedgerCheck(LedgerVerify.ToDiagnostics(seal.Verify(_url), seal.Trouble));
        Assert.Equal(Diagnostics.Status.Skipped, Check().Status);
        DecisionLedger.Append(new[] { Row("bash:ls"), Row("bash:rm") }, _url, seal);
        seal.Flush();
        Assert.Equal(Diagnostics.Status.Ok, Check().Status);
        var text = Lines();
        text[0] = text[0].Replace("bash:ls", "bash:la");
        Write(text);
        var c = Check();
        Assert.Equal("ledger.chain", c.Id);
        Assert.Equal(Diagnostics.Status.Fail, c.Status);
        Assert.Contains("line 1", c.Detail);
    }

    /// The verdict the app leaves for the CLI names the line it checked through.
    [Fact]
    public void TheVerdictIsLeftForTheCli()
    {
        var seal = Sealer();
        DecisionLedger.Append(new[] { Row(), Row("bash:ls") }, _url, seal);
        seal.Flush();
        var r = seal.VerifyAndRecord(_url, now: Now);
        var o = Obj(File.ReadAllText(LedgerSeal.VerifiedPath(_url)));
        Assert.Equal("intact", o.GetProperty("status").GetString());
        Assert.Equal(2, o.GetProperty("line").GetInt32());
        Assert.Equal(r.Head, o.GetProperty("hash").GetString());
        Assert.Equal(2, o.GetProperty("sealsChecked").GetInt32());
    }
}
