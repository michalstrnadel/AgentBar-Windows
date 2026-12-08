using AgentBar.Core.Rules;

namespace AgentBar.Core.Tests.Rules;

/// `rules.json` is a document a person edits by hand, so most of these are about
/// what happens when they get it wrong — and the answer is always the same: the
/// whole file is refused, loudly, and every prompt comes back to them.
public class RulesStoreTests : IDisposable
{
    private readonly TempDir _dir = new("agentbar-rules");
    public void Dispose() => _dir.Dispose();

    private string NewFile() => Path.Combine(_dir.Path, $"rules-{Guid.NewGuid():N}.json");

    private string Written(string text)
    {
        var p = NewFile();
        File.WriteAllText(p, text);
        return p;
    }

    private static string Why(RulesStore.Load load) =>
        Assert.IsType<RulesStore.Load.Invalid>(load).Why;

    [Fact]
    public void NoFileIsTheOrdinaryState() => Assert.Equal(RulesStore.Load.None, RulesStore.LoadFile(NewFile()));

    [Fact]
    public void ARuleSurvivesARoundTrip()
    {
        var p = NewFile();
        var rule = new RulesStore.Rule("r-abc123", "allow", "bash:git status", "/repo", note: "read-only", created: 1_789_646_400);
        Assert.True(RulesStore.Save(new[] { rule }, p));
        Assert.Equal(new RulesStore.Load.Rules(new[] { rule }), RulesStore.LoadFile(p));
    }

    [Fact]
    public void SavingTwiceReplacesRatherThanAppends()
    {
        var p = NewFile();
        var a = new RulesStore.Rule("r-a", "deny", "bash:curl");
        var b = new RulesStore.Rule("r-b", "deny", "bash:wget");
        Assert.True(RulesStore.Save(new[] { a }, p));
        Assert.True(RulesStore.Save(new[] { a, b }, p));
        Assert.Equal(2, RulesStore.LoadFile(p).RuleList.Count);
    }

    /// A typo in the hand-edited file must not become every rule gone the next time
    /// the sheet saves one.
    [Fact]
    public void ARuleIsNotWrittenOverABrokenFile()
    {
        const string broken = "{\"version\": 1, \"rules\": [{\"id\": \"r-a\", \"decision\": \"deny\", \"shape\": \"bash:curl\",}]}";
        var p = Written(broken);
        Assert.False(RulesStore.Put(new RulesStore.Rule("r-b", "deny", "bash:wget"), p));
        Assert.Equal(broken, File.ReadAllText(p));
    }

    /// Switching one rule off edits the file as it is now: a rule the person added
    /// by hand after the list was drawn survives it.
    [Fact]
    public void EditingOneRuleKeepsARuleAddedSince()
    {
        var p = NewFile();
        var a = new RulesStore.Rule("r-a", "deny", "bash:curl");
        var b = new RulesStore.Rule("r-b", "deny", "bash:wget");
        Assert.True(RulesStore.Save(new[] { a }, p));
        Assert.True(RulesStore.Save(new[] { a, b }, p)); // the hand edit
        Assert.True(RulesStore.Edit("r-a", r => r with { Mode = RulesStore.Mode.Off }, p));
        var after = RulesStore.LoadFile(p).RuleList;
        Assert.Equal(new[] { "r-a", "r-b" }, after.Select(r => r.Id));
        Assert.Equal(RulesStore.Mode.Off, after[0].Mode);
        Assert.True(RulesStore.Edit("r-a", _ => null, p));
        Assert.Equal(new[] { "r-b" }, RulesStore.LoadFile(p).RuleList.Select(r => r.Id));
    }

    [Fact]
    public void EditingIsRefusedOnABrokenFileAndForAMissingRule()
    {
        var p = NewFile();
        Assert.True(RulesStore.Save(new[] { new RulesStore.Rule("r-a", "deny", "bash:curl") }, p));
        Assert.False(RulesStore.Edit("r-zzz", r => r, p));
        const string broken = "{\"version\": 1, \"rules\": [,]}";
        File.WriteAllText(p, broken);
        Assert.False(RulesStore.Edit("r-a", _ => null, p));
        Assert.Equal(broken, File.ReadAllText(p));
    }

    // MARK: - Refusals, each one whole-file

    [Fact]
    public void JunkIsRefused() => Assert.Contains("not valid JSON", Why(RulesStore.LoadFile(Written("{ not json"))));

    /// A file from a newer AgentBar may carry a field that NARROWS a rule. Reading
    /// it while ignoring that field would apply a wider rule than the person wrote.
    /// **F16**, the other half: a file from a later build is refused whole.
    [Fact]
    public void ANewerVersionIsRefusedRatherThanGuessedAt() =>
        Assert.Contains("version 2", Why(RulesStore.LoadFile(Written("{\"v\":2,\"rules\":[]}"))));

    /// The asymmetry that is the whole safety posture: a denial may cover the
    /// machine, an approval names one directory.
    [Fact]
    public void AnApprovalWithoutADirectoryIsRefused() =>
        Assert.Contains("must name one", Why(RulesStore.LoadFile(
            Written("{\"v\":1,\"rules\":[{\"id\":\"r-1\",\"decision\":\"allow\",\"shape\":\"bash:git status\"}]}"))));

    [Fact]
    public void ADenialWithoutADirectoryIsFine() =>
        Assert.Single(RulesStore.LoadFile(
            Written("{\"v\":1,\"rules\":[{\"id\":\"r-1\",\"decision\":\"deny\",\"shape\":\"bash:curl\"}]}")).RuleList);

    /// One bad rule refuses the file. Applying the rest would leave a person
    /// believing they wrote four rules while three are in force.
    [Fact]
    public void OneBadRuleRefusesTheWholeFile()
    {
        var p = Written("{\"v\":1,\"rules\":[\n"
                      + "  {\"id\":\"r-1\",\"decision\":\"deny\",\"shape\":\"bash:curl\"},\n"
                      + "  {\"id\":\"r-2\",\"decision\":\"maybe\",\"shape\":\"bash:git status\"}\n]}");
        Assert.Contains("r-2", Why(RulesStore.LoadFile(p)));
        Assert.Empty(RulesStore.LoadFile(p).RuleList);
    }

    [Fact]
    public void ARepeatedIdIsRefused() =>
        Assert.Contains("repeats an `id`", Why(RulesStore.LoadFile(Written("{\"v\":1,\"rules\":[\n"
            + "  {\"id\":\"r-1\",\"decision\":\"deny\",\"shape\":\"bash:curl\"},\n"
            + "  {\"id\":\"r-1\",\"decision\":\"deny\",\"shape\":\"bash:wget\"}\n]}"))));

    [Fact]
    public void ARelativeDirectoryIsRefused() =>
        Assert.Contains("absolute", Why(RulesStore.LoadFile(
            Written("{\"v\":1,\"rules\":[{\"id\":\"r-1\",\"decision\":\"allow\",\"shape\":\"bash:ls\",\"cwd\":\"repo\"}]}"))));

    /// The engine compares directories by component: a trailing slash or `..` would
    /// name a directory nobody wrote. Refused, with the plain spelling.
    [Fact]
    public void ADirectoryNotWrittenPlainlyIsRefused()
    {
        foreach (var cwd in new[] { "/x/repo/", "/x//repo", "/x/./repo", "/x/repo/../other" })
        {
            var p = Written($"{{\"v\":1,\"rules\":[{{\"id\":\"r-1\",\"decision\":\"allow\",\"shape\":\"bash:ls\",\"cwd\":{R.Quoted(cwd)}}}]}}");
            Assert.Contains("not written plainly", Why(RulesStore.LoadFile(p)));
        }
        Assert.Equal("/x/other", RulesStore.NormalisedCwd("/x/repo/../other"));
        Assert.Equal("/", RulesStore.NormalisedCwd("/"));
        Assert.Null(RulesStore.Validate(new RulesStore.Rule("a", "allow", "s", "/x/repo"), 0, new HashSet<string>()));
    }

    /// `Json` writes `(long)Created`; a hand-edited `1e19` must not trap the next save.
    [Fact]
    public void ACreatedTimeThatIsNotATimeIsReadAsNone()
    {
        var rule = RulesStore.Rule.FromJson(T.El("{\"id\":\"r-1\",\"decision\":\"deny\",\"shape\":\"bash:curl\",\"created\":1e19}"));
        Assert.NotNull(rule);
        Assert.Equal(0, rule!.Created);
        Assert.Equal(0, (long)rule.Json()["created"]!);
    }

    [Fact]
    public void AMissingFieldIsRefusedByName() =>
        Assert.Contains("`id`", Why(RulesStore.LoadFile(
            Written("{\"v\":1,\"rules\":[{\"decision\":\"deny\",\"shape\":\"bash:curl\"}]}"))));

    // MARK: - The three modes

    [Fact]
    public void AModeSurvivesARoundTrip()
    {
        var p = NewFile();
        Assert.True(RulesStore.Save(new[] { new RulesStore.Rule("r-w", "allow", "bash:ls", "/repo", mode: RulesStore.Mode.Watch, created: 1) }, p));
        Assert.Equal(RulesStore.Mode.Watch, RulesStore.LoadFile(p).RuleList[0].Mode);
    }

    /// A file written by hand without the field is the ordinary case, and the
    /// ordinary case is a rule that works.
    [Fact]
    public void AMissingModeMeansAnswering() =>
        Assert.Equal(RulesStore.Mode.On, RulesStore.LoadFile(
            Written("{\"v\":1,\"rules\":[{\"id\":\"r-1\",\"decision\":\"deny\",\"shape\":\"bash:curl\"}]}")).RuleList[0].Mode);

    /// A typo in `mode` must not be read as "answering". It refuses the file — the
    /// one direction a guess is not allowed to go.
    /// **F17** of the fall-through contract in `SECURITY.md`: a mode nobody can
    /// read is never read as "answering".
    [Fact]
    public void AnUnreadableModeRefusesTheFile()
    {
        var p = Written("{\"v\":1,\"rules\":[{\"id\":\"r-1\",\"decision\":\"deny\",\"shape\":\"bash:curl\",\"mode\":\"yes\"}]}");
        Assert.Contains("mode: yes", Why(RulesStore.LoadFile(p)));
        Assert.Empty(RulesStore.LoadFile(p).RuleList);
    }

    [Fact]
    public void OnlyAnAnsweringRuleAnswers()
    {
        Assert.True(new RulesStore.Rule("a", "allow", "s", "/r", mode: RulesStore.Mode.On).Answers);
        Assert.False(new RulesStore.Rule("a", "allow", "s", "/r", mode: RulesStore.Mode.Watch).Answers);
        Assert.False(new RulesStore.Rule("a", "allow", "s", "/r", mode: RulesStore.Mode.Off).Answers);
    }

    /// A new rule starts watching: an approving rule is judged on a week of what it
    /// would have done before it speaks.
    [Fact]
    public void ANewRuleFromTheSheetStartsWatching() =>
        Assert.Equal(RulesStore.Mode.Watch, new RuleText.Prefill().Mode);

    [Fact]
    public void IdsAreShortAndDistinct()
    {
        var ids = Enumerable.Range(0, 200).Select(_ => RulesStore.NewId()).ToList();
        Assert.All(ids, id => Assert.True(id.StartsWith("r-") && id.Length == 8, id));
        Assert.True(ids.Distinct().Count() > 190);   // collisions are possible, a flood of them is a bug
    }

    // MARK: - Windows directories in the file

    /// A rule written on Windows names a drive or a share. It is read, its spelling is
    /// the plain one (backslashes, no trailing separator except at a drive's root), and
    /// a drive-relative or device path is never an absolute one.
    [Fact]
    public void AWindowsDirectoryIsReadWhenWrittenPlainly()
    {
        foreach (var cwd in new[] { @"C:\work", @"C:\", @"\\server\share\proj", @"D:\src\AgentBar" })
        {
            var p = Written($"{{\"v\":1,\"rules\":[{{\"id\":\"r-1\",\"decision\":\"allow\",\"shape\":\"bash:ls\",\"cwd\":{R.Quoted(cwd)}}}]}}");
            Assert.True(RulesStore.LoadFile(p) is RulesStore.Load.Rules, $"{cwd}: {RulesStore.LoadFile(p)}");
        }
        Assert.Equal(@"C:\work", RulesStore.NormalisedCwd(@"C:\work\"));
        Assert.Equal(@"C:\work", RulesStore.NormalisedCwd("C:/work"));
        Assert.Equal(@"C:\", RulesStore.NormalisedCwd(@"C:\"));
    }

    [Fact]
    public void AWindowsDirectoryNotWrittenPlainlyIsRefused()
    {
        foreach (var cwd in new[] { @"C:\work\", @"C:\work\..\other", @"C:\work\.\x", "C:/work" })
        {
            var p = Written($"{{\"v\":1,\"rules\":[{{\"id\":\"r-1\",\"decision\":\"allow\",\"shape\":\"bash:ls\",\"cwd\":{R.Quoted(cwd)}}}]}}");
            Assert.Contains("not written plainly", Why(RulesStore.LoadFile(p)));
        }
    }

    [Fact]
    public void AnApprovalNamingNoRealDirectoryIsRefused()
    {
        foreach (var cwd in new[] { "C:work", @"\\?\C:\work", @"\\.\C:\work", @"\\server", "work" })
        {
            var p = Written($"{{\"v\":1,\"rules\":[{{\"id\":\"r-1\",\"decision\":\"allow\",\"shape\":\"bash:ls\",\"cwd\":{R.Quoted(cwd)}}}]}}");
            Assert.True(RulesStore.LoadFile(p) is RulesStore.Load.Invalid, $"should refuse: {cwd}");
        }
    }
}
