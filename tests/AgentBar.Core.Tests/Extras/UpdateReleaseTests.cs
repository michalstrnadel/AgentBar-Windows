using AgentBar.Core.Extras;

namespace AgentBar.Core.Tests.Extras;

/// Reading GitHub's latest-release payload: the tag, the zip for this PC, and the
/// SHA-256 the release lists for it.
public sealed class UpdateReleaseTests
{
    private static readonly string Sha = new('c', 64);

    private static string Payload(string assets, string tag = "v1.2.0") =>
        $$"""{"tag_name":"{{tag}}","body":"Notes","assets":[{{assets}}]}""";

    private static string Asset(string name, string? digest = null) =>
        $$"""{"name":"{{name}}","browser_download_url":"https://example.invalid/{{name}}"{{(digest is null ? "" : $",\"digest\":\"{digest}\"")}}}""";

    [Fact]
    public void ReadsTagWithOrWithoutV()
    {
        Assert.Equal("1.2.0", UpdateRelease.Parse(Payload(""))!.Version);
        var r = UpdateRelease.Parse(Payload("", tag: "1.3.0"))!;
        Assert.Equal("1.3.0", r.Version);
        Assert.Equal("1.3.0", r.Tag);
        Assert.Equal("Notes", r.Body);
        Assert.Null(r.Asset);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"tag_name\":7}")]
    [InlineData("{\"tag_name\":\"\"}")]
    public void AnythingButAReleaseIsNull(string json) => Assert.Null(UpdateRelease.Parse(json));

    [Fact]
    public void GitHubsDigestIsTheListedChecksum()
    {
        var r = UpdateRelease.Parse(Payload(Asset("AgentBar-win-x64.zip", "sha256:" + Sha.ToUpperInvariant())))!;
        Assert.Equal("AgentBar-win-x64.zip", r.Asset!.Name);
        Assert.Equal("https://example.invalid/AgentBar-win-x64.zip", r.Asset.Url);
        Assert.Equal(Sha, r.Asset.Sha256);
        Assert.Null(r.ChecksumUrl);
    }

    [Fact]
    public void ASidecarIsFoundWhenThereIsNoDigest()
    {
        var r = UpdateRelease.Parse(Payload(Asset("AgentBar-win-x64.zip") + "," + Asset("AgentBar-win-x64.zip.sha256")))!;
        Assert.Null(r.Asset!.Sha256);
        Assert.Equal("https://example.invalid/AgentBar-win-x64.zip.sha256", r.ChecksumUrl);
        var sums = UpdateRelease.Parse(Payload(Asset("AgentBar-win-x64.zip") + "," + Asset("SHA256SUMS")))!;
        Assert.Equal("SHA256SUMS", sums.ChecksumName);
    }

    [Fact]
    public void AMalformedDigestIsNoDigest()
    {
        Assert.Null(UpdateRelease.DigestField("sha512:" + Sha));
        Assert.Null(UpdateRelease.DigestField("sha256:xyz"));
        Assert.Null(UpdateRelease.DigestField(null));
        Assert.Equal(Sha, UpdateRelease.DigestField("SHA256:" + Sha));
    }

    [Fact]
    public void PrefersAWindowsZipForThisArchitecture()
    {
        var names = new[] { "AgentBar.app.zip", "AgentBar-win-arm64.zip", "AgentBar-win-x64.zip", "notes.txt" };
        Assert.Equal("AgentBar-win-x64.zip", UpdateRelease.PickAsset(names, "x64"));
        Assert.Equal("AgentBar-win-arm64.zip", UpdateRelease.PickAsset(names, "arm64"));
        Assert.Equal("AgentBar.zip", UpdateRelease.PickAsset(new[] { "AgentBar.zip", "AgentBar.zip.sha256" }, "x64"));
        // A build for another architecture would not start here.
        Assert.Null(UpdateRelease.PickAsset(new[] { "AgentBar-win-arm64.zip" }, "x64"));
        Assert.Null(UpdateRelease.PickAsset(new[] { "AgentBar.msi" }, "x64"));
    }

    [Fact]
    public void ChecksumFilesAreReadForTheirAsset()
    {
        Assert.Equal(Sha, UpdateRelease.DigestFromChecksumFile(Sha + "\n", "a.zip"));
        Assert.Equal(Sha, UpdateRelease.DigestFromChecksumFile($"{Sha}  a.zip\n", "a.zip"));
        Assert.Equal(Sha, UpdateRelease.DigestFromChecksumFile($"{new string('d', 64)}  b.zip\r\n{Sha} *a.zip\r\n", "a.zip"));
        Assert.Null(UpdateRelease.DigestFromChecksumFile($"{Sha}  b.zip\n", "a.zip"));
        Assert.Null(UpdateRelease.DigestFromChecksumFile("garbage", "a.zip"));
        // A bare hash in a file of several lines names nothing.
        Assert.Null(UpdateRelease.DigestFromChecksumFile($"{Sha}\n{Sha}  b.zip", "a.zip"));
    }

    [Theory]
    [InlineData("1.7.0", "1.6.9", true)]
    [InlineData("1.6.0", "1.6.0", false)]
    [InlineData("1.6.0-beta", "1.5.9", true)]
    [InlineData("1.10.0", "1.9.0", true)]
    [InlineData("1.6", "1.6.0", false)]
    [InlineData("0.9.0", "1.0.0", false)]
    public void IsNewerComparesNumerically(string a, string b, bool newer) =>
        Assert.Equal(newer, UpdateRelease.IsNewer(a, b));

    [Fact]
    public void AFileVersionIsTheSameRelease()
    {
        Assert.True(UpdateRelease.SameVersion("1.2.0.0", "1.2.0"));
        Assert.False(UpdateRelease.SameVersion("1.2.1.0", "1.2.0"));
    }

    [Fact]
    public void ReleasePagesPointAtTheWindowsRepo()
    {
        Assert.Equal("https://github.com/michalstrnadel/AgentBar-Windows/releases/tag/v1.2.0", UpdateRelease.PageFor("1.2.0"));
        Assert.EndsWith("/releases/latest", UpdateRelease.PageFor(null));
        Assert.Equal("https://api.github.com/repos/michalstrnadel/AgentBar-Windows/releases/latest", UpdateRelease.LatestApi);
    }
}
