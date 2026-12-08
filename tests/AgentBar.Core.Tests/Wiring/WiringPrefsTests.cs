using AgentBar.Core.Wiring;

namespace AgentBar.Core.Tests.Wiring;

/// `.agentbar\wire-disabled` is shared with the CLI, so its reading rules are the
/// contract: one id per line, `#` starts a comment, blanks and junk are ignored, and
/// an id this build does not know survives a save.
public class WiringPrefsTests : IDisposable
{
    private readonly TempHome _home = new("agentbar-wiring");

    public void Dispose() => _home.Dispose();

    [Fact]
    public void ParsesIdsCommentsAndBlankLines()
    {
        const string text = "# Agents AgentBar leaves unwired\ncursor\n\n  Gemini   # trailing comment, any case\n\tqwen\r\n#codex\nnot an id\n../etc\nfuture-agent";
        Assert.True(WiringPrefs.Parse(text).SetEquals(new[] { "cursor", "gemini", "qwen", "future-agent" }));
        Assert.Empty(WiringPrefs.Parse(""));
    }

    [Fact]
    public void AMissingFileDisablesNothing()
    {
        Assert.Empty(WiringPrefs.Load(_home.Path));
        Assert.False(WiringPrefs.IsDisabled("claude", _home.Path));
    }

    [Fact]
    public void SaveRoundTripsAndKeepsUnknownIds()
    {
        _home.Put(".agentbar/wire-disabled", "future-agent\n");
        WiringPrefs.Set("cursor", disabled: true, _home.Path);
        Assert.True(WiringPrefs.Load(_home.Path).SetEquals(new[] { "cursor", "future-agent" }));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead,
                         File.GetUnixFileMode(WiringPrefs.Url(_home.Path)));
        var text = _home.Read(".agentbar/wire-disabled")!;
        Assert.StartsWith("#", text);
        Assert.EndsWith("cursor\nfuture-agent\n", text);

        WiringPrefs.Set("cursor", disabled: false, _home.Path);
        WiringPrefs.Set("future-agent", disabled: false, _home.Path);
        // Nothing disabled has one spelling on disk: no file.
        Assert.False(File.Exists(WiringPrefs.Url(_home.Path)));
    }

    /// Whether reading the file strips a byte-order mark depends on the reader, so
    /// `Parse` drops it itself.
    [Fact]
    public void AByteOrderMarkInFrontIsNotPartOfTheFirstId() =>
        Assert.True(WiringPrefs.Parse("\uFEFFcursor\ngemini\n").SetEquals(new[] { "cursor", "gemini" }));
}
