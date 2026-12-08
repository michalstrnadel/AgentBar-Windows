using System.Diagnostics;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Tests;

/// Collision Radar: two live sessions on one file, or in one checkout. Found across
/// agents, not fooled by spellings or worktrees, gone once it is old or a session has
/// ended — and only ever a line on the row.
public class CollisionsTests
{
    /// A real folder of its own per test: they run in parallel.
    private sealed class Sandbox : IDisposable
    {
        private readonly TempDir _dir = new("collisions");
        public string Root => _dir.Path;
        public void Dispose() => _dir.Dispose();

        /// A checkout: a folder with a `.git` directory.
        public string Repo(string name)
        {
            var dir = Path.Combine(Root, name);
            Directory.CreateDirectory(Path.Combine(dir, ".git"));
            return dir;
        }

        /// A linked worktree: a folder whose `.git` is a file pointing back.
        public string Worktree(string name, string repo)
        {
            var dir = Path.Combine(Root, name);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, ".git"), $"gitdir: {repo}/.git/worktrees/{name}\n");
            return dir;
        }

        public void FileAt(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "x");
        }

        /// A row as a hook writes it, read back through the real decoder.
        public Session Row(string id, string agent, string cwd, (string Path, double Ts)[]? edits = null,
                               string state = "tool", string project = "webshop", int pid = 0, double ts = 5_000,
                               string entrypoint = "")
        {
            var o = new
            {
                agent, state, project, cwd, ts, pid, started = true, entrypoint,
                edits = (edits ?? Array.Empty<(string, double)>()).Select(e => new { path = e.Path, ts = e.Ts }).ToArray(),
            };
            var path = T.WriteJson(Path.Combine(Root, "state"), $"{id}.json", o);
            return Session.FromFile(path)!;
        }
    }

    private static Dictionary<string, Collisions.Mark> Detect(IReadOnlyList<Session> s, double now = 5_000) =>
        Collisions.Detect(s, now, Collisions.PathQuestions.Disk, _ => true);

    private static string P(params string[] parts) => Path.Combine(parts);

    // MARK: - Files

    [Fact]
    public void TwoAgentsOnOneFileCollide()
    {
        using var box = new Sandbox();
        var repo = box.Repo("webshop");
        box.FileAt(P(repo, "src", "auth.ts"));
        var claude = box.Row("a", "claude", repo, new[] { (P(repo, "src", "auth.ts"), 4_700.0) });
        var codex = box.Row("b", "codex", repo, new[] { (P(repo, "src", "auth.ts"), 4_820.0) });
        var marks = Detect(new[] { claude, codex });
        Assert.Equal(Collisions.Kind.File, marks["a"].Kind);
        Assert.Equal("also editing auth.ts: Codex · webshop", marks["a"].Note);
        Assert.Equal("b", marks["a"].Target);
        Assert.Equal("also editing auth.ts: Claude · webshop", marks["b"].Note);
        Assert.Equal("a", marks["b"].Target);
    }

    [Fact]
    public void TwoSessionsOfOneAgentAreToldApart()
    {
        using var box = new Sandbox();
        var repo = box.Repo("api");
        var a = box.Row("a", "claude", repo, new[] { (P(repo, "x.swift"), 4_900.0) }, project: "api");
        var b = box.Row("b", "claude", repo, new[] { (P(repo, "x.swift"), 4_950.0) }, project: "api");
        Assert.Equal("also editing x.swift: another Claude · api", Detect(new[] { a, b })["a"].Note);
    }

    /// A symbolic link and `..` in the middle: one file.
    [Fact]
    public void SpellingsOfOneFileAreOneFile()
    {
        using var box = new Sandbox();
        var repo = box.Repo("real");
        box.FileAt(P(repo, "Sources", "Auth.swift"));
        var link = P(box.Root, "link");
        try { Directory.CreateSymbolicLink(link, repo); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }   // no link privilege (Windows without Developer Mode)
        var a = box.Row("a", "claude", repo, new[] { (P(link, "Sources", "..", "Sources", "Auth.swift"), 4_800.0) });
        var b = box.Row("b", "codex", repo, new[] { (P(repo, "Sources", "Auth.swift"), 4_900.0) });
        var marks = Detect(new[] { a, b });
        Assert.Equal(Collisions.Kind.File, marks["a"].Kind);
        Assert.Equal(Collisions.Kind.File, marks["b"].Kind);
        // A file deleted since still names the same place, through its folder.
        Assert.Equal(P(Collisions.Canonical(repo), "Sources", "Gone.swift"), Collisions.Canonical(P(link, "Sources", "Gone.swift")));
    }

    /// The temp folder itself may sit behind a link (macOS: `/var` → `/private/var`).
    [Fact]
    public void TheCanonicalPathOfAnExistingFolderIsStable()
    {
        using var box = new Sandbox();
        var repo = box.Repo("r");
        Assert.Equal(Collisions.Canonical(repo), Collisions.Canonical(P(repo, "x", "..")));
        Assert.Equal(Collisions.Canonical(repo), Collisions.Canonical(Collisions.Canonical(repo)));
    }

    // MARK: - Trees

    /// Separate worktrees are how parallel agents should run: neither the same relative
    /// file nor the same repository makes them collide.
    [Fact]
    public void WorktreesOfOneRepoDoNotCollide()
    {
        using var box = new Sandbox();
        var repo = box.Repo("app");
        var wt = box.Worktree("app-feature", repo);
        var a = box.Row("a", "claude", repo, new[] { (P(repo, "src", "auth.ts"), 4_900.0) });
        var b = box.Row("b", "codex", wt, new[] { (P(wt, "src", "auth.ts"), 4_950.0) });
        Assert.Empty(Detect(new[] { a, b }));
        // A worktree nested inside the checkout (`.claude/worktrees/…`) is its own tree too.
        var nested = box.Worktree(P("app", ".claude", "worktrees", "agent-1"), repo);
        var c = box.Row("c", "claude", nested, new[] { (P(nested, "README.md"), 4_950.0) });
        Assert.Empty(Detect(new[] { a, c }));
    }

    [Fact]
    public void OneCheckoutTwoFilesIsATreeOverlap()
    {
        using var box = new Sandbox();
        var repo = box.Repo("shop");
        var a = box.Row("a", "claude", repo, new[] { (P(repo, "src", "cart.ts"), 4_900.0) }, project: "shop");
        var b = box.Row("b", "codex", P(repo, "src"), new[] { (P(repo, "src", "pay.ts"), 4_950.0) }, project: "shop");
        var marks = Detect(new[] { a, b });
        Assert.Equal(Collisions.Kind.Tree, marks["a"].Kind);
        Assert.Equal("same working tree: Codex · shop", marks["a"].Note);
        Assert.Equal(Collisions.Canonical(repo), marks["a"].Path);
        Assert.Equal(Collisions.Kind.Tree, marks["b"].Kind);
    }

    /// The same file outranks the same tree; a third session in the tree on another
    /// file gets the quieter mark, naming both.
    [Fact]
    public void AFileCollisionOutranksATreeOverlap()
    {
        using var box = new Sandbox();
        var repo = box.Repo("shop");
        var a = box.Row("a", "claude", repo, new[] { (P(repo, "auth.ts"), 4_900.0) });
        var b = box.Row("b", "codex", repo, new[] { (P(repo, "auth.ts"), 4_960.0) });
        var c = box.Row("c", "claude", repo, new[] { (P(repo, "other.ts"), 4_950.0) });
        var marks = Detect(new[] { a, b, c });
        Assert.Equal(Collisions.Kind.File, marks["a"].Kind);
        Assert.Equal(Collisions.Kind.File, marks["b"].Kind);
        Assert.Equal(Collisions.Kind.Tree, marks["c"].Kind);
        Assert.Equal(new[] { "b", "a" }, marks["c"].Others.Select(o => o.Id));   // newest first
        Assert.Equal("same working tree: Codex · webshop +1", marks["c"].Note);
    }

    /// An agent that reports no edits counts in its directory's tree while it works —
    /// and not once it stops.
    [Fact]
    public void AnAgentWithoutEditsCountsWhileWorking()
    {
        using var box = new Sandbox();
        var repo = box.Repo("site");
        var claude = box.Row("a", "claude", repo, new[] { (P(repo, "index.html"), 4_900.0) });
        var gemini = box.Row("g", "gemini", P(repo, "docs"), state: "thinking");
        Directory.CreateDirectory(P(repo, "docs"));
        Assert.Equal(Collisions.Kind.Tree, Detect(new[] { claude, gemini })["g"].Kind);
        Assert.Equal("same working tree: Gemini · webshop", Detect(new[] { claude, gemini })["a"].Note);
        var resting = box.Row("g", "gemini", repo, state: "done");
        Assert.Empty(Detect(new[] { claude, resting }));
        // A Claude session that has not edited yet is not "editing" just by working.
        var idle = box.Row("c", "claude", repo, state: "thinking");
        Assert.Empty(Detect(new[] { claude, idle }));
    }

    // MARK: - Time and liveness

    [Fact]
    public void EditsTooFarApartOrTooOldDoNotCount()
    {
        using var box = new Sandbox();
        var repo = box.Repo("r");
        var f = P(repo, "a.swift");
        // Eleven minutes apart: the window is ten.
        var a = box.Row("a", "claude", repo, new[] { (f, 4_000.0) });
        var b = box.Row("b", "codex", repo, new[] { (f, 4_660.0) });
        Assert.NotEqual((Collisions.Kind?)Collisions.Kind.File, Detect(new[] { a, b }, 4_700).GetValueOrDefault("a")?.Kind);
        // Close together, but the later one is older than `Fresh`: old news.
        var c = box.Row("c", "claude", repo, new[] { (f, 4_000.0) });
        var d = box.Row("d", "codex", repo, new[] { (f, 4_100.0) });
        Assert.Equal(Collisions.Kind.File, Detect(new[] { c, d }, 4_100 + Collisions.Fresh - 1)["c"].Kind);
        Assert.Empty(Detect(new[] { c, d }, 4_100 + Collisions.Fresh + 1));
    }

    [Fact]
    public void EndedCloudAndDemoSessionsAreIgnored()
    {
        using var box = new Sandbox();
        var repo = box.Repo("r");
        var now = T.Now;
        var f = P(repo, "a.swift");
        // A process that has exited: its pid is what the store prunes rows by.
        var exe = OperatingSystem.IsWindows() ? "cmd.exe" : "/usr/bin/true";
        using var p = Process.Start(new ProcessStartInfo(exe, OperatingSystem.IsWindows() ? "/c exit" : "") { UseShellExecute = false })!;
        p.WaitForExit();
        var gonePid = p.Id;
        var gone = box.Row("gone", "codex", repo, new[] { (f, now - 30) }, pid: gonePid, ts: now);
        var alive = box.Row("alive", "claude", repo, new[] { (f, now - 60) }, pid: Environment.ProcessId, ts: now);
        Assert.Empty(Collisions.Detect(new[] { gone, alive }, now, Collisions.PathQuestions.Disk));
        var cloud = box.Row("cloud", "codex", repo, new[] { (f, now - 30) }, ts: now, entrypoint: "cloud");
        Assert.Empty(Collisions.Detect(new[] { cloud, alive }, now, Collisions.PathQuestions.Disk));
        var demo = box.Row(Collisions.DemoSessionId, "claude", repo, new[] { (f, now - 30) }, ts: now);
        Assert.Empty(Collisions.Detect(new[] { demo, alive }, now, Collisions.PathQuestions.Disk));
    }

    // MARK: - Rows

    [Fact]
    public void TheRowsCarryItAndTheSwitchTakesItOff()
    {
        using var box = new Sandbox();
        var repo = box.Repo("r");
        var a = box.Row("a", "claude", repo, new[] { (P(repo, "a.swift"), 4_900.0) });
        var b = box.Row("b", "codex", repo, new[] { (P(repo, "a.swift"), 4_950.0) });
        var on = Collisions.Apply(new[] { a, b }, 5_000, true, Collisions.PathQuestions.Disk, _ => true);
        Assert.All(on, s => Assert.Equal(Collisions.Kind.File, s.Collision?.Kind));
        var off = Collisions.Apply(on, 5_000, false, Collisions.PathQuestions.Disk, _ => true);
        Assert.All(off, s => Assert.Null(s.Collision));
        // The click goes to the other session — never the row's own — and the tooltip
        // says nothing is paused or answered.
        Assert.Equal("b", on.First(s => s.Id == "a").Collision?.Target);
        Assert.Contains("Nothing is paused or answered", on[0].Collision!.Tooltip(5_000));
    }

    // MARK: - Banners

    [Fact]
    public void EachFilePairIsOnePairFromEitherRow()
    {
        using var box = new Sandbox();
        var repo = box.Repo("r");
        var a = box.Row("a", "claude", repo, new[] { (P(repo, "auth.ts"), 4_900.0) });
        var b = box.Row("b", "codex", repo, new[] { (P(repo, "auth.ts"), 4_950.0) });
        var rows = Collisions.Apply(new[] { a, b }, 5_000, true, Collisions.PathQuestions.Disk, _ => true);
        var pair = Assert.Single(Collisions.Pairs(rows));
        Assert.Equal("b", pair.Later.Id);     // the later edit may have written over the other
        Assert.Equal("a", pair.Earlier.Id);
        // A tree overlap is never a pair.
        var c = box.Row("c", "claude", repo, new[] { (P(repo, "x.ts"), 4_900.0) });
        var d = box.Row("d", "codex", repo, new[] { (P(repo, "y.ts"), 4_950.0) });
        Assert.Empty(Collisions.Pairs(Collisions.Apply(new[] { c, d }, 5_000, true, Collisions.PathQuestions.Disk, _ => true)));
    }
}

/// Crossed paths: two sessions on one file within minutes. Found, worded — and nothing
/// more than that. The live rows are `CollisionsTests`.
public class FlybyTests
{
    private static Flyby.EditEvent E(double ts, string path, string session, string agent = "claude") => new(ts, path, session, agent);
    private static string R(string rel) => Path.Combine(Path.GetTempPath(), "r", rel);

    [Fact]
    public void TwoSessionsOnOneFileWithinTheWindowCross()
    {
        var c = Flyby.Pairs(new[] { E(1_000, R("Sources/Auth.swift"), "a", "claude"), E(1_240, R("Sources/Auth.swift"), "b", "codex") });
        var x = Assert.Single(c);
        Assert.Equal(240, x.Gap);
        Assert.Equal("Auth.swift", x.File);
        Assert.Equal("Codex and Claude both edited Auth.swift, 4 min apart", x.Sentence());
    }

    [Fact]
    public void OneSessionOrAFarApartPairDoesNot()
    {
        Assert.Empty(Flyby.Pairs(new[] { E(0, R("a.swift"), "a"), E(60, R("a.swift"), "a") }));
        Assert.Empty(Flyby.Pairs(new[] { E(0, R("a.swift"), "a"), E(601, R("a.swift"), "b") }));
        Assert.Empty(Flyby.Pairs(new[] { E(0, R("a.swift"), "a"), E(60, R("b.swift"), "b") }));
    }

    /// However each writer spelled it, it is the same file on a case-insensitive disk.
    [Fact]
    public void PathsAreComparedNormalised()
    {
        var c = Flyby.Pairs(new[] { E(0, R("src/../Auth.swift"), "a"), E(30, R("AUTH.swift"), "b", "codex") });
        Assert.Equal("Codex and Claude both edited Auth.swift, under a minute apart", Assert.Single(c).Sentence());
    }

    [Fact]
    public void EachPairOfSessionsCountsOncePerFileAtItsClosest()
    {
        var c = Flyby.Pairs(new[] { E(0, R("a"), "x"), E(300, R("a"), "y", "codex"), E(400, R("a"), "x"), E(420, R("a"), "y", "codex") });
        Assert.Equal(20, Assert.Single(c).Gap);
        Assert.Equal("Two Claude sessions", Flyby.Who("claude", "claude"));
    }

    /// The ring is anybody's to write: only absolute paths with a real time.
    [Fact]
    public void TheEditsRingIsReadWithCare()
    {
        var a = R("a.swift");
        var s = T.Row(new
        {
            agent = "claude", state = "tool", ts = 5_000,
            edits = new object[]
            {
                new { path = a, ts = 4_000 }, new { path = "relative.swift", ts = 4_000 },
                new { path = R("b.swift"), ts = 1e300 }, new { path = R("\nc"), ts = 4_000 }, new { ts = 4_000 },
            },
        });
        Assert.Equal(new[] { new WorkSpans.Edit(4_000, a) }, s.Edits);
    }
}
