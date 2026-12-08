using AgentBar.Core.Rules;
using static AgentBar.Core.Tests.Rules.R;

namespace AgentBar.Core.Tests.Rules;

/// Where Windows paths differ from the ones the Swift tables were written for: drive
/// letters, backslashes, case, shares, and the second spellings NTFS accepts for one
/// file. Every case either keeps an approval inside the one directory a rule names or
/// sends the request to the human; none of them may widen what a rule approves.
/// These run on any host — the containment is textual, and the disk is consulted only
/// for links, which a path that does not exist does not have.
public class WindowsPathTests
{
    private const string Work = @"C:\work";

    // MARK: - Containment

    [Theory]
    [InlineData(@"C:\work", @"C:\work", true)]
    [InlineData(@"C:\work\src\a.cs", @"C:\work", true)]
    [InlineData(@"c:\WORK\Src", @"C:\work", true)]            // one folder, two spellings
    [InlineData("C:/work/src", @"C:\work", true)]              // either separator
    [InlineData(@"C:\workshop", @"C:\work", false)]            // never a prefix match
    [InlineData(@"C:\workshop\a.cs", @"C:\work", false)]
    [InlineData(@"C:\wor", @"C:\work", false)]
    [InlineData(@"D:\work\src", @"C:\work", false)]            // another drive
    [InlineData(@"C:\", @"C:\work", false)]
    [InlineData("/work/src", @"C:\work", false)]               // different kinds never nest
    [InlineData(@"C:\work\src", "/work", false)]
    [InlineData(@"\\server\share\proj\x", @"\\server\share\proj", true)]
    [InlineData(@"\\SERVER\Share\proj\x", @"\\server\share\proj", true)]
    [InlineData(@"\\server\share\projx", @"\\server\share\proj", false)]
    [InlineData(@"\\server\other\proj", @"\\server\share\proj", false)]
    [InlineData(@"\\other\share\proj", @"\\server\share\proj", false)]
    public void ContainmentIsByComponentAndWithoutCaseOnWindowsPaths(string path, string @base, bool inside) =>
        Assert.Equal(inside, RulePath.IsInside(path, @base));

    [Fact]
    public void DotDotIsAppliedBeforeContainment()
    {
        Assert.False(RulePath.DirectoryIsWithin(@"C:\work\..\workshop", Work));
        Assert.True(RulePath.DirectoryIsWithin(@"C:\work\src\..\lib", Work));
        Assert.False(RulePath.DirectoryIsWithin(@"C:\work\..\..\..", Work));
    }

    [Theory]
    [InlineData("C:work")]                 // relative to the drive's current folder
    [InlineData(@"\\?\C:\work")]           // device namespace: no normalisation at all
    [InlineData(@"\\.\C:\work")]
    [InlineData("//./pipe/x")]
    [InlineData(@"\\server")]              // a server with no share
    [InlineData(@"HKLM:\Software")]        // a PowerShell drive
    [InlineData(@"Env:\Path")]
    public void APathThisCodeCannotReadIsNeverAnAbsoluteDirectory(string path)
    {
        Assert.False(RulePath.DirectoryIsWithin(path, Work));
        Assert.False(RulePath.IsInside(path, path));
        Assert.Equal(RulePath.Kind.Unreadable, RulePath.KindOf(path));
    }

    // MARK: - A rule's directory

    [Theory]
    [InlineData(@"C:\work", true)]
    [InlineData(@"C:\Work\src", true)]
    [InlineData(@"c:\work\src\deep", true)]
    [InlineData(@"C:\workshop", false)]
    [InlineData(@"C:\work-old", false)]
    [InlineData(@"D:\work", false)]
    [InlineData("/c/work", false)]          // MSYS spelling: not translated, so outside
    public void AnApprovalIsHeldToTheDirectoryItNames(string cwd, bool answers)
    {
        var v = RuleEngine.VerdictFor(Request(cwd: cwd), cwd, new[] { Allow("bash:git status", cwd: Work) });
        Assert.Equal(answers ? "allow" : null, v?.Behavior);
    }

    [Fact]
    public void AShareIsADirectoryLikeAnyOther()
    {
        const string share = @"\\server\share\proj";
        Assert.Equal("allow", RuleEngine.VerdictFor(Request(cwd: share + @"\src"), share + @"\src",
            new[] { Allow("bash:git status", cwd: share) })?.Behavior);
        Assert.Null(RuleEngine.VerdictFor(Request(cwd: share + "x"), share + "x",
            new[] { Allow("bash:git status", cwd: share) }));
    }

    // MARK: - Paths an approval never reaches

    [Theory]
    [InlineData(@"src\Program.cs")]
    [InlineData("src/Program.cs")]
    [InlineData(@"C:\work\src\Program.cs")]
    [InlineData(@"c:\WORK\src\Program.cs")]
    public void APathInsideTheDirectoryIsFine(string path) =>
        Assert.Null(RuleEngine.RefusalInPath(path, Work));

    [Theory]
    [InlineData(@"C:\workshop\a.cs")]
    [InlineData(@"..\workshop\a.cs")]
    [InlineData(@"D:\work\a.cs")]
    [InlineData(@"\\server\share\a.cs")]
    [InlineData(@"\work\a.cs")]                                  // root of the current drive
    [InlineData("/c/work/a.cs")]                                 // MSYS, untranslated
    [InlineData(@"C:\Users\me\.ssh\id_rsa")]
    [InlineData(@"C:\work\.GIT\HOOKS\pre-commit")]               // case does not hide it
    [InlineData(@"C:\work\.Git\Config")]
    [InlineData(@"C:\work\.ENV")]
    [InlineData(@"C:\work\.claude\settings.json")]
    [InlineData(@"C:\work\.vscode\tasks.json")]
    [InlineData(@"C:\Users\me\AppData\Roaming\Code\User\settings.json")]
    [InlineData(@"C:\Windows\System32\drivers\etc\hosts")]
    [InlineData(@"C:\Program Files\Git\etc\gitconfig")]
    [InlineData(@"C:\ProgramData\x")]
    [InlineData(@"C:\Users\me\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup\x.lnk")]
    [InlineData(@"C:\work\cert.PFX")]
    [InlineData(@"C:\work\key.ppk")]
    public void APathAnApprovalNeverReachesIsRefused(string path) =>
        Assert.NotNull(RuleEngine.RefusalInPath(path, Work));

    /// NTFS answers to more than one name for a file. Each second spelling is a way
    /// past a table written in first spellings, so each is refused on its own.
    [Theory]
    [InlineData(@"C:\work\notes.txt:hidden")]                    // alternate data stream
    [InlineData(@"C:\work\.env::$DATA")]
    [InlineData(@"C:\work\.env.")]                               // trailing dot dropped
    [InlineData(@"C:\work\.env ")]                               // trailing space dropped
    [InlineData(@"C:\work\GIT~1\hooks\x")]                       // 8.3 short name
    [InlineData(@"C:\work\SETTIN~1.JSO")]
    [InlineData(@"C:\work\NUL")]                                 // DOS devices
    [InlineData(@"C:\work\con.txt")]
    [InlineData(@"C:\work\COM1")]
    [InlineData(@"C:\work\lpt1.log")]
    [InlineData("C:work\\a.cs")]                                 // drive-relative
    [InlineData(@"\\?\C:\work\a.cs")]                            // device namespace
    public void ASecondSpellingOfAFileIsRefused(string path) =>
        Assert.NotNull(RuleEngine.RefusalInPath(path, Work));

    // MARK: - Commands in a Windows directory

    [Theory]
    [InlineData("git status")]
    [InlineData("git log --oneline -5")]
    [InlineData("dotnet build")]
    [InlineData("cat src/Program.cs")]
    [InlineData("ls")]
    public void OrdinaryWorkInAWindowsDirectoryIsApproved(string line) =>
        Assert.Null(RuleEngine.RefusalInCommand(line, Work));

    [Theory]
    [InlineData(@"type C:\workshop\x.txt")]
    [InlineData(@"cat src\Program.cs")]                         // a backslash is an escape to a shell
    [InlineData("cat %USERPROFILE%/.ssh/id_rsa")]                // cmd rewrites %…%
    [InlineData("echo ^& calc")]                                 // cmd's escape
    [InlineData("cat @args.txt")]                                // PowerShell splat / response file
    [InlineData("del /s /q build")]
    [InlineData("rd /s /q build")]
    [InlineData("Remove-Item -Recurse build")]
    [InlineData("remove-item build -Force")]
    [InlineData("powershell -Command Get-ChildItem")]
    [InlineData("pwsh -c ls")]
    [InlineData("cmd /c dir")]
    [InlineData("CMD.EXE /c dir")]                               // case and extension fold
    [InlineData("Invoke-WebRequest https://example.com")]
    [InlineData("iwr https://example.com")]
    [InlineData("reg add HKCU\\Software\\x")]
    [InlineData("icacls build /grant Everyone:F")]
    [InlineData("runas /user:admin cmd")]
    [InlineData("C:/Windows/System32/curl.exe https://x")]
    [InlineData("cat C:/work/.git/config")]
    [InlineData("cat C:/WORK/.GIT/CONFIG")]
    public void WhatAnApprovalNeverTakesInAWindowsDirectoryIsRefused(string line) =>
        Assert.NotNull(RuleEngine.RefusalInCommand(line, Work));

    /// No directory that can be read means no approval: a drive-relative or device
    /// cwd is not a place anybody can be sure of.
    [Theory]
    [InlineData("C:work")]
    [InlineData(@"\\?\C:\work")]
    [InlineData("")]
    public void AnUnreadableDirectoryApprovesNothing(string cwd)
    {
        Assert.NotNull(RuleEngine.RefusalInCommand("git status", cwd));
        Assert.Null(RuleEngine.VerdictFor(Request(cwd: cwd), cwd, new[] { Allow("bash:git status", cwd: Work) }));
    }
}
