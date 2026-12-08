using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using AgentBar.Core.Extras;
using AgentBar.Core.Home;

namespace AgentBar.Extras;

/// The ntfy access token on Windows: DPAPI (`ProtectedData`, CurrentUser) in a file of
/// AgentBar's own, `~/.agentbar/phone/ntfy-token.dpapi`. The macOS original keeps it in
/// the Keychain, readable only after first unlock on that device; DPAPI CurrentUser is
/// the Windows place for a secret only this user, signed in on this PC, can read back.
/// It never asks: a token that cannot be read reads as none.
public sealed class DpapiPhoneTokenStore : IPhoneTokenStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("AgentBar ntfy token v1");
    private readonly string _path;

    public DpapiPhoneTokenStore(string? path = null)
    {
        _path = path ?? AgentBarHome.PathOf(Path.Combine("phone", "ntfy-token.dpapi"));
    }

    public string? Read()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            if (!File.Exists(_path)) return null;
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(_path), Entropy, DataProtectionScope.CurrentUser);
            var token = Encoding.UTF8.GetString(bytes);
            return token.Length == 0 ? null : token;
        }
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public bool Write(string? token)
    {
        if (!OperatingSystem.IsWindows()) return string.IsNullOrEmpty(token);
        try
        {
            if (string.IsNullOrEmpty(token))
            {
                if (File.Exists(_path)) File.Delete(_path);
                return true;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var blob = ProtectedData.Protect(Encoding.UTF8.GetBytes(token), Entropy, DataProtectionScope.CurrentUser);
            var tmp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(tmp, blob);
            File.Move(tmp, _path, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
