using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AgentBar.Core.Extras;

namespace AgentBar.Extras;

/// The Windows half of `UpdateSignature`: asks `WinVerifyTrust` about a file, reads the
/// signer's certificate subject, and hashes a download. The decision over what they say
/// is `UpdateSignature.Decide`, in Core, with its tests.
///
/// Revocation is not checked (`WTD_REVOKE_NONE`): a laptop offline at the quiet moment
/// would otherwise refuse every update, and the pin on the publisher is what an install
/// nobody clicked relies on. A certificate that is expired at the time of the check and
/// was not timestamped is refused by WinVerifyTrust itself.
public static class UpdateSignatureNative
{
    private static readonly Lazy<SignatureCheck> runningCheck = new(() =>
        Environment.ProcessPath is { } exe ? Check(exe) : SignatureCheck.Unsigned);

    /// The running copy as the pin, asked once: its signature never changes under a live process.
    public static RunningSignature Running() => UpdateSignature.Running(runningCheck.Value);

    /// What WinVerifyTrust says about `path`, and the signer when it is valid.
    public static SignatureCheck Check(string path)
    {
        int result;
        try { result = Verify(path); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or ExternalException)
        {
            return new SignatureCheck(Authenticode.Untrusted, null, e.Message);
        }
        switch ((uint)result)
        {
            case 0:
                return new SignatureCheck(Authenticode.Valid, Signer(path));
            case TRUST_E_NOSIGNATURE:
            case TRUST_E_SUBJECT_FORM_UNKNOWN:
            case TRUST_E_PROVIDER_UNKNOWN:
                return SignatureCheck.Unsigned;
            default:
                return new SignatureCheck(Authenticode.Untrusted, null, $"WinVerifyTrust 0x{(uint)result:X8}");
        }
    }

    /// Lowercase hex SHA-256 of a file, or null when it cannot be read.
    public static string? Sha256(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static string? Signer(string path)
    {
        try
        {
#pragma warning disable SYSLIB0057 // the signer of an Authenticode file has no newer API in .NET 8
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            return cert.Subject;
        }
        catch (CryptographicException) { return null; }
    }

    // MARK: - WinVerifyTrust

    private const uint TRUST_E_NOSIGNATURE = 0x800B0100;
    private const uint TRUST_E_SUBJECT_FORM_UNKNOWN = 0x800B0003;
    private const uint TRUST_E_PROVIDER_UNKNOWN = 0x800B0001;
    private static readonly Guid WINTRUST_ACTION_GENERIC_VERIFY_V2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    private const uint WTD_UI_NONE = 2;
    private const uint WTD_REVOKE_NONE = 0;
    private const uint WTD_CHOICE_FILE = 1;
    private const uint WTD_STATEACTION_VERIFY = 1;
    private const uint WTD_STATEACTION_CLOSE = 2;
    private const uint WTD_REVOCATION_CHECK_NONE = 0x10;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false, CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, [In] ref Guid pgActionID, ref WINTRUST_DATA pWVTData);

    private static int Verify(string path)
    {
        var file = new WINTRUST_FILE_INFO
        {
            cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
            pcwszFilePath = path,
        };
        var pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        try
        {
            Marshal.StructureToPtr(file, pFile, false);
            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = WTD_UI_NONE,
                fdwRevocationChecks = WTD_REVOKE_NONE,
                dwUnionChoice = WTD_CHOICE_FILE,
                pFile = pFile,
                dwStateAction = WTD_STATEACTION_VERIFY,
                dwProvFlags = WTD_REVOCATION_CHECK_NONE,
            };
            var action = WINTRUST_ACTION_GENERIC_VERIFY_V2;
            var result = WinVerifyTrust(IntPtr.Zero, ref action, ref data);
            // Release the state the verify left behind, whatever it said.
            data.dwStateAction = WTD_STATEACTION_CLOSE;
            WinVerifyTrust(IntPtr.Zero, ref action, ref data);
            return result;
        }
        finally
        {
            Marshal.DestroyStructure<WINTRUST_FILE_INFO>(pFile);
            Marshal.FreeHGlobal(pFile);
        }
    }
}
