using AgentBar.Core.Extras;

namespace AgentBar.Core.Tests.Extras;

/// The swap script is the one piece of the updater that runs after the app is gone, so
/// it is also the one piece nobody ever sees fail. It is cmd, so it cannot run here;
/// these pin the properties the macOS tests prove by running it: paths reach it only as
/// arguments, the old files are backed up first and put back when the new copy does not
/// stay up, and nothing is deleted before the new copy is seen running.
public sealed class UpdateInstallationTests
{
    private static readonly string S = UpdateInstallation.SwapScript;

    [Fact]
    public void PathsAreArgumentsNeverInterpolated()
    {
        Assert.DoesNotContain(":\\", S);
        Assert.DoesNotContain("AgentBar.exe", S);
        foreach (var n in Enumerable.Range(1, 6)) Assert.Contains($"%~{n}", S);
        Assert.DoesNotContain("%~7", S);
        Assert.Contains("DisableDelayedExpansion", S);
    }

    [Fact]
    public void TheBackupComesBeforeTheCopyAndTheDeleteAfterTheNewCopyRuns()
    {
        var backup = S.IndexOf("robocopy \"%~3\" \"%~6\"", StringComparison.Ordinal);
        var copy = S.IndexOf("robocopy \"%~2\" \"%~3\"", StringComparison.Ordinal);
        var start = S.IndexOf("start \"\" \"%~4\" --background", StringComparison.Ordinal);
        var check = S.IndexOf("IMAGENAME eq %~nx4", StringComparison.Ordinal);
        var sweep = S.IndexOf("rmdir /S /Q \"%~6\"", StringComparison.Ordinal);
        Assert.True(backup >= 0 && backup < copy && copy < start && start < check && check < sweep);
    }

    [Fact]
    public void AFailedCopyOrANewCopyThatDiesRestoresTheOldOne()
    {
        Assert.Contains("if errorlevel 8 goto restore", S);
        Assert.Contains("|| goto restore", S);
        var restore = S.IndexOf(":restore", StringComparison.Ordinal);
        Assert.True(restore > 0);
        Assert.Contains("robocopy \"%~6\" \"%~3\"", S[restore..]);
        // No backup, no copy: the old files are untouched and simply started again.
        Assert.Contains("if errorlevel 8 goto keepold", S);
        // The staging dir is kept after a failure so it can be looked at.
        Assert.DoesNotContain("rmdir /S /Q \"%~5\"", S[restore..]);
    }

    [Fact]
    public void ArgumentsAreInScriptOrder() =>
        Assert.Equal(new[] { "42", "C:\\t\\app", "C:\\AgentBar", "C:\\AgentBar\\AgentBar.exe", "C:\\t", "C:\\b" },
            UpdateInstallation.Arguments(42, "C:\\t\\app", "C:\\AgentBar", "C:\\AgentBar\\AgentBar.exe", "C:\\t", "C:\\b"));

    /// A space in the name is not an accident: it is how a real install path behaves.
    [Fact]
    public void TheCommandLineQuotesEveryPathAndWrapsThemOnce()
    {
        var line = UpdateInstallation.CommandLine("C:\\Temp\\swap.cmd", new[] { "42", "C:\\Program Files\\AgentBar" });
        Assert.Equal("/d /s /c \"\"C:\\Temp\\swap.cmd\" \"42\" \"C:\\Program Files\\AgentBar\"\"", line);
    }

    [Theory]
    [InlineData("C:\\Users\\%USERNAME%\\x")]
    [InlineData("C:\\a\"b")]
    [InlineData("C:\\a\nb")]
    [InlineData("")]
    public void APathCmdCouldMisreadIsRefused(string path)
    {
        Assert.False(UpdateInstallation.SafeForScript(path));
        Assert.Null(UpdateInstallation.CommandLine("C:\\swap.cmd", new[] { path }));
    }

    [Fact]
    public void OrdinaryPathsAreSafe() =>
        Assert.True(UpdateInstallation.SafeForScript("C:\\Users\\Jan Novák\\AppData\\Local\\AgentBar & Co"));
}
