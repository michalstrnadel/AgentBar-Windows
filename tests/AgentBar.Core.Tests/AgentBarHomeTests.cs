using AgentBar.Core.Home;

namespace AgentBar.Core.Tests;

/// `AGENTBAR_HOME` moves every store at once, so what counts as a usable value is the
/// whole feature — and a value that does not count must mean `.agentbar` in the home,
/// never somewhere nobody chose.
public class AgentBarHomeTests
{
    private static Dictionary<string, string> Env(string v) => new() { [AgentBarHome.Variable] = v };

    [Fact]
    public void UnsetOrEmptyMeansTheDefault()
    {
        Assert.Null(AgentBarHome.Override(new Dictionary<string, string>()));
        Assert.Null(AgentBarHome.Override(Env("")));
    }

    [Fact]
    public void ARelativePathIsNotAPlaceAnybodyChose()
    {
        Assert.Null(AgentBarHome.Override(Env("sandbox")));
        Assert.Null(AgentBarHome.Override(Env("~/sandbox")));
        if (OperatingSystem.IsWindows())
        {
            Assert.Null(AgentBarHome.Override(Env(@"\sandbox")));   // rooted, but on whichever drive is current
            Assert.Null(AgentBarHome.Override(Env("C:sandbox")));
        }
    }

    [Fact]
    public void AnAbsolutePathIsTakenPlainly()
    {
        var root = Path.GetTempPath();
        var ab = Path.Combine(root, "ab");
        Assert.Equal(ab, AgentBarHome.Override(Env(ab + Path.DirectorySeparatorChar)));
        Assert.Equal(ab, AgentBarHome.Override(Env(Path.Combine(root, "x", "..", "ab"))));
    }

    /// A test that hands a function its own home means that home, whatever the process
    /// running the tests was started with.
    [Fact]
    public void ATemporaryHomeIsNeverRedirected()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"h-{Guid.NewGuid():N}");
        Assert.Equal(Path.Combine(tmp, ".agentbar"), AgentBarHome.Root(tmp));
        Assert.Equal(Path.Combine(tmp, ".agentbar", "state.d"), AgentBarHome.StateDir(tmp));
    }

    /// Every store hangs off the one root, so moving it moves all of them.
    [Fact]
    public void EveryStoreLivesUnderTheRoot()
    {
        var root = AgentBarHome.Root();
        foreach (var p in new[]
                 {
                     AgentBarHome.StateDir(), AgentBarHome.RequestsDir(), AgentBarHome.AnswersDir(),
                     AgentBarHome.ModsDir(), AgentBarHome.WatcherFile(), AgentBarHome.AppPathFile(),
                     Sessions.SessionStore.DefaultStateDir, Requests.RequestStore.DefaultRequestsDir,
                     Requests.RequestStore.DefaultAnswersDir, Sessions.ModSidecars.DefaultDirectory,
                 })
            Assert.StartsWith(root + Path.DirectorySeparatorChar, p);
    }
}
