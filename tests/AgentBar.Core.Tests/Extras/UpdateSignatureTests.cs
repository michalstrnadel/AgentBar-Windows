using AgentBar.Core.Extras;

namespace AgentBar.Core.Tests.Extras;

/// An install is gated on one question: was the download signed by whoever signed the
/// running copy — or, for an unsigned copy, does it match the checksum the release
/// lists. `WinVerifyTrust` itself only runs on Windows; the decision over its verdict is
/// here, with every combination that matters.
public sealed class UpdateSignatureTests
{
    private const string Us = "CN=Michal Strnadel, O=Michal Strnadel, C=CZ";
    private const string Them = "CN=Somebody Else, O=Somebody Else, C=US";
    private static readonly string Sha = new('a', 64);
    private static readonly string Other = new('b', 64);

    private static readonly RunningSignature Signed = new RunningSignature.Signed(Us);
    private static readonly RunningSignature Unsigned = new RunningSignature.Unsigned();
    private static SignatureCheck Valid(string signer) => new(Authenticode.Valid, signer);

    [Fact]
    public void TheRunningCopyIsSignedOnlyWithAValidNamedSignature()
    {
        Assert.Equal(new RunningSignature.Signed(Us), UpdateSignature.Running(Valid(Us)));
        Assert.IsType<RunningSignature.Unsigned>(UpdateSignature.Running(new SignatureCheck(Authenticode.Valid, null)));
        Assert.IsType<RunningSignature.Unsigned>(UpdateSignature.Running(new SignatureCheck(Authenticode.Untrusted, Us)));
        Assert.IsType<RunningSignature.Unsigned>(UpdateSignature.Running(SignatureCheck.Unsigned));
    }

    [Fact]
    public void TheSamePublisherPasses() =>
        Assert.Null(UpdateSignature.Decide(Signed, Valid(Us), null, null));

    [Fact]
    public void AnotherSignerIsRefused()
    {
        Assert.NotNull(UpdateSignature.Decide(Signed, Valid(Them), null, null));
        Assert.NotNull(UpdateSignature.Decide(Signed, Valid(Them), null, null, successors: Array.Empty<string>()));
    }

    /// A signed copy pins its publisher: a checksum that matches does not stand in for a
    /// signature that is missing or wrong.
    [Fact]
    public void AMatchingChecksumDoesNotReplaceThePin()
    {
        Assert.NotNull(UpdateSignature.Decide(Signed, SignatureCheck.Unsigned, Sha, Sha));
        Assert.NotNull(UpdateSignature.Decide(Signed, Valid(Them), Sha, Sha));
        Assert.NotNull(UpdateSignature.Decide(Signed, new SignatureCheck(Authenticode.Untrusted, Us, "expired"), Sha, Sha));
    }

    /// The bridge: a publisher named in the list is accepted alongside the pinned one,
    /// and one that is not named still is not.
    [Fact]
    public void ANamedSuccessorIsAccepted()
    {
        Assert.Null(UpdateSignature.Decide(Signed, Valid(Them), null, null, successors: new[] { Them }));
        Assert.NotNull(UpdateSignature.Decide(Signed, Valid("CN=Third"), null, null, successors: new[] { Them }));
        Assert.Null(UpdateSignature.Decide(Unsigned, Valid(Them), null, null, successors: new[] { "junk", Them }));
    }

    [Fact]
    public void TheShippedSuccessorListIsEmpty() => Assert.Empty(UpdateSignature.Successors);

    [Fact]
    public void AChecksumMismatchAlwaysRefuses()
    {
        Assert.NotNull(UpdateSignature.Decide(Signed, Valid(Us), Sha, Other));
        Assert.NotNull(UpdateSignature.Decide(Unsigned, SignatureCheck.Unsigned, Sha, Other));
        Assert.NotNull(UpdateSignature.Decide(Unsigned, SignatureCheck.Unsigned, Sha, null));
    }

    [Fact]
    public void AListedChecksumThatIsNotASha256Refuses() =>
        Assert.NotNull(UpdateSignature.Decide(Unsigned, SignatureCheck.Unsigned, "md5:abc", Sha));

    [Fact]
    public void AnUnsignedCopyAcceptsAMatchingChecksumWhateverTheCase() =>
        Assert.Null(UpdateSignature.Decide(Unsigned, SignatureCheck.Unsigned, Sha.ToUpperInvariant(), Sha));

    /// Neither check could be made: an unchecked install is not an install.
    [Fact]
    public void NoChecksumAndNoKnownPublisherRefuses()
    {
        Assert.NotNull(UpdateSignature.Decide(Unsigned, SignatureCheck.Unsigned, null, Sha));
        Assert.NotNull(UpdateSignature.Decide(Unsigned, Valid(Them), null, Sha));
    }

    [Fact]
    public void ABrokenSignatureRefusesEvenWithAMatchingChecksum() =>
        Assert.NotNull(UpdateSignature.Decide(Unsigned, new SignatureCheck(Authenticode.Untrusted, Them, "0x800B0109"), Sha, Sha));
}
