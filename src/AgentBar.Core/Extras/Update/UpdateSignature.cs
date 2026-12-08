namespace AgentBar.Core.Extras;

/// What `WinVerifyTrust` said about one file (`AgentBar.Extras.UpdateSignatureNative`
/// asks; this side only decides).
public enum Authenticode
{
    /// A valid Authenticode signature chaining to a root this PC trusts.
    Valid,
    /// No signature at all — every dev build, and releases until they are signed.
    NotSigned,
    /// Signed, but the signature is broken, expired, revoked or from an untrusted root.
    Untrusted,
}

/// One file's signature: the verdict and, when valid, the signer's certificate subject.
public sealed record SignatureCheck(Authenticode Result, string? Signer = null, string? Detail = null)
{
    public static readonly SignatureCheck Unsigned = new(Authenticode.NotSigned);
}

/// The running copy's signature, as the updater pins it (macOS `UpdateSignature.Running`).
public abstract record RunningSignature
{
    /// Signed with a real certificate: an update must be signed by the same publisher.
    public sealed record Signed(string Signer) : RunningSignature;
    /// Unsigned (a dev build, or a release from before releases were signed): there is
    /// no publisher to compare an update against.
    public sealed record Unsigned : RunningSignature;
}

/// Whether a downloaded update may be installed.
///
/// macOS pins the running app's *designated requirement*, so only a bundle signed with
/// the same key gets in. The Windows equivalent is the running exe's Authenticode
/// signer: "is it signed" says nothing on its own — anyone can buy a code-signing
/// certificate — but "signed by whoever signed the copy that is running" does. That is
/// the check an update installed without a click has to pass; nobody is looking at it to
/// notice anything odd.
///
/// A SHA-256 the release lists (GitHub's `digest`, or a checksum file beside the zip)
/// is checked too, and a mismatch always refuses. It is honest about what it proves:
/// the bytes are the ones GitHub holds for that release — integrity across the
/// download, not provenance, since it arrives over the same channel as the zip. That is
/// why an unsigned running copy, which has no publisher to pin, never installs without a
/// click (`AutoInstallSupported`), and why a click on it still needs one of the two
/// checks to hold. Provenance — that the zip is the CI build of a tag — is the release
/// attestation (SECURITY.md, "Verifying a download").
public static class UpdateSignature
{
    /// Publishers a release may move to, besides the one that signed the running copy.
    ///
    /// Empty, and it should stay empty until the day releases change certificate. Every
    /// copy in the field pins the old publisher, so the first release under a new one
    /// would be refused by all of them, with a click or without. The way across is one
    /// bridge release, still signed the old way, that adds the new subject here. Compiled
    /// into the binary, so nothing downloaded can add to it.
    public static readonly IReadOnlyList<string> Successors = Array.Empty<string>();

    /// The running copy as the pin: signed only when the signature is valid and names
    /// a signer.
    public static RunningSignature Running(SignatureCheck runningExe) =>
        runningExe.Result == Authenticode.Valid && !string.IsNullOrEmpty(runningExe.Signer)
            ? new RunningSignature.Signed(runningExe.Signer)
            : new RunningSignature.Unsigned();

    /// Only a copy signed with a real certificate installs anything by itself. An
    /// unsigned dev build has no publisher, so there is no way to tell a genuine update
    /// from any other zip: it keeps the click-to-install row.
    public static bool AutoInstallSupported(RunningSignature running) => running is RunningSignature.Signed;

    /// null when the staged update may be installed; otherwise the reason, for the log.
    ///
    /// - A listed SHA-256 that the download does not match refuses, whatever else holds.
    /// - A signed running copy requires the staged exe to be validly signed by the same
    ///   publisher (or a named successor). A matching checksum does not stand in for it.
    /// - An unsigned running copy accepts a staged exe validly signed by a named
    ///   successor, or an unsigned download matching the SHA-256 the release lists (a
    ///   signature that is present and fails refuses). Neither —
    ///   no signature and no checksum to compare — refuses: an unchecked install is
    ///   not an install.
    public static string? Decide(RunningSignature running, SignatureCheck staged,
                                 string? expectedSha256, string? actualSha256,
                                 IReadOnlyList<string>? successors = null)
    {
        successors ??= Successors;
        var expected = UpdateRelease.NormalizeSha256(expectedSha256);
        var actual = UpdateRelease.NormalizeSha256(actualSha256);
        if (expectedSha256 is not null && expected is null)
            return "the release lists a checksum that is not a SHA-256";
        if (expected is not null && actual != expected)
            return $"SHA-256 mismatch: the release lists {expected}, the download is {actual ?? "unreadable"}";

        var publisherOk = staged.Result == Authenticode.Valid && staged.Signer is { Length: > 0 } signer
            && ((running is RunningSignature.Signed s && s.Signer == signer) || successors.Contains(signer));

        if (running is RunningSignature.Signed pinned)
        {
            if (publisherOk) return null;
            return staged.Result switch
            {
                Authenticode.NotSigned => $"the update is not signed; the running copy is signed by {pinned.Signer}",
                Authenticode.Untrusted => $"the update's signature is not trusted ({staged.Detail ?? "WinVerifyTrust refused it"})",
                _ => $"the update is signed by {staged.Signer ?? "nobody named"}, not {pinned.Signer}",
            };
        }

        if (publisherOk) return null;
        // A signature that is there and fails is a failed check, even when the checksum
        // matches: never install an asset whose check failed.
        if (staged.Result == Authenticode.Untrusted)
            return $"the update's signature is not trusted ({staged.Detail ?? "WinVerifyTrust refused it"})";
        if (expected is not null) return null; // matched above
        return "the release lists no SHA-256 and the update is not signed by a known publisher";
    }
}
